namespace AI.Mcp.App;

using AI.Application.Chats;
using AI.Application.Projects;
using AI.Application.Settings;
using AI.Application.Tools;
using AI.Application.Tools.Commands;
using AI.Contracts.Projects;
using AI.Contracts.Settings;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Text.Json;

public enum SecurityOperation
{
    /// <summary>Add one directory grant without changing other project security settings.</summary>
    AddDirectoryGrant,

    /// <summary>Add directories atomically without replacing security settings. Needs 'directoryGrants'.</summary>
    AddDirectoryGrants,

    /// <summary>Remove one directory grant by 'grantId' without changing other project security settings.</summary>
    RemoveDirectoryGrant,

    /// <summary>Choose an existing directory grant as the default working directory.</summary>
    SetPrimaryDirectory,

    /// <summary>Clear the default working directory while keeping every directory grant.</summary>
    ClearPrimaryDirectory,

    /// <summary>Replace a project's whole access state at once. Needs 'projectId', 'revision' and 'security'.</summary>
    SetProjectSecurity,

    /// <summary>Set one tool's policy for a project. Needs 'projectId' and 'toolPolicy'.</summary>
    SetProjectToolPolicy,

    /// <summary>Drop one tool's project policy. Needs 'projectId', 'serverId', 'name' and 'schemaHash'.</summary>
    RemoveProjectToolPolicy,

    /// <summary>Set one tool's policy for a single chat. Needs 'projectId', 'chatId' and 'toolPolicy'.</summary>
    SetChatToolPolicy,

    /// <summary>Drop one tool's chat policy. Needs 'projectId', 'chatId', 'serverId', 'name' and 'schemaHash'.</summary>
    RemoveChatToolPolicy,

    /// <summary>
    /// Set one tool's policy for a branch and the branches below it that do not set their own. Needs 'projectId',
    /// 'chatId', 'branchId' and 'toolPolicy'; on the main branch it is the chat policy.
    /// </summary>
    SetBranchToolPolicy,

    /// <summary>
    /// Drop one tool's branch policy so the branch inherits it again. Needs 'projectId', 'chatId', 'branchId',
    /// 'serverId', 'name' and 'schemaHash'.
    /// </summary>
    RemoveBranchToolPolicy,

    /// <summary>Replace global connections and MCP servers at once. Needs 'settings'.</summary>
    SaveGlobalSettings,

    /// <summary>Add or update one global connection. Needs 'connection'; updates also need 'expectedConnection'.</summary>
    UpsertConnection,
    TestImageInput,

    /// <summary>Remove one global connection. Needs 'serverId' and 'expectedConnection'.</summary>
    RemoveConnection,

    /// <summary>Add or update one global MCP server. Needs 'mcpServer'; updates also need 'expectedMcpServer'.</summary>
    UpsertMcpServer,

    /// <summary>Remove one global MCP server. Needs 'serverId' and 'expectedMcpServer'.</summary>
    RemoveMcpServer,

    /// <summary>Set one tool's global policy. Needs 'toolPolicy'.</summary>
    SetGlobalToolPolicy,

    /// <summary>Drop one tool's global policy. Needs 'serverId', 'name' and 'schemaHash'.</summary>
    RemoveGlobalToolPolicy,

    /// <summary>Store a connection's API key. Needs 'serverId' as the connection id and 'secret'.</summary>
    SetConnectionCredential,

    /// <summary>Store an MCP server's credential. Needs 'serverId' and 'secret'.</summary>
    SetMcpCredential,

    /// <summary>
    /// Save a rule for the programs process_run starts. Needs 'commandRule'; a Project rule also 'projectId', a Chat
    /// rule 'projectId' and 'chatId'. A rule with the same scope and pattern is replaced.
    /// </summary>
    SetCommandRule,

    /// <summary>Remove one command rule by 'ruleId' (its id from app_read CommandRules).</summary>
    RemoveCommandRule,
}

/// <param name="Scope">Global, Project or Chat.</param>
/// <param name="Pattern">
/// For process_run, the program's name, then words matched one by one against its arguments: a word matches one
/// argument exactly, or as a mask with * and ? inside it; a lone trailing * matches any further arguments, as in
/// 'git diff *'. For a file tool, a path below the project with / between folders, * and ? inside a name and ** for
/// any number of folders, as in 'docs/**'.
/// </param>
/// <param name="Decision">Allow, Ask or Deny.</param>
/// <param name="Tool">The built-in tool the rule decides: process_run when omitted, or a file tool such as write_file.</param>
public sealed record CommandRulePayload(string Scope, string Pattern, string Decision, string? Tool = null);

[McpServerToolType]
public sealed class AppSecurityTool(
    IProjectService projects,
    IDirectoryBrowser browser,
    IChatService chats,
    IGlobalSettingsService settings,
    IConnectionImageProbe imageProbe,
    ICommandRuleService commandRules,
    IAppWrites writes,
    IAppToolReply reply) : IAppTool
{
    public McpServerTool Create(ToolRunContext run, IAppToolReply reply) => McpServerTool.Create(
        SecurityAsync,
        new McpServerToolCreateOptions
        {
            SerializerOptions = reply.Json,
            Description = "Change application access settings: directory grants, MCP bindings, tool policies and credentials. "
                          + "AddDirectoryGrants needs projectId, revision and directoryGrants; it adds the list atomically, skips equivalent "
                          + "canonical-path/recursive/capability grants and rejects conflicting ids, preserving all other settings. "
                          + "AddDirectoryGrant takes directoryGrant for one folder; RemoveDirectoryGrant takes grantId. "
                          + "SetPrimaryDirectory needs projectId, revision and primaryDirectory copied from an existing grant's canonicalRoot. "
                          + "ClearPrimaryDirectory needs projectId and revision only. Both operations preserve all grants. "
                          + "SetProjectSecurity accepts security.primaryDirectory from the supplied grants; "
                          + "omitting it preserves the current primary if still granted. "
                          + "Folders remain visible in project settings. File and process tools refresh next step; already-submitted calls keep old grants. "
                          + "Use a fresh operationId per change. Read current state with app_read; SetProjectSecurity and SaveGlobalSettings replace "
                          + "their whole sections, removing omitted entries. UpsertConnection/UpsertMcpServer change one item; supply the read "
                          + "expectedConnection/expectedMcpServer for existing items. RemoveConnection/RemoveMcpServer delete one item. "
                          + "TestImageInput sends a small test image to the saved connection identified by serverId and may incur a charge. "
                          + "Connections support imageInput (Automatic, Enabled, Disabled). MCP servers support projectOnly and modernProtocolOnly. "
                          + "Upserts use stored values for these flags when omitted in either the new or expected item. "
                          + "Secrets are write-only; null clears them. SetBranchToolPolicy overrides inherited policy for a branch and descendants; "
                          + "RemoveBranchToolPolicy restores inheritance. SetCommandRule matches process_run program/arguments ('git diff *') or "
                          + "file-tool paths below the project ('docs/**'); Deny wins, otherwise the most specific rule. RemoveCommandRule takes ruleId."
        });

    [McpServerTool(Name = "app_security", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(AppWriteResult))]
    private Task<CallToolResult> SecurityAsync(
        SecurityOperation operation,
        Guid operationId,
        Guid? projectId = null,
        Guid? chatId = null,
        Guid? branchId = null,
        long revision = 0,
        DirectoryGrantPayload? directoryGrant = null,
        IReadOnlyList<DirectoryGrantPayload>? directoryGrants = null,
        Guid? grantId = null,
        string? primaryDirectory = null,
        ProjectSecurityPayload? security = null,
        ToolPolicyPayload? toolPolicy = null,
        GlobalSettingsPayload? settings = null,
        ConnectionPayload? connection = null,
        ConnectionPayload? expectedConnection = null,
        McpServerPayload? mcpServer = null,
        McpServerPayload? expectedMcpServer = null,
        Guid? serverId = null,
        string? name = null,
        string? schemaHash = null,
        string? secret = null,
        CommandRulePayload? commandRule = null,
        Guid? ruleId = null,
        CancellationToken cancellationToken = default) =>
        writes.RunAsync(operation.ToString(), operationId, builder => operation switch
        {
            SecurityOperation.AddDirectoryGrant => AddDirectoryGrantAsync(builder, projectId, revision, directoryGrant, cancellationToken),
            SecurityOperation.AddDirectoryGrants => AddDirectoryGrantsAsync(builder, projectId, revision, directoryGrants, cancellationToken),
            SecurityOperation.RemoveDirectoryGrant => RemoveDirectoryGrantAsync(builder, projectId, revision, grantId, cancellationToken),
            SecurityOperation.SetPrimaryDirectory => SetPrimaryDirectoryAsync(builder, projectId, revision,
                browser.Canonicalize(Text(primaryDirectory, nameof(primaryDirectory))), cancellationToken),
            SecurityOperation.ClearPrimaryDirectory => SetPrimaryDirectoryAsync(builder, projectId, revision, null, cancellationToken),
            SecurityOperation.SetProjectSecurity => SetProjectSecurityAsync(builder, projectId, revision, security, cancellationToken),
            SecurityOperation.SetProjectToolPolicy => SetProjectToolPolicyAsync(builder, projectId, toolPolicy, cancellationToken),
            SecurityOperation.RemoveProjectToolPolicy => RemoveProjectToolPolicyAsync(builder, projectId, serverId, name, schemaHash, cancellationToken),
            SecurityOperation.SetChatToolPolicy => SetChatToolPolicyAsync(builder, projectId, chatId, toolPolicy, cancellationToken),
            SecurityOperation.RemoveChatToolPolicy => RemoveChatToolPolicyAsync(builder, projectId, chatId, serverId, name, schemaHash, cancellationToken),
            SecurityOperation.SetBranchToolPolicy when branchId is not null && branchId == chatId =>
                SetChatToolPolicyAsync(builder, projectId, chatId, toolPolicy, cancellationToken),
            SecurityOperation.RemoveBranchToolPolicy when branchId is not null && branchId == chatId =>
                RemoveChatToolPolicyAsync(builder, projectId, chatId, serverId, name, schemaHash, cancellationToken),
            SecurityOperation.SetBranchToolPolicy => ChangeBranchToolPolicyAsync(builder, projectId, chatId, branchId,
                Policy(Required(toolPolicy, nameof(toolPolicy))), null, null, null, cancellationToken),
            SecurityOperation.RemoveBranchToolPolicy => ChangeBranchToolPolicyAsync(builder, projectId, chatId, branchId,
                null, serverId, name, schemaHash, cancellationToken),
            SecurityOperation.SaveGlobalSettings => SaveGlobalSettingsAsync(builder, settings, cancellationToken),
            SecurityOperation.TestImageInput => TestImageInputAsync(builder, Required(serverId, nameof(serverId)), cancellationToken),
            SecurityOperation.UpsertConnection => UpsertConnectionAsync(builder, connection, expectedConnection, cancellationToken),
            SecurityOperation.RemoveConnection => RemoveConnectionAsync(builder, serverId, expectedConnection, cancellationToken),
            SecurityOperation.UpsertMcpServer => UpsertMcpServerAsync(builder, mcpServer, expectedMcpServer, cancellationToken),
            SecurityOperation.RemoveMcpServer => RemoveMcpServerAsync(builder, serverId, expectedMcpServer, cancellationToken),
            SecurityOperation.SetGlobalToolPolicy => SetGlobalToolPolicyAsync(builder, toolPolicy, cancellationToken),
            SecurityOperation.RemoveGlobalToolPolicy => RemoveGlobalToolPolicyAsync(builder, serverId, name, schemaHash, cancellationToken),
            SecurityOperation.SetConnectionCredential => SetCredentialAsync(builder, serverId, secret, true, cancellationToken),
            SecurityOperation.SetMcpCredential => SetCredentialAsync(builder, serverId, secret, false, cancellationToken),
            SecurityOperation.SetCommandRule => SetCommandRuleAsync(builder, projectId, chatId, commandRule, cancellationToken),
            SecurityOperation.RemoveCommandRule => RemoveCommandRuleAsync(builder, ruleId, cancellationToken),
            _ => throw new ArgumentException("Unknown operation.", nameof(operation)),
        });

    private DirectoryGrantSettings ToGrant(DirectoryGrantPayload grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return new DirectoryGrantSettings(grant.Id, grant.DisplayName, browser.Canonicalize(grant.CanonicalRoot),
            grant.Recursive, grant.ToolNames);
    }

    private async Task<AppWriteResult> AddDirectoryGrantAsync(
        AppWriteBuilder builder, Guid? projectId, long revision, DirectoryGrantPayload? directoryGrant,
        CancellationToken cancellationToken)
    {
        var id = Required(projectId, nameof(projectId));
        var grant = ToGrant(Required(directoryGrant, nameof(directoryGrant)));
        var current = await projects.GetAsync(id, cancellationToken);
        var result = await projects.AddDirectoryGrantAsync(id, revision, grant, cancellationToken);
        return AppProjectsTool.Describe(builder, result, id,
            project => $"Granted access to '{grant.CanonicalRoot}' in '{project.Name}'.", current, reply.Json);
    }

    private async Task<AppWriteResult> AddDirectoryGrantsAsync(
        AppWriteBuilder builder, Guid? projectId, long revision, IReadOnlyList<DirectoryGrantPayload>? directoryGrants,
        CancellationToken cancellationToken)
    {
        var id = Required(projectId, nameof(projectId));
        var grants = Required(directoryGrants, nameof(directoryGrants));
        var current = await projects.GetAsync(id, cancellationToken);
        var additions = grants.Select(ToGrant).ToArray();
        var result = await projects.AddDirectoryGrantsAsync(id, revision, additions, cancellationToken);
        return AppProjectsTool.Describe(builder, result, id,
            project => $"Added {project.DirectoryGrants.Count - (current?.DirectoryGrants.Count ?? 0)} directory grant(s) to '{project.Name}'; "
                       + "existing access settings were preserved.", current, reply.Json);
    }

    private async Task<AppWriteResult> RemoveDirectoryGrantAsync(
        AppWriteBuilder builder, Guid? projectId, long revision, Guid? grantId, CancellationToken cancellationToken)
    {
        var id = Required(projectId, nameof(projectId));
        var grant = Required(grantId, nameof(grantId));
        var current = await projects.GetAsync(id, cancellationToken);
        var root = current?.DirectoryGrants.FirstOrDefault(item => item.Id == grant)?.CanonicalRoot
            ?? throw new ArgumentException("Directory grant not found.", nameof(grantId));
        var result = await projects.RemoveDirectoryGrantAsync(id, revision, grant, cancellationToken);
        return AppProjectsTool.Describe(builder, result, id,
            project => $"Revoked access to '{root}' in '{project.Name}'.", current, reply.Json);
    }

    private async Task<AppWriteResult> SetPrimaryDirectoryAsync(
        AppWriteBuilder builder, Guid? projectId, long revision, string? primaryDirectory, CancellationToken cancellationToken)
    {
        var id = Required(projectId, nameof(projectId));
        var result = await projects.SetPrimaryDirectoryAsync(id, revision, primaryDirectory, cancellationToken);
        var current = result.Status == ProjectUpdateStatus.Conflict ? await projects.GetAsync(id, cancellationToken) : null;
        return AppProjectsTool.Describe(builder, result, id,
            project => project.PrimaryDirectory is null ? $"Cleared the primary directory of '{project.Name}'."
                : $"Set the primary directory of '{project.Name}' to '{project.PrimaryDirectory}'.", current, reply.Json);
    }

    private async Task<AppWriteResult> SetProjectSecurityAsync(
        AppWriteBuilder builder, Guid? projectId, long revision, ProjectSecurityPayload? security, CancellationToken cancellationToken)
    {
        var id = Required(projectId, nameof(projectId));
        var payload = security ?? throw new ArgumentException("'security' is required for this operation.", nameof(security));
        var current = await projects.GetAsync(id, cancellationToken) ?? throw new InvalidOperationException("Project not found.");
        var result = await projects.UpdateSecurityAsync(id, new UpdateProjectSecurityRequest(
            revision,
            payload.DirectoryGrants.Select(ToGrant).ToArray(),
            payload.McpServers.Select(server => new AI.Contracts.Projects.McpServerSettings(
                server.Id, server.DisplayName, server.Transport, server.Enabled)).ToArray(),
            payload.ToolPolicies.Select(Policy).ToArray(),
            payload.PrimaryDirectory is { } root ? browser.Canonicalize(root) : null), cancellationToken);
        return AppProjectsTool.Describe(builder, result, id,
            project => $"Replaced the access settings of '{project.Name}': {project.DirectoryGrants.Count} grant(s), "
                       + $"{project.McpServers.Count} server binding(s), {project.ToolPolicies.Count} tool policy(ies).", current, reply.Json);
    }

    private async Task<AppWriteResult> SetProjectToolPolicyAsync(
        AppWriteBuilder builder, Guid? projectId, ToolPolicyPayload? toolPolicy, CancellationToken cancellationToken)
    {
        var id = Required(projectId, nameof(projectId));
        var policy = Policy(Required(toolPolicy, nameof(toolPolicy)));
        var project = await projects.SetToolPolicyAsync(id, policy, cancellationToken);
        return project is null
            ? builder.Failed("Project not found.", id)
            : builder.Applied($"Set '{policy.Name}' to {policy.Decision} for this project.", id,
                revision: project.Revision, current: Element(project, reply.Json));
    }

    private async Task<AppWriteResult> RemoveProjectToolPolicyAsync(
        AppWriteBuilder builder, Guid? projectId, Guid? serverId, string? name, string? schemaHash, CancellationToken cancellationToken)
    {
        var id = Required(projectId, nameof(projectId));
        var project = await projects.RemoveToolPolicyAsync(id, Required(serverId, nameof(serverId)),
            Text(name, nameof(name)), Text(schemaHash, nameof(schemaHash)), cancellationToken);
        return project is null
            ? builder.Failed("Project not found.", id)
            : builder.Applied($"Removed the project policy for '{name}'.", id, revision: project.Revision, current: Element(project, reply.Json));
    }

    private async Task<AppWriteResult> SetChatToolPolicyAsync(
        AppWriteBuilder builder, Guid? projectId, Guid? chatId, ToolPolicyPayload? toolPolicy, CancellationToken cancellationToken)
    {
        var project = Required(projectId, nameof(projectId));
        var chat = Required(chatId, nameof(chatId));
        var policy = Policy(Required(toolPolicy, nameof(toolPolicy)));
        var updated = await chats.SetToolPolicyAsync(project, chat, policy, cancellationToken);
        return updated is null
            ? builder.Failed("Chat not found.", project, chat)
            : builder.Applied($"Set '{policy.Name}' to {policy.Decision} for this chat.", project, chat,
                revision: updated.Revision, current: Element(updated with { Messages = [] }, reply.Json));
    }

    private async Task<AppWriteResult> RemoveChatToolPolicyAsync(
        AppWriteBuilder builder, Guid? projectId, Guid? chatId, Guid? serverId, string? name, string? schemaHash,
        CancellationToken cancellationToken)
    {
        var project = Required(projectId, nameof(projectId));
        var chat = Required(chatId, nameof(chatId));
        var updated = await chats.RemoveToolPolicyAsync(project, chat, Required(serverId, nameof(serverId)),
            Text(name, nameof(name)), Text(schemaHash, nameof(schemaHash)), cancellationToken);
        return updated is null
            ? builder.Failed("Chat not found.", project, chat)
            : builder.Applied($"Removed the chat policy for '{name}'.", project, chat,
                revision: updated.Revision, current: Element(updated with { Messages = [] }, reply.Json));
    }

    private async Task<AppWriteResult> ChangeBranchToolPolicyAsync(AppWriteBuilder builder, Guid? projectId, Guid? chatId,
        Guid? branchId, ToolPolicySettings? policy, Guid? serverId, string? name, string? schemaHash,
        CancellationToken cancellationToken)
    {
        var project = Required(projectId, nameof(projectId));
        var chat = Required(chatId, nameof(chatId));
        var branch = Required(branchId, nameof(branchId));
        var tool = policy is null
            ? (Server: Required(serverId, nameof(serverId)), Name: Text(name, nameof(name)), Hash: Text(schemaHash, nameof(schemaHash)))
            : (Server: policy.ServerId, Name: policy.Name, Hash: policy.SchemaHash);
        var current = await chats.GetAsync(project, chat, cancellationToken);
        if (current is null) return builder.Failed("Chat not found.", project, chat);
        if (current.Branches?.Any(item => item.Id == branch) != true) return builder.Failed("Branch not found.", project, chat);
        var updated = await chats.ChangeBranchSettingsAsync(project, chat, branch, settings =>
        {
            var policies = (settings.ToolPolicies ?? []).Where(item => !(item.ServerId == tool.Server
                && item.Name == tool.Name && item.SchemaHash == tool.Hash)).ToList();
            if (policy is not null) policies.Add(policy);
            return settings with { ToolPolicies = policies };
        }, cancellationToken);
        return updated is null
            ? builder.Failed("The chat changed while saving; read it and try again.", project, chat)
            : builder.Applied(policy is null
                    ? $"The branch inherits the policy for '{tool.Name}' again."
                    : $"Set '{tool.Name}' to {policy.Decision} for this branch.", project, chat,
                revision: updated.Revision, current: Element(updated with { Messages = [] }, reply.Json));
    }

    private async Task<AppWriteResult> SaveGlobalSettingsAsync(
        AppWriteBuilder builder, GlobalSettingsPayload? payload, CancellationToken cancellationToken)
    {
        var value = payload ?? throw new ArgumentException("'settings' is required for this operation.", nameof(payload));
        var stored = await settings.GetAsync(cancellationToken);
        var saved = await settings.SaveAsync(new SaveGlobalSettingsRequest(
            value.Connections.Select(connection => new ConnectionSettings(
                connection.Id, connection.Name, connection.BaseUrl, connection.Model, connection.Enabled, connection.IsDefault,
                // Credentials live in their own store and are never part of this document; the
                // flag is recomputed from what is actually held.
                stored.Connections.Any(item => item.Id == connection.Id && item.HasCredential),
                connection.ForSubtasks, connection.Capability, connection.GoodFor,
                connection.ContextWindowTokens, connection.ReservedOutputTokens,
                // Prices are kept when the payload leaves them out: a model rewriting the whole
                // document rarely restates them, and dropping them would silently unprice usage.
                connection.Prices ?? stored.Connections.SingleOrDefault(item => item.Id == connection.Id)?.Prices,
                ImageInput: connection.ImageInput ?? stored.Connections.SingleOrDefault(item => item.Id == connection.Id)?.ImageInput
                    ?? ImageInputMode.Automatic,
                ReasoningEffort: connection.ReasoningEffort
                    ?? stored.Connections.SingleOrDefault(item => item.Id == connection.Id)?.ReasoningEffort)).ToArray(),
            value.McpServers.Select(server => new AI.Contracts.Settings.McpServerSettings(
                server.Id, server.Name, server.Transport, server.Enabled, server.Policy, server.Url, server.Command,
                server.Arguments, server.WorkingDirectory,
                server.EnvironmentVariables.Select(variable => new McpEnvironmentVariableSettings(
                    variable.Name, variable.Value, variable.IsSecret, false)).ToArray(),
                stored.McpServers.Any(item => item.Id == server.Id && item.HasCredential),
                server.ModernProtocolOnly ?? stored.McpServers.SingleOrDefault(item => item.Id == server.Id)?.ModernProtocolOnly ?? false,
                server.ProjectOnly ?? stored.McpServers.SingleOrDefault(item => item.Id == server.Id)?.ProjectOnly ?? false)).ToArray(),
            value.ToolPolicies.Select(GlobalPolicy).ToArray()), cancellationToken);
        return builder.Applied(
            $"Replaced global settings: {saved.Connections.Count} connection(s), {saved.McpServers.Count} MCP server(s), "
            + $"{saved.ToolPolicies.Count} tool policy(ies).", current: Element(saved, reply.Json));
    }

    private async Task<AppWriteResult> TestImageInputAsync(AppWriteBuilder builder, Guid id, CancellationToken token)
    {
        var connection = (await settings.GetAsync(token)).Connections.SingleOrDefault(item => item.Id == id)
            ?? throw new ArgumentException("Connection not found.");
        var result = await imageProbe.TestAsync(id, new ImageProbeRequest(connection.BaseUrl, connection.Model), token);
        return builder.Completed("Tested image input on the saved connection.", current: Element(result, reply.Json));
    }

    private async Task<AppWriteResult> UpsertConnectionAsync(AppWriteBuilder builder, ConnectionPayload? payload,
        ConnectionPayload? expected, CancellationToken cancellationToken)
    {
        var value = Required(payload, nameof(payload));
        var stored = expected is null ? null : (await settings.GetAsync(cancellationToken)).Connections
            .SingleOrDefault(item => item.Id == value.Id);
        var saved = await settings.UpsertConnectionAsync(Connection(value, stored),
            expected is null ? null : Connection(expected, stored), cancellationToken);
        return builder.Applied($"Saved connection '{value.Name}'.", current: Element(saved, reply.Json));
    }

    private async Task<AppWriteResult> RemoveConnectionAsync(AppWriteBuilder builder, Guid? id,
        ConnectionPayload? expected, CancellationToken cancellationToken)
    {
        var saved = await settings.RemoveConnectionAsync(Required(id, nameof(id)),
            Connection(Required(expected, nameof(expected))), cancellationToken);
        return builder.Applied("Removed one connection.", current: Element(saved, reply.Json));
    }

    private async Task<AppWriteResult> UpsertMcpServerAsync(AppWriteBuilder builder, McpServerPayload? payload,
        McpServerPayload? expected, CancellationToken cancellationToken)
    {
        var value = Required(payload, nameof(payload));
        var stored = expected is null ? null : (await settings.GetAsync(cancellationToken)).McpServers
            .SingleOrDefault(item => item.Id == value.Id);
        var saved = await settings.UpsertMcpServerAsync(McpServer(value, stored),
            expected is null ? null : McpServer(expected, stored), cancellationToken);
        return builder.Applied($"Saved MCP server '{value.Name}'.", current: Element(saved, reply.Json));
    }

    private async Task<AppWriteResult> RemoveMcpServerAsync(AppWriteBuilder builder, Guid? id,
        McpServerPayload? expected, CancellationToken cancellationToken)
    {
        var saved = await settings.RemoveMcpServerAsync(Required(id, nameof(id)),
            McpServer(Required(expected, nameof(expected))), cancellationToken);
        return builder.Applied("Removed one MCP server and its global tool policies.", current: Element(saved, reply.Json));
    }

    private static ConnectionSettings Connection(ConnectionPayload item, ConnectionSettings? stored = null) => new(
        item.Id, item.Name, item.BaseUrl, item.Model, item.Enabled, item.IsDefault, false,
        item.ForSubtasks, item.Capability, item.GoodFor, item.ContextWindowTokens, item.ReservedOutputTokens, item.Prices,
        ImageInput: item.ImageInput ?? stored?.ImageInput ?? ImageInputMode.Automatic, ReasoningEffort: item.ReasoningEffort);

    private static AI.Contracts.Settings.McpServerSettings McpServer(McpServerPayload item,
        AI.Contracts.Settings.McpServerSettings? stored = null) => new(
        item.Id, item.Name, item.Transport, item.Enabled, item.Policy, item.Url, item.Command,
        item.Arguments, item.WorkingDirectory,
        item.EnvironmentVariables.Select(variable => new McpEnvironmentVariableSettings(
            variable.Name, variable.Value, variable.IsSecret, false)).ToArray(), false,
        item.ModernProtocolOnly ?? stored?.ModernProtocolOnly ?? false, item.ProjectOnly ?? stored?.ProjectOnly ?? false);

    private async Task<AppWriteResult> SetGlobalToolPolicyAsync(
        AppWriteBuilder builder, ToolPolicyPayload? toolPolicy, CancellationToken cancellationToken)
    {
        var policy = GlobalPolicy(Required(toolPolicy, nameof(toolPolicy)));
        var saved = await settings.SetToolPolicyAsync(policy, cancellationToken);
        return builder.Applied($"Set '{policy.Name}' to {policy.Decision} globally.", current: Element(saved, reply.Json));
    }

    private async Task<AppWriteResult> RemoveGlobalToolPolicyAsync(
        AppWriteBuilder builder, Guid? serverId, string? name, string? schemaHash, CancellationToken cancellationToken)
    {
        var saved = await settings.RemoveToolPolicyAsync(Required(serverId, nameof(serverId)),
            Text(name, nameof(name)), Text(schemaHash, nameof(schemaHash)), cancellationToken);
        return builder.Applied($"Removed the global policy for '{name}'.", current: Element(saved, reply.Json));
    }

    /// <summary>
    /// Writes a secret into the Host's protected store. The value never comes back out of any tool
    /// here, so the only thing reported is whether the target existed.
    /// </summary>
    private async Task<AppWriteResult> SetCredentialAsync(
        AppWriteBuilder builder, Guid? serverId, string? secret, bool connection, CancellationToken cancellationToken)
    {
        var id = Required(serverId, nameof(serverId));
        var stored = connection
            ? await settings.SetConnectionCredentialAsync(id, secret, cancellationToken)
            : await settings.SetMcpCredentialAsync(id, secret, cancellationToken);
        var subject = connection ? "connection" : "MCP server";
        return stored
            ? builder.Applied(secret is null ? $"Cleared the {subject}'s credential." : $"Stored a credential for the {subject}.")
            : builder.Failed($"No {subject} with that id.");
    }

    private async Task<AppWriteResult> SetCommandRuleAsync(AppWriteBuilder builder, Guid? projectId, Guid? chatId,
        CommandRulePayload? payload, CancellationToken cancellationToken)
    {
        var rule = Required(payload, "commandRule");
        var saved = await commandRules.AddAsync(new CreateCommandRuleRequest(rule.Scope,
            rule.Scope == CommandRule.Global ? null : projectId, rule.Scope == CommandRule.Chat ? chatId : null,
            rule.Pattern, rule.Decision, rule.Tool ?? CommandRule.ProcessRun), cancellationToken);
        return builder.Applied($"Set '{saved.Pattern}' to {saved.Decision} ({saved.Scope.ToLowerInvariant()}).",
            current: Element(saved, reply.Json));
    }

    private async Task<AppWriteResult> RemoveCommandRuleAsync(AppWriteBuilder builder, Guid? ruleId,
        CancellationToken cancellationToken) =>
        await commandRules.RemoveAsync(Required(ruleId, nameof(ruleId)), cancellationToken)
            ? builder.Applied("Removed one command rule.")
            : builder.Failed("No command rule with that id.");

    private static ToolPolicySettings Policy(ToolPolicyPayload payload) => new(
        payload.ServerId, payload.Name, payload.SchemaHash, payload.Decision, payload.MaxCallsPerRun, payload.TimeoutSeconds);

    private static McpToolPolicySettings GlobalPolicy(ToolPolicyPayload payload) => new(
        payload.ServerId, payload.Name, payload.SchemaHash, payload.Decision, payload.MaxCallsPerRun, payload.TimeoutSeconds);

    private static JsonElement Element<T>(T value, JsonSerializerOptions options) => JsonSerializer.SerializeToElement(value, options);

    private static Guid Required(Guid? value, string name) =>
        value ?? throw new ArgumentException($"'{name}' is required for this operation.", name);

    private static T Required<T>(T? value, string name) where T : class =>
        value ?? throw new ArgumentException($"'{name}' is required for this operation.", name);

    private static string Text(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"'{name}' is required for this operation.", name) : value;
}
