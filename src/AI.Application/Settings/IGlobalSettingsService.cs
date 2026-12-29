namespace AI.Application.Settings;

using AI.Contracts.Settings;

public interface IGlobalSettingsService
{
    Task<GlobalSettings> GetAsync(CancellationToken cancellationToken);

    Task<GlobalSettings> SaveAsync(SaveGlobalSettingsRequest request, CancellationToken cancellationToken);

    Task<GlobalSettings> UpsertConnectionAsync(ConnectionSettings connection, ConnectionSettings? expected,
        CancellationToken cancellationToken);
    Task<GlobalSettings> RemoveConnectionAsync(Guid id, ConnectionSettings expected, CancellationToken cancellationToken);
    /// <summary>
    /// Adds a copy of a saved connection — every field and its API key — and returns the settings
    /// that include it. The copy gets a new id and a name derived from the source ("name (2)",
    /// "name (3)" …), and is not the default; the source's key is never sent to the caller.
    /// Throws <see cref="KeyNotFoundException"/> when there is no such connection.
    /// </summary>
    Task<GlobalSettings> DuplicateConnectionAsync(Guid id, CancellationToken cancellationToken);
    Task<GlobalSettings> UpsertMcpServerAsync(McpServerSettings server, McpServerSettings? expected,
        CancellationToken cancellationToken);
    Task<GlobalSettings> RemoveMcpServerAsync(Guid id, McpServerSettings expected, CancellationToken cancellationToken);

    Task<bool> SetConnectionCredentialAsync(Guid id, string? value, CancellationToken cancellationToken);

    Task<bool> SetMcpCredentialAsync(Guid id, string? value, CancellationToken cancellationToken);
    Task<bool> SetAcpMcpHeadersAsync(Guid id, AcpMcpHeaders request, CancellationToken cancellationToken);
    Task<GlobalSettings> SetToolPolicyAsync(McpToolPolicySettings policy, CancellationToken cancellationToken);
    Task<GlobalSettings> RemoveToolPolicyAsync(Guid serverId, string name, string schemaHash, CancellationToken cancellationToken);

    /// <summary>Applied on its own, like a theme: the switches are not part of the connections editor's save.</summary>
    Task<GlobalSettings> SetChatAutomationAsync(ChatAutomationSettings automation, CancellationToken cancellationToken);

    /// <summary>
    /// Asks the endpoint in <paramref name="request"/> for the models it serves through
    /// <c>GET /v1/models</c>. The key typed in the request wins; otherwise the credential saved for
    /// <paramref name="connectionId"/>, if any, is sent in an <c>Authorization: Bearer</c> header.
    /// The connection does not have to be saved yet. Throws <see cref="ArgumentException"/> for an
    /// empty or malformed Base URL and <see cref="InvalidOperationException"/> when the endpoint
    /// cannot be reached, times out, refuses, or answers with something that is not JSON.
    /// </summary>
    Task<IReadOnlyList<ResolvedModelInfo>> ResolveConnectionModelsAsync(
        Guid connectionId, ResolveConnectionModelsRequest request, CancellationToken cancellationToken);
}
