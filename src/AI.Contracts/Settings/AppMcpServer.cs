namespace AI.Contracts.Settings;

/// <summary>
/// The Host's own MCP server, which exposes the application's data — projects, chats, runs and
/// settings — as tools. It speaks the same protocol as any other server, but its transport is a
/// pair of in-process pipes rather than a child process, so it has no executable to configure.
/// </summary>
public static class AppMcpServer
{
    internal static IReadOnlySet<string> BrowserTools { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "browser_request_control", "browser_tabs", "browser_navigate", "browser_inspect", "browser_act", "browser_read",
        "browser_wait", "browser_screenshot", "browser_diagnostics", "browser_viewport"
    };

    // The original nine tools shared this exact MCP schema. Prefer an explicit current override.
    public static bool MatchesPolicy(Guid serverId, string name, string stored, string current) =>
        stored == current || serverId == Id && name != "browser_request_control" && BrowserTools.Contains(name)
        && stored == "83eee4f310786c134078204d53769a5b1bc4d90761fd3579d04d8dcf28585b80";

    public static readonly Guid Id = new("9f3d6c41-5a2e-4d0b-93f7-2c8a6e1b4d55");

    /// <summary>Transport name reserved for servers the Host hosts itself.</summary>
    public const string Transport = "InProcess";

    public static McpServerSettings Settings => new(Id, "App tools", Transport, true, "Ask", null,
        null, [], null, [], false);
}
