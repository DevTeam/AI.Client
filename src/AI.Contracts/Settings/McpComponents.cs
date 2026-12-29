namespace AI.Contracts.Settings;

using Tools;
using Skills;
using System.Text.Json;

public sealed record McpComponentServer(string Transport, string EntryPoint, string[] Arguments);
public sealed record McpComponentManifest(int SchemaVersion, Guid Id, string Name, string Version,
    string Icon, McpComponentServer Server, string[] Skills);

/// <summary>Only components registered by the host may run with host privileges.</summary>
public sealed record McpComponent(Guid Id, string Name, string Folder, string EntryPoint,
    IReadOnlyList<string>? StdioArguments = null)
{
    public McpComponentManifest? Manifest { get; private init; }
    public IReadOnlyList<string> Skills => Manifest?.Skills ?? [];
    public string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "mcp", "components", Folder);

    // The manifest can describe a registered component, never select an executable or grant access.
    public McpComponent WithManifest()
    {
        if (OperatingSystem.IsBrowser() || !Installed) return this;
        var path = Path.Combine(DirectoryPath, "component.json");
        try
        {
            if (!File.Exists(path) || File.GetAttributes(DirectoryPath).HasFlag(FileAttributes.ReparsePoint)
                || new FileInfo(path) is { Length: > 65536 } ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return this;
            var manifest = JsonSerializer.Deserialize<McpComponentManifest>(File.ReadAllText(path), JsonSerializerOptions.Web);
            if (manifest is not { SchemaVersion: 1, Server.Transport: "stdio", Skills.Length: <= 128 }
                || manifest.Id != Id || manifest.Name != Name || manifest.Server.EntryPoint != EntryPoint
                || manifest.Server.Arguments == null || !manifest.Server.Arguments.SequenceEqual(StdioArguments ?? ["mcp"])
                || string.IsNullOrWhiteSpace(manifest.Version) || string.IsNullOrEmpty(manifest.Icon)
                || !SkillIcons.IsPath(manifest.Icon)
                || manifest.Skills.Any(id => string.IsNullOrEmpty(id) || !SkillNames.IsSlug(id))
                || manifest.Skills.Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.Skills.Length)
                return this;
            if (EntryPoint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                && System.Diagnostics.FileVersionInfo.GetVersionInfo(AssemblyPath).ProductVersion?.Split('+')[0]
                    != manifest.Version.Split('+')[0]) return this;
            return this with { Manifest = manifest };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return this;
        }
    }

    public string AssemblyPath => Path.Combine(DirectoryPath, EntryPoint);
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
    public static readonly McpComponent Assist = new McpComponent(new Guid("b8ddfe31-f0a6-4509-8ed1-326c93ce2303"),
        "AI.Assist (C# / .NET)", "assist", "AI.Assist.Cli.dll").WithManifest();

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
