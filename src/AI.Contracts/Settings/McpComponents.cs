namespace AI.Contracts.Settings;

using Tools;

/// <summary>Only components registered by the host may run with host privileges.</summary>
public sealed record McpComponent(Guid Id, string Name, string Folder, string EntryPoint,
    IReadOnlyList<string> Skills, IReadOnlyList<string>? StdioArguments = null)
{
    public string AssemblyPath => Path.Combine(AppContext.BaseDirectory, "mcp", "components", Folder, EntryPoint);
    /// <summary>Null arguments require a dedicated, grant-aware connection registered in the host.</summary>
    public McpServerSettings StdioLaunch()
    {
        if (StdioArguments is null) throw new InvalidOperationException($"{Name} requires a custom MCP connection.");
        var managed = EntryPoint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        return Settings with
        {
            Command = managed ? "dotnet" : AssemblyPath,
            Arguments = managed ? [AssemblyPath, .. StdioArguments] : StdioArguments,
            WorkingDirectory = Path.GetDirectoryName(AssemblyPath)
        };
    }

    public bool Installed => File.Exists(AssemblyPath);
    public McpServerSettings Settings => new(Id, Name, "Stdio", true, "Ask", null, null, [], null, [], false);
}

public static class McpComponents
{
    public static readonly McpComponent Assist = new(new Guid("b8ddfe31-f0a6-4509-8ed1-326c93ce2303"),
        "AI.Assist (C# / .NET)", "assist", "AI.Assist.Cli.dll",
        ["code-map", "code-impact", "code-diagnose", "code-change"]);

    public static IReadOnlyList<McpComponent> All { get; } = [Assist];

    public static McpComponent? Find(Guid id) => All.FirstOrDefault(component => component.Id == id);

    public static bool IsHostProvided(Guid id) =>
        id == DefaultMcpServer.Id || id == AppMcpServer.Id || Find(id) != null;

    public static IEnumerable<McpServerSettings> InstalledServers =>
        new[] { DefaultMcpServer.Settings, AppMcpServer.Settings }
            .Concat(All.Where(component => component.Installed).Select(component => component.Settings));

    // Preserve the original wire names and history of tools moved out of Default tools.
    public static Guid Owner(Guid id, string name) =>
        id == DefaultMcpServer.Id && AssistToolInfo.Catalog.ContainsKey(name) ? Assist.Id : id;
}
