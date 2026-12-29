namespace AI.Web.Settings;

using AI.Contracts.Settings;

public interface IGlobalSettingsApi
{
    Task<McpBundleInfo[]> BundlesAsync();
    Task<McpBundleInfo> ImportBundleAsync(byte[] data, string? digest, string? root);
    Task RemoveBundleAsync(Guid id);
    Task<LocalModelStatus> GetLocalModelStatusAsync(CancellationToken cancellationToken);
    /// <summary>Starts a failed local model again; the answer is its status either way.</summary>
    Task<LocalModelStatus> RetryLocalModelAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<McpToolInfo>> GetDefaultToolsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<McpToolInfo>> DiscoverMcpToolsAsync(DiscoverMcpToolsRequest request, CancellationToken cancellationToken);
    Task<GlobalSettings> GetAsync(CancellationToken cancellationToken);
    Task<BackgroundAssistantStatus> GetBackgroundAssistantAsync(CancellationToken cancellationToken);
    Task ReportUserActivityAsync(UserActivityReport activity, CancellationToken cancellationToken);
    /// <summary>Closes the away digest this client has read; a later away period starts a new one.</summary>
    Task AcknowledgeAssistantDigestAsync(Guid digestId, CancellationToken cancellationToken);

    Task<GlobalSettings> UpsertConnectionAsync(ConnectionSettings item, ConnectionSettings? expected, CancellationToken cancellationToken);
    Task<GlobalSettings> RemoveConnectionAsync(Guid id, ConnectionSettings expected, CancellationToken cancellationToken);

    /// <summary>
    /// Adds a copy of a saved connection, its key included. The Host names the copy and keeps the
    /// key on its side; the answer is the settings that include it.
    /// </summary>
    Task<GlobalSettings> DuplicateConnectionAsync(Guid id, CancellationToken cancellationToken);
    Task<GlobalSettings> UpsertMcpServerAsync(McpServerSettings item, McpServerSettings? expected, CancellationToken cancellationToken);
    Task<GlobalSettings> RemoveMcpServerAsync(Guid id, McpServerSettings expected, CancellationToken cancellationToken);
    Task<GlobalSettings> SetToolPolicyAsync(McpToolPolicySettings policy, CancellationToken cancellationToken);

    Task SetConnectionCredentialAsync(Guid id, string? value, CancellationToken cancellationToken);

    Task SetMcpCredentialAsync(Guid id, string? value, CancellationToken cancellationToken);
    Task<GlobalSettings> RemoveToolPolicyAsync(Guid serverId, string name, string schemaHash, CancellationToken cancellationToken);
    Task<GlobalSettings> SetChatAutomationAsync(ChatAutomationSettings automation, CancellationToken cancellationToken);

    /// <summary>The global command rules, and those of the project and chat when they are given.</summary>
    Task<IReadOnlyList<CommandRule>> GetCommandRulesAsync(Guid? projectId, Guid? chatId, CancellationToken cancellationToken);
    Task<CommandRule> AddCommandRuleAsync(CreateCommandRuleRequest request, CancellationToken cancellationToken);
    Task RemoveCommandRuleAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Asks the endpoint typed into the connection editor for the models it serves. Returns an
    /// empty array when the endpoint answers with no models; throws
    /// <see cref="HttpRequestException"/> when the Host itself is unreachable and
    /// <see cref="InvalidOperationException"/> with the Host's one-line explanation otherwise
    /// (bad URL, endpoint unreachable, timeout, error status with a body preview).
    /// </summary>
    Task<IReadOnlyList<ResolvedModelInfo>> GetConnectionModelsAsync(
        Guid id, ResolveConnectionModelsRequest request, CancellationToken cancellationToken);
    Task<ImageProbeResult> TestConnectionImageAsync(Guid id, ImageProbeRequest request, CancellationToken cancellationToken);
}
