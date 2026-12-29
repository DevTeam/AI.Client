namespace AI.Contracts.Settings;

using Tools;
public sealed record McpComponentServer(string Transport, string EntryPoint, string[] Arguments);
public sealed record McpComponentManifest(int SchemaVersion, Guid Id, string Name, string Version,
    string Icon, McpComponentServer Server, string[] Skills);

/// <summary>Only components registered by the host may run with host privileges.</summary>
public sealed record McpComponent(Guid Id, string Name, string Folder, string EntryPoint,
    IReadOnlyList<string>? StdioArguments = null)
{
    public McpServerSettings Settings => new(Id, Name, "Stdio", true, "Ask", null, null, [], null, [], false);
}

public static class McpComponents
{
    public static readonly McpComponent Assist = new McpComponent(new Guid("b8ddfe31-f0a6-4509-8ed1-326c93ce2303"),
        "AI.Assist (C# / .NET)", "assist", "AI.Assist.Cli.dll");

    public static IReadOnlyList<McpComponent> All { get; } = [Assist, .. PackagedServers.Items];

    public static McpComponent? Find(Guid id) => All.FirstOrDefault(component => component.Id == id);

    public static bool IsHostProvided(Guid id) =>
        id == DefaultMcpServer.Id || id == AppMcpServer.Id || Find(id) != null;

    // Preserve the original wire names and history of tools moved out of Default tools.
    public static Guid Owner(Guid id, string name) =>
        id == DefaultMcpServer.Id && AssistToolInfo.Catalog.ContainsKey(name) ? Assist.Id : id;
}
