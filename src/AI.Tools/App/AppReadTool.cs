namespace AI.Mcp.App;

using AI.Application.Chats;
using AI.Application.Chat;
using AI.Application.Usage;
using AI.Application.Schedules;
using AI.Contracts.Schedules;
using AI.Application.Instructions;
using AI.Application.Memory;
using AI.Application.Projects;
using AI.Application.Runs;
using AI.Application.Resources;
using AI.Application.Settings;
using AI.Application.Skills;
using AI.Application.Tools;
using AI.Application.Tools.Commands;
using AI.Contracts.Chats;
using AI.Contracts.Settings;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

/// <summary>What <c>app_read</c> can be pointed at. Every value answers with the same page shape.</summary>
public enum AppResource
{
    /// <summary>All projects, as summaries.</summary>
    Projects,

    /// <summary>One project including its directory grants, MCP server bindings and tool policies.</summary>
    Project,

    /// <summary>The chats of one project, as summaries.</summary>
    Chats,

    /// <summary>
    /// One chat's title, endpoint, branches and tool policies, without its messages, and the effective settings of
    /// 'branchId' (the current branch by default) with where each comes from.
    /// </summary>
    Chat,

    /// <summary>The messages of one chat, optionally only those on one branch.</summary>
    Messages,

    /// <summary>Every run the Host is tracking: status, queue, pending approval, last error.</summary>
    Runs,

    /// <summary>Global settings: connections, MCP servers and tool policies. Never any secret.</summary>
    Settings,

    /// <summary>Models advertised by an OpenAI-compatible API. Use resourceId for a saved connection, or query for a new Base URL.</summary>
    ConnectionModels,

    /// <summary>
    /// Messages matching 'query' across every chat, or within whatever 'projectId', 'chatId' and
    /// 'branchId' narrow it to. Returns a snippet around each match, not the whole message.
    /// </summary>
    Search,
    /// <summary>Reusable file and directory references of one project.</summary>
    Resources,
    /// <summary>Named reviews created in one chat, across all its branches.</summary>
    Reviews,
    /// <summary>One mutable review, including a bounded number of comments.</summary>
    Review,
    /// <summary>
    /// Long-term memory of the person and of the project: every entry, one entry by resourceId, or
    /// the enabled entries matching 'query'.
    /// </summary>
    Memory,
    /// <summary>
    /// The project's instructions document with its revision, and the size and sources of each standing
    /// system prompt layer.
    /// </summary>
    Instructions,
    /// <summary>
    /// Built-in, User and Project skills of the project with source, kind, enabled state and revision.
    /// 'query' narrows them to an id or text and then also returns each full SKILL.md.
    /// </summary>
    Skills,
    WorkspaceSkillDiagnostics,

    /// <summary>Declared MCP tools and default decisions of one enabled server selected by resourceId; calls no tools.</summary>
    McpTools,

    /// <summary>
    /// Command rules for process_run and the file tools: the global ones, and those of projectId and chatId
    /// (the current project and chat by default).
    /// </summary>
    CommandRules,
    Usage,
    HistoryCheckpoints,
    TurnActivity,
    Schedules,
    Team,
    RecentChats,
    DiffSources,
    HostStatus,
}

[McpServerToolType]
public sealed class AppReadTool(
    IProjectService projects,
    IChatService chats,
    IGlobalSettingsService settings,
    IChatSearchService search,
    ITokenUsageService usage,
    Func<IAppHostStatus> hostStatus,
    IClock clock,
    IHistoryCheckpointService checkpoints,
    IChatTeamRosterCalculator roster,
    IChatScheduleStore schedules,
    IResourceService resources,
    IReviewService reviews,
    IMemoryService memory,
    IProjectInstructionsService projectInstructions,
    IStandingInstructions standing,
    ISkillCatalog skills,
    Func<IChatRunDispatcher> runs,
    Func<IToolSessionFactory> toolSessions,
    IToolDefaultDecision toolDefaults,
    IChatBranchSettingsResolver branchSettings,
    ICommandRuleService commandRules,
    IAppToolReply reply, IWorkspaceSkillCatalog? workspace = null) : IAppTool
{
    public McpServerTool Create(ToolRunContext run, IAppToolReply reply) => new Session(this, run, reply).Create();

    private sealed class Session(AppReadTool tool, ToolRunContext run, IAppToolReply reply)
    {
        public McpServerTool Create() => McpServerTool.Create(ReadAsync,
            new McpServerToolCreateOptions
            {
                SerializerOptions = reply.Json,
                Description = "Read this application's own data: projects, chats, messages, runs, resources and global settings. "
                              + "Chats and Search accept archiveScope (Active by default, Archived or All). Chats accept "
                              + "activityBefore (exclusive) and activityAfter (inclusive), with explicit time zone offsets, filtering LastActivityAt before paging. "
                              + "Projects and Project report primaryDirectory when selected. Read Project for directoryGrants and revision. "
                              + "'Projects' and 'Settings' need no ids. 'Project', 'Chats', 'Resources', 'Chat', 'Messages', "
                              + "'Reviews' and 'Review' use projectId; the last four also use chatId, and 'Review' needs resourceId. "
                              + "'Messages' omits the body of tool results (contentOmitted); pass a message id as resourceId to read that one message whole. "
                              + "For 'Messages', afterMessageId returns only later messages on the selected branch; retain the last seen id to read changes without replaying the branch. "
                              + "'ConnectionModels' fetches the provider's model catalog: resourceId selects a saved connection "
                              + "and uses its stored key and URL; otherwise query must be an absolute HTTP Base URL and no key is sent. "
                              + "'McpTools' needs resourceId of an enabled MCP server from Settings. It returns a compact policy "
                              + "inventory by default: names, schema hashes, default decisions, annotations, short descriptions and "
                              + "parameter names. query selects one exact original tool name and returns its full schema; "
                              + "includeSchemas=true returns full schemas for a whole page, which is large and rarely needed. "
                              + "Project, Chat and Settings list saved overrides only; an absent rule uses the tool's default decision. "
                              + "A server policy of Ask does not make all its tools Ask. "
                              + "'CommandRules' lists the rules that decide calls of process_run and the file tools by what they run or change, "
                              + "global and of the current project and chat. "
                              + "Discovery connects to that server but calls no tools and grants no directory access. "
                              + "Omitted chatId for 'Chat', 'Messages' and 'Reviews' means the current chat. "
                              + "'Memory' lists the user's and the project's long-term memory; pass resourceId for one entry or "
                              + "query to search. 'Instructions' returns the project instructions and their revision. 'Skills' lists "
                              + "built-in, User, Project and workspace skills in scope; pass a skill id or text as query "
                              + "and targetPath for a nested workspace skill. WorkspaceSkillDiagnostics lists discovery issues. "
                              + "For these project-scoped resources, omitted projectId means the current project. "
                              + "'Runs' accepts optional projectId, chatId and branchId filters. 'Search' accepts the same optional "
                              + "filters and requires query. Search takes from/to timestamps and order Stable (paged) or Newest (one page). "
                              + "HostStatus reports version, cached update status and local model availability. "
                              + "Usage with chatId returns lifetime totals then turns and defaults to the current project. Supply projectId for another project's chat. "
                              + "Without chatId, Usage reports from/to (default last 30 days) across all projects unless projectId is supplied. "
                              + "Chat includes the branch context and turn usage when available. Team and HistoryCheckpoints default to the current chat. "
                              + "TurnActivity needs the starting user message id as resourceId and shows intermediate messages on the selected branch. "
                              + "Schedules lists all schedules by due time, RecentChats lists active unscheduled conversations by activity. "
                              + "Filter either by projectId. DiffSources lists only repositories with uncommitted changes. Results are paged: pass "
                              + "the returned 'nextCursor' back to continue, and expect 'truncated' when a page ended on a limit "
                              + "rather than on 'limit' items. API keys are never returned — a connection only reports whether "
                              + "it has one. Call this before any change, because every mutating tool here needs the current "
                              + "revision of what it is changing."
            });

        [McpServerTool(Name = "app_read", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
            UseStructuredContent = true, OutputSchemaType = typeof(AppReadResult))]
        private Task<CallToolResult> ReadAsync(
            AppResource resource,
            Guid? projectId = null,
            Guid? chatId = null,
            Guid? branchId = null,
            Guid? resourceId = null,
            Guid? afterMessageId = null,
            string? cursor = null,
            int limit = Paging.DefaultLimit,
            string? query = null,
            bool isRegex = false,
            bool ignoreCase = true,
            string[]? roles = null,
            ChatArchiveScope archiveScope = ChatArchiveScope.Active,
            DateTimeOffset? activityBefore = null,
            DateTimeOffset? activityAfter = null,
            bool? includeSchemas = null,
            string? targetPath = null,
            DateTimeOffset? from = null,
            DateTimeOffset? to = null,
            ChatSearchOrder order = ChatSearchOrder.Stable,
            CancellationToken cancellationToken = default) =>
            tool.ReadAsync(run, resource, projectId, chatId, branchId, resourceId, afterMessageId, cursor, limit, query, isRegex,
                ignoreCase, roles, archiveScope, activityBefore, activityAfter, includeSchemas, targetPath, from, to, order, cancellationToken);
    }

    private async Task<CallToolResult> ReadAsync(
        ToolRunContext run,
        AppResource resource,
        Guid? projectId = null,
        Guid? chatId = null,
        Guid? branchId = null,
        Guid? resourceId = null,
        Guid? afterMessageId = null,
        string? cursor = null,
        int limit = Paging.DefaultLimit,
        string? query = null,
        bool isRegex = false,
        bool ignoreCase = true,
        string[]? roles = null,
        ChatArchiveScope archiveScope = ChatArchiveScope.Active,
        DateTimeOffset? activityBefore = null,
        DateTimeOffset? activityAfter = null,
        bool? includeSchemas = null,
        string? targetPath = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        ChatSearchOrder order = ChatSearchOrder.Stable,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (resource == AppResource.Usage)
            {
                if (chatId is { } chat)
                {
                    if (from is not null || to is not null)
                        throw new ArgumentException("Omit chatId for a period report.");
                    var project = projectId ?? run.ProjectId;
                    if (!await chats.ExistsAsync(project, chat, cancellationToken)) throw new InvalidOperationException("Chat not found.");
                    var totals = await usage.GetChatAsync(project, chat, cancellationToken);
                    var rows = new List<object> { new { totals.ProjectId, totals.ChatId, totals.Totals, totals.ByPurpose, totals.RateLimits } };
                    rows.AddRange(totals.Turns.OrderByDescending(turn => turn.StartedAt));
                    return reply.Reply(Paging.Page("Usage", rows, cursor, limit, reply.Json));
                }
                var end = to ?? clock.UtcNow;
                var report = await usage.GetReportAsync(from ?? end.AddDays(-30), end, projectId, cancellationToken);
                return reply.Reply(Paging.Page("Usage", [report], cursor, limit, reply.Json));
            }
            if (resource is AppResource.Team or AppResource.TurnActivity or AppResource.HistoryCheckpoints or AppResource.DiffSources
                or AppResource.Project or AppResource.Chats or AppResource.Chat or AppResource.Messages
                or AppResource.Resources or AppResource.Reviews or AppResource.Review or AppResource.Memory
                or AppResource.Instructions or AppResource.Skills or AppResource.WorkspaceSkillDiagnostics or AppResource.CommandRules)
                projectId ??= run.ProjectId == Guid.Empty ? null : run.ProjectId;
            // Chat-scoped reads of the project the run is in default to the run's own chat.
            if (resource is AppResource.Team or AppResource.TurnActivity or AppResource.HistoryCheckpoints
                or AppResource.Chat or AppResource.Messages or AppResource.Reviews or AppResource.CommandRules
                && projectId == run.ProjectId && run.ChatId != Guid.Empty)
                chatId ??= run.ChatId;
            // A read of the run's own chat describes the settings of the branch the run is on.
            if (resource is AppResource.Chat or AppResource.Team or AppResource.TurnActivity && chatId == run.ChatId && run.ChatId != Guid.Empty)
                branchId ??= run.BranchId;
            if (resource == AppResource.Search)
                return reply.Reply(await SearchAsync(projectId, chatId, branchId, cursor, limit, query, isRegex, ignoreCase,
                    roles, archiveScope, from, to, order, cancellationToken));
            return reply.Reply(await PageAsync(resource, projectId, chatId, branchId, resourceId, afterMessageId, cursor, limit, query,
                archiveScope, activityBefore, activityAfter, includeSchemas, run, targetPath, cancellationToken));
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return reply.Reply(new AppReadResult(resource.ToString(), [], null, false, 0, 0, error.Message), true);
        }
    }

    /// <summary>
    /// Search answers in the same page shape as every other resource, so one tool keeps one result
    /// contract. Its own limits — matches, characters, messages examined — live with the search.
    /// </summary>
    private async Task<AppReadResult> SearchAsync(
        Guid? projectId, Guid? chatId, Guid? branchId, string? cursor, int limit, string? query,
        bool isRegex, bool ignoreCase, string[]? roles, ChatArchiveScope archiveScope,
        DateTimeOffset? from, DateTimeOffset? to, ChatSearchOrder order, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("'query' is required to search.", nameof(query));
        var found = await search.SearchAsync(new ChatSearchRequest(query, projectId, chatId, branchId,
            isRegex, ignoreCase, roles, from, to, limit, cursor, archiveScope, order), cancellationToken);
        if (found.Error is { } error) throw new ArgumentException(error, nameof(query));
        var items = found.Matches
            .Select(match => JsonSerializer.SerializeToElement(match, reply.Json))
            .ToArray();
        // 'total' is how many matches this page holds, not how many exist: counting the rest would
        // mean scanning everything, which is the cost the limits exist to avoid.
        return new AppReadResult("Search", items, found.NextCursor, found.Truncated, items.Length, items.Length, null);
    }

    private async Task<AppReadResult> PageAsync(
        AppResource resource, Guid? projectId, Guid? chatId, Guid? branchId, Guid? resourceId,
        Guid? afterMessageId, string? cursor, int limit,
        string? query, ChatArchiveScope archiveScope, DateTimeOffset? activityBefore, DateTimeOffset? activityAfter,
        bool? includeSchemas, ToolRunContext run, string? targetPath, CancellationToken cancellationToken)
    {
        switch (resource)
        {
            case AppResource.McpTools:
            {
                var id = Required(resourceId, nameof(resourceId));
                var global = await settings.GetAsync(cancellationToken);
                var server = global.McpServers.SingleOrDefault(item => item.Id == id)
                    ?? throw new ArgumentException("MCP server not found.", nameof(resourceId));
                if (!server.Enabled || server.Policy == "Deny")
                    throw new InvalidOperationException("MCP server is disabled or denied; discovery did not start it.");
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    await using var session = await toolSessions().OpenAsync([], new HashSet<Guid> { id },
                        ToolRunContext.Discovery, deadline.Token);
                    if (session.Tools.Count == 0)
                        throw new InvalidOperationException("The MCP server connected successfully but declared no tools.");
                    var declared = session.Tools.Where(tool => string.IsNullOrWhiteSpace(query)
                        || tool.OriginalName.Equals(query, StringComparison.Ordinal)).ToArray();
                    // Full schemas of a whole server run to tens of thousands of tokens and stay in the
                    // context for the rest of the run, so they come only for the one tool asked for by name.
                    if (includeSchemas ?? !string.IsNullOrWhiteSpace(query))
                        return Paging.Page("McpTools", declared.Select(tool => new
                        {
                            tool.ServerId, Name = tool.OriginalName, tool.SchemaHash,
                            DefaultDecision = toolDefaults.GetDecision(tool.ServerId, tool.OriginalName),
                            tool.Descriptor.Description, tool.Descriptor.InputSchema, tool.Descriptor.Annotations
                        }).ToArray(), cursor, limit, reply.Json);
                    return Paging.Page("McpTools", declared.Select(tool => new
                    {
                        tool.ServerId, Name = tool.OriginalName, tool.SchemaHash,
                        DefaultDecision = toolDefaults.GetDecision(tool.ServerId, tool.OriginalName),
                        Description = tool.Descriptor.Description is { Length: > 240 } description
                            ? description[..240] + "…" : tool.Descriptor.Description,
                        Parameters = ParameterNames(tool.Descriptor.InputSchema),
                        tool.Descriptor.Annotations
                    }).ToArray(), cursor, limit, reply.Json);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new InvalidOperationException("MCP tool discovery timed out.");
                }
            }
            case AppResource.HostStatus:
                return Paging.Page("HostStatus", [hostStatus().Read()], cursor, limit, reply.Json);
            case AppResource.DiffSources:
                return Paging.Page("DiffSources", await resources.ListDiffSourcesAsync(Required(projectId, nameof(projectId)),
                    cancellationToken), cursor, limit, reply.Json);
            case AppResource.HistoryCheckpoints:
                return Paging.Page("HistoryCheckpoints", await checkpoints.ListAsync(Required(projectId, nameof(projectId)),
                    Required(chatId, nameof(chatId)), cancellationToken), cursor, limit, reply.Json);
            case AppResource.RecentChats:
            case AppResource.Schedules:
                return await ListConversationsAsync(resource, projectId, chatId, branchId, cursor, limit, cancellationToken);
            case AppResource.Projects:
                return Paging.Page("Projects", await projects.ListAsync(cancellationToken), cursor, limit, reply.Json);
            case AppResource.Project:
            {
                var project = await projects.GetAsync(Required(projectId, nameof(projectId)), cancellationToken)
                    ?? throw new InvalidOperationException("Project not found.");
                return Paging.Page("Project", [project], cursor, limit, reply.Json);
            }
            case AppResource.Chats:
                return Paging.Page("Chats", (await chats.ListAsync(Required(projectId, nameof(projectId)), cancellationToken))
                    .Where(chat => archiveScope == ChatArchiveScope.All || (chat.ArchivedAt is not null) == (archiveScope == ChatArchiveScope.Archived))
                    .Where(chat => activityBefore is not { } before || chat.LastActivityAt < before)
                    .Where(chat => activityAfter is not { } after || chat.LastActivityAt >= after)
                    .ToArray(), cursor, limit, reply.Json);
            case AppResource.TurnActivity:
            {
                var project = Required(projectId, nameof(projectId));
                var chat = Required(chatId, nameof(chatId));
                var turn = Required(resourceId, nameof(resourceId));
                var header = await chats.GetHeaderAsync(project, chat, cancellationToken);
                var leaf = header?.Branches?.SingleOrDefault(item => item.Id == (branchId ?? chat))?.HeadMessageId
                    ?? throw new InvalidOperationException("Branch has no messages or does not exist.");
                var activity = await chats.GetTurnActivityAsync(project, chat, turn, leaf, cancellationToken)
                    ?? throw new InvalidOperationException("Turn not found on this branch.");
                return Paging.Page("TurnActivity", activity.Messages, cursor, limit, reply.Json);
            }
            case AppResource.Team:
            case AppResource.Chat:
            {
                var chat = resource == AppResource.Team ? await LoadChatAsync(projectId, chatId, cancellationToken)
                    : await chats.GetHeaderAsync(Required(projectId, nameof(projectId)), Required(chatId, nameof(chatId)),
                        cancellationToken) ?? throw new InvalidOperationException("Chat not found.");
                var snapshots = (await runs().GetSnapshotAsync(cancellationToken))
                    .Where(snapshot => snapshot.ProjectId == projectId && snapshot.ChatId == chat.Id).ToArray();
                if (resource == AppResource.Team)
                    return Paging.Page("Team", [roster.Calculate(chat, snapshots, branchId ?? chat.Id)], cursor, limit, reply.Json);
                var selected = snapshots.FirstOrDefault(snapshot => snapshot.BranchId == (branchId ?? chat.Id));
                // Messages are their own resource: a chat read would otherwise always drag the
                // whole transcript along, and no caller asking for a title wants that.
                var item = JsonSerializer.SerializeToNode(chat, reply.Json)!.AsObject();
                if (selected is not null)
                {
                    item["context"] = JsonSerializer.SerializeToNode(selected.Context, reply.Json);
                    item["turnUsage"] = JsonSerializer.SerializeToNode(RunSnapshotView.Compact(selected).TurnUsage, reply.Json);
                }
                item["effectiveBranchSettings"] = JsonSerializer.SerializeToNode(
                    branchSettings.Effective(chat, branchId ?? chat.Id), reply.Json);
                return Paging.Page("Chat", [item], cursor, limit, reply.Json);
            }
            case AppResource.Messages:
            {
                var chat = await LoadChatAsync(projectId, chatId, cancellationToken);
                // A tool's output goes without its body, as in the transcript: one file read or an
                // earlier read of this branch is easily larger than the rest of the page, and each
                // read would carry the previous one inside it. resourceId reads one message whole.
                if (resourceId is { } messageId)
                    return Paging.Page("Messages", [chat.Messages.SingleOrDefault(message => message.Id == messageId)
                        ?? throw new InvalidOperationException("Message not found.")], cursor, limit, reply.Json);
                var branchMessages = Branch(chat, branchId);
                if (afterMessageId is { } after)
                {
                    var position = branchMessages.ToList().FindIndex(message => message.Id == after);
                    if (position < 0) throw new ArgumentException("'afterMessageId' is not on this branch.");
                    branchMessages = branchMessages.Skip(position + 1).ToArray();
                }
                return Paging.Page("Messages", branchMessages.Select(message => message is { Role: "Tool", Content.Length: > 0 }
                    ? message with { Content = string.Empty, ContentOmitted = true } : message).ToArray(), cursor, limit, reply.Json);
            }
            case AppResource.Runs:
            {
                var snapshots = await runs().GetSnapshotAsync(cancellationToken);
                var filtered = snapshots
                    .Where(run => projectId is not { } project || run.ProjectId == project)
                    .Where(run => chatId is not { } chat || run.ChatId == chat)
                    .Where(run => branchId is not { } branch || run.BranchId == branch)
                    .Select(RunSnapshotView.Compact)
                    .ToArray();
                return Paging.Page("Runs", filtered, cursor, limit, reply.Json);
            }
            case AppResource.Settings:
                return Paging.Page("Settings", [await settings.GetAsync(cancellationToken)], cursor, limit, reply.Json);
            case AppResource.CommandRules:
                return Paging.Page("CommandRules", await commandRules.ListAsync(projectId, chatId, cancellationToken),
                    cursor, limit, reply.Json);
            case AppResource.ConnectionModels:
            {
                // A stored key may only go to its stored endpoint. Never combine an arbitrary
                // URL supplied by the model with another connection's credential.
                var baseUrl = query;
                if (resourceId is { } connectionId)
                {
                    var connection = (await settings.GetAsync(cancellationToken)).Connections
                        .SingleOrDefault(item => item.Id == connectionId)
                        ?? throw new InvalidOperationException("Connection not found.");
                    if (!string.IsNullOrWhiteSpace(query))
                        throw new ArgumentException("Use resourceId alone for a saved connection; query is only for a new Base URL.");
                    baseUrl = connection.BaseUrl;
                }
                if (string.IsNullOrWhiteSpace(baseUrl))
                    throw new ArgumentException("'query' (Base URL) or 'resourceId' (saved connection) is required.");
                var models = await settings.ResolveConnectionModelsAsync(resourceId ?? Guid.CreateVersion7(),
                    new AI.Contracts.Settings.ResolveConnectionModelsRequest(baseUrl), cancellationToken);
                return Paging.Page("ConnectionModels", models, cursor, limit, reply.Json);
            }
            case AppResource.Resources:
                return Paging.Page("Resources", await resources.ListAsync(Required(projectId, nameof(projectId)), cancellationToken),
                    cursor, limit, reply.Json);
            case AppResource.Reviews:
            {
                var items = await reviews.ListAsync(Required(projectId, nameof(projectId)),
                    Required(chatId, nameof(chatId)), cancellationToken);
                var summaries = items.Select(item => new { item.Id, item.Name, item.SourceMessageId,
                    item.SourceCreatedAt, item.Files, CommentCount = item.Comments.Count, item.UpdatedAt }).ToArray();
                return Paging.Page("Reviews", summaries, cursor, limit, reply.Json);
            }
            case AppResource.Review:
            {
                var item = await reviews.GetAsync(Required(projectId, nameof(projectId)),
                    Required(chatId, nameof(chatId)), Required(resourceId, nameof(resourceId)), cancellationToken)
                    ?? throw new InvalidOperationException("Review not found.");
                var bounded = new { item.Id, item.Name, item.SourceMessageId, item.Files,
                    Comments = item.Comments.Take(40).Select(comment => comment with
                    { Body = comment.Body[..Math.Min(comment.Body.Length, 1000)] }).ToArray(),
                    RemainingComments = Math.Max(0, item.Comments.Count - 40), item.Revision };
                return Paging.Page("Review", [bounded], cursor, limit, reply.Json);
            }
            case AppResource.Memory:
            {
                if (resourceId is { } entryId)
                    return Paging.Page("Memory", [await memory.GetAsync(entryId, projectId, cancellationToken)
                        ?? throw new InvalidOperationException("Memory entry not found.")], cursor, limit, reply.Json);
                var entries = string.IsNullOrWhiteSpace(query)
                    ? await memory.ListAsync(projectId, cancellationToken)
                    : await memory.SearchAsync(query, projectId, cancellationToken);
                return Paging.Page("Memory", entries, cursor, limit, reply.Json);
            }
            case AppResource.Instructions:
            {
                var id = Required(projectId, nameof(projectId));
                var stored = await projectInstructions.GetAsync(id, cancellationToken)
                    ?? throw new InvalidOperationException("Project not found.");
                // The layer text itself is already in the model's own system prompt; repeating it
                // here would only spend the context twice.
                var preview = await standing.BuildAsync(id, true, cancellationToken);
                return Paging.Page("Instructions", [new
                {
                    Instructions = stored,
                    Layers = preview.Layers.Select(layer => new
                        { layer.Key, layer.Title, layer.Sources, layer.Tokens, layer.BudgetTokens, layer.Truncated }).ToArray()
                }], cursor, limit, reply.Json);
            }
            case AppResource.Skills:
            {
                var paths = projectId == run.ProjectId ? run.WorkspaceSkillTargets(targetPath) : [];
                var all = await skills.ListForPathsAsync(projectId, paths, cancellationToken);
                if (projectId == run.ProjectId && query is not null && query == run.InvokedSkillId
                    && !all.Any(skill => skill.Id == query)
                    && await skills.GetByIdAsync(query, projectId, cancellationToken) is { } invoked)
                    all = [.. all, invoked with { Id = query }];
                var active = all.GroupBy(skill => skill.Id, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.MaxBy(skill => skill.ScopePriority())!, StringComparer.Ordinal);
                all = all.Where(skill => !skill.DisableModelInvocation
                    || projectId == run.ProjectId && skill.Id == run.InvokedSkillId).ToArray();
                var matched = string.IsNullOrWhiteSpace(query)
                    ? all
                    : all.Where(skill => skill.Id == query || skill.Aliases?.Contains(query) == true
                        || skill.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || skill.Description.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
                var exact = matched.Where(skill => skill.Id == query || skill.Aliases?.Contains(query) == true).ToArray();
                // Without a query this is a catalog; the documents themselves are only worth their
                // size once the caller has said which skill it is about to change.
                var withContent = !string.IsNullOrWhiteSpace(query);
                return Paging.Page("Skills", (exact.Length > 0 ? exact : matched)
                    .OrderByDescending(skill => ReferenceEquals(skill, active[skill.Id])).Select(skill => new
                {
                    skill.Id, skill.Name, skill.Description, skill.Source, skill.Kind, skill.Enabled, skill.Revision,
                    skill.Aliases, skill.AllowedTools, skill.UserInvocable, skill.DisableModelInvocation, skill.Fork,
                    IsActiveVersion = ReferenceEquals(skill, active[skill.Id]), skill.ArgumentHint, skill.Workspace,
                    Content = withContent ? skill.Content : null
                }).ToArray(), cursor, limit, reply.Json);
            }
            case AppResource.WorkspaceSkillDiagnostics:
            {
                var id = Required(projectId, nameof(projectId));
                var diagnostics = workspace is null ? []
                    : (await workspace.DiscoverAsync(id, cancellationToken)).Diagnostics;
                return Paging.Page("WorkspaceSkillDiagnostics", diagnostics, cursor, limit, reply.Json);
            }
            default:
                throw new ArgumentException("Unknown resource.", nameof(resource));
        }
    }

    private async Task<AppReadResult> ListConversationsAsync(AppResource resource, Guid? projectId,
        Guid? chatId, Guid? branchId, string? cursor, int limit, CancellationToken token)
    {
        var recent = new List<ChatSummary>();
        var scheduled = new List<(ChatSummary Chat, StoredScheduleOwner Owner)>();
        foreach (var project in await projects.ListAsync(token))
        {
            if (projectId.HasValue && projectId != project.Id) continue;
            var summaries = (await chats.ListAsync(project.Id, token))
                .Where(chat => chat.ArchivedAt is null && (chatId is null || chatId == chat.Id)).ToDictionary(chat => chat.Id);
            var owners = await schedules.ListAsync(project.Id, token);
            if (resource == AppResource.RecentChats)
            {
                var ids = owners.Select(owner => owner.ChatId).ToHashSet();
                recent.AddRange(summaries.Values.Where(chat => !chat.IsEmpty && !ids.Contains(chat.Id)));
                continue;
            }
            foreach (var owner in owners)
                if ((branchId is null || owner.BranchId == branchId) && summaries.TryGetValue(owner.ChatId, out var chat))
                    scheduled.Add((chat, owner));
        }
        if (resource == AppResource.RecentChats)
            return Paging.Page("RecentChats", recent.OrderByDescending(chat => chat.LastActivityAt).ThenBy(chat => chat.Id)
                .ToArray(), cursor, limit, reply.Json);
        var rows = scheduled.Select(pair => new
        {
            pair.Owner.ProjectId, pair.Owner.ChatId, pair.Owner.BranchId, pair.Chat.Title,
            pair.Owner.Schedule.Paused, pair.Owner.Schedule.Revision,
            DueAt = ScheduledChats.DueAt(pair.Owner.Schedule), FinishedAt = ScheduledChats.FinishedAt(pair.Owner.Schedule)
        }).OrderBy(row => row.DueAt ?? DateTimeOffset.MaxValue).ThenBy(row => row.BranchId).ToArray();
        return Paging.Page("Schedules", rows, cursor, limit, reply.Json);
    }

    private async Task<ChatDetails> LoadChatAsync(Guid? projectId, Guid? chatId, CancellationToken cancellationToken) =>
        await chats.GetAsync(Required(projectId, nameof(projectId)), Required(chatId, nameof(chatId)), cancellationToken)
        ?? throw new InvalidOperationException("Chat not found.");

    /// <summary>
    /// The messages a branch actually sees: its head and the chain of parents above it, oldest
    /// first. Sibling branches are left out, which is the same context the model itself is given.
    /// </summary>
    private static IReadOnlyList<ChatMessageView> Branch(ChatDetails chat, Guid? branchId)
    {
        if (branchId is not { } id) return chat.Messages;
        var branch = chat.Branches?.SingleOrDefault(item => item.Id == id)
            ?? throw new InvalidOperationException("Branch not found.");
        var byId = chat.Messages.ToDictionary(message => message.Id);
        var chain = new List<ChatMessageView>();
        var current = branch.HeadMessageId;
        while (current is { } messageId && byId.TryGetValue(messageId, out var message))
        {
            chain.Add(message);
            current = message.ParentId;
        }
        chain.Reverse();
        return chain;
    }

    private static Guid Required(Guid? value, string name) =>
        value ?? throw new ArgumentException($"'{name}' is required for this resource.", name);

    /// <summary>The top-level parameter names of a tool's input schema: what it can be asked to do, without the schema's bulk.</summary>
    private static string[] ParameterNames(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties)
                                                  && properties.ValueKind == JsonValueKind.Object
            ? properties.EnumerateObject().Select(property => property.Name).ToArray()
            : [];
}
