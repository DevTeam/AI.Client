// ReSharper disable NotAccessedPositionalProperty.Global

namespace AI.Contracts.Settings;

/// <summary>HTTP headers supplied by an ACP client, bound to the endpoint it configured.</summary>
public sealed record AcpMcpHeaders(string Url, IReadOnlyDictionary<string, string> Headers)
{
    public const string SecretScope = "acp-mcp-headers";
}

/// <param name="ProjectOnly">
/// Offered only in projects whose security settings bind the server and enable it, instead of in every
/// project that does not switch it off. A server an editor passes to the ACP agent is one: it belongs to
/// the project of that editor's workspace (docs/42-ide-integration-acp.md).
/// </param>
public sealed record McpServerSettings(
    Guid Id,
    string Name,
    string Transport,
    bool Enabled,
    string Policy,
    string? Url,
    string? Command,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    IReadOnlyList<McpEnvironmentVariableSettings> EnvironmentVariables,
    bool HasCredential,
    bool ModernProtocolOnly = false,
    bool ProjectOnly = false)
{
    public string? ComponentIcon { get; init; }
    public string? ComponentVersion { get; init; }

    /// <summary>Whether a project with <paramref name="binding"/> (its entry for this server, if any) offers the server.</summary>
    public bool OfferedWith(Projects.McpServerSettings? binding) =>
        ProjectOnly ? binding is { Enabled: true } : binding is not { Enabled: false };
}
