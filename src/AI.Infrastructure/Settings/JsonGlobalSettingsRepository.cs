namespace AI.Infrastructure.Settings;

using AI.Application.Settings;
using AI.FileSystem;
using AI.Contracts.Settings;
using Storage;
using System.Text.Json;

public sealed class JsonGlobalSettingsRepository(IFileSystem fileSystem, IGlobalSettingsPaths paths, IMcpComponentCatalog components) : IGlobalSettingsRepository, IDisposable
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly AsyncGate _writes = new();
    public void Dispose() => _writes.Dispose();

    public async Task<GlobalSettings> LoadAsync(CancellationToken cancellationToken)
    {
        var json = await fileSystem.ReadTextAsync(paths.SettingsPath, cancellationToken);
        var settings = json is null ? new GlobalSettings([], [], []) :
            JsonSerializer.Deserialize<GlobalSettings>(json, Options) ?? throw new JsonException("Settings are empty.");
        settings = MigrateLegacyCSharpServer(settings with { ToolPolicies = settings.ToolPolicies ?? [] });
        // The Host's own servers are always present in the settings the rest of the application
        // reads, whether or not the stored document has caught up with them yet.
        var servers = settings.McpServers;
        if (servers.All(server => server.Id != DefaultMcpServer.Id)) servers = [DefaultMcpServer.Settings, .. servers];
        if (servers.All(server => server.Id != AppMcpServer.Id)) servers = [.. servers, AppMcpServer.Settings];
        var original = servers.Single(server => server.Id == DefaultMcpServer.Id);
        var active = servers.Where(server => McpComponents.Find(server.Id) is null).ToList();
        var installed = await components.GetAsync(cancellationToken);
        foreach (var package in installed.Values)
        {
            var component = package.Registration;
            var saved = servers.SingleOrDefault(server => server.Id == component.Id);
            var source = saved ?? (component == McpComponents.Assist ? original : component.Settings);
            active.Add(component.Settings with
            {
                ComponentIcon = package.Manifest?.Icon, ComponentVersion = package.Manifest?.Version,
                Enabled = source.Enabled, Policy = source.Policy, ProjectOnly = source.ProjectOnly
            });
        }

        return settings with
        {
            McpServers = active,
            ToolPolicies = settings.ToolPolicies.Where(policy =>
                McpComponents.Find(McpComponents.Owner(policy.ServerId, policy.Name)) is not { } owner || installed.ContainsKey(owner.Id))
                .Select(policy => policy with
            {
                ServerId = McpComponents.Owner(policy.ServerId, policy.Name)
            }).ToArray()
        };
    }

    /// <summary>
    /// Drops the retired C# scripting server's entry and moves its <c>cs_run</c> policies to the
    /// built-in server, denying the tool there when the old server was switched off or denied.
    /// </summary>
    private static GlobalSettings MigrateLegacyCSharpServer(GlobalSettings settings)
    {
        var legacy = settings.McpServers.SingleOrDefault(server => server.Id == LegacyCSharpMcpServer.Id);
        if (legacy is null && settings.ToolPolicies.All(policy => policy.ServerId != LegacyCSharpMcpServer.Id))
            return settings;

        var denied = legacy is { Enabled: false } or { Policy: "Deny" };
        return settings with
        {
            McpServers = settings.McpServers.Where(server => server.Id != LegacyCSharpMcpServer.Id).ToArray(),
            ToolPolicies = LegacyCSharpToolMigration.Migrate(settings.ToolPolicies, denied,
                policy => (policy.ServerId, policy.Name, policy.SchemaHash),
                (policy, deny) => policy with { ServerId = DefaultMcpServer.Id, Decision = deny ? "Deny" : policy.Decision },
                schemaHash => new McpToolPolicySettings(DefaultMcpServer.Id, LegacyCSharpMcpServer.ScriptToolName, schemaHash,
                    "Deny", McpToolPolicySettings.DefaultMaxCallsPerRun, McpToolPolicySettings.DefaultTimeoutSeconds))
        };
    }

    public async Task SaveAsync(GlobalSettings settings, CancellationToken cancellationToken)
    {
        using var lease = await _writes.EnterAsync(cancellationToken);
        await WriteAsync(settings, cancellationToken);
    }

    public async Task<GlobalSettings> UpdateAsync(
        Func<GlobalSettings, CancellationToken, Task<GlobalSettings>> update,
        CancellationToken cancellationToken)
    {
        using var lease = await _writes.EnterAsync(cancellationToken);
        var settings = await update(await LoadAsync(cancellationToken), cancellationToken);
        await WriteAsync(settings, cancellationToken);
        return settings;
    }

    private async Task WriteAsync(GlobalSettings settings, CancellationToken cancellationToken)
    {
        // A minimal installation must not erase a disabled component or its rules on the next save.
        var installed = await components.GetAsync(cancellationToken);
        var missing = McpComponents.All.Where(component => !installed.ContainsKey(component.Id)).Select(component => component.Id).ToHashSet();
        if (missing.Count > 0 && await fileSystem.ReadTextAsync(paths.SettingsPath, cancellationToken) is { } json
            && JsonSerializer.Deserialize<GlobalSettings>(json, Options) is { } previous)
        {
            settings = settings with
            {
                McpServers = [.. settings.McpServers.Where(s => !missing.Contains(s.Id)),
                    .. previous.McpServers.Where(s => missing.Contains(s.Id))],
                ToolPolicies = [.. settings.ToolPolicies.Where(p => !missing.Contains(p.ServerId)),
                    .. (previous.ToolPolicies ?? []).Where(p => missing.Contains(McpComponents.Owner(p.ServerId, p.Name)))
                        .Select(p => p with { ServerId = McpComponents.Owner(p.ServerId, p.Name) })]
            };
        }
        await fileSystem.WriteTextAsync(paths.SettingsPath + ".tmp", JsonSerializer.Serialize(settings, Options), cancellationToken);
        await fileSystem.MoveAsync(paths.SettingsPath + ".tmp", paths.SettingsPath, true, cancellationToken);
    }
}
