namespace AI.Infrastructure.Settings;

using AI.Application.Settings;
using AI.Application.Skills;
using AI.Contracts.Settings;
using AI.Contracts.Skills;
using AI.FileSystem;
using Microsoft.Extensions.Logging;
using System.Text.Json;

/// <summary>Read the trusted installation once per host. Cancelling a request only cancels its own wait.</summary>
public sealed class McpComponentCatalog(IFileSystem files, IPath paths, IMcpComponentManifestReader reader,
    IMcpComponentValidator validator, IComponentSkillCatalog skills, ILogger<McpComponentCatalog> logger) : IMcpComponentCatalog
{
    private readonly Lock _gate = new();
    private Task<IReadOnlyDictionary<Guid, InstalledMcpComponent>>? _snapshot;
    private readonly Action<ILogger, string, Exception?> _skip = LoggerMessage.Define<string>(
        LogLevel.Warning, new EventId(1302, "ComponentSkipped"), "Cannot load MCP component {Name}");

    public Task<IReadOnlyDictionary<Guid, InstalledMcpComponent>> GetAsync(CancellationToken token)
    {
        lock (_gate) return (_snapshot ??= LoadAsync()).WaitAsync(token);
    }

    private async Task<IReadOnlyDictionary<Guid, InstalledMcpComponent>> LoadAsync()
    {
        var result = new Dictionary<Guid, InstalledMcpComponent>();
        var root = paths.Combine(paths.Combine(AppContext.BaseDirectory, "mcp"), "components");
        foreach (var registration in McpComponents.All)
        {
            var directory = paths.Combine(root, registration.Folder);
            var executable = paths.Combine(directory, registration.EntryPoint);
            try
            {
                if (!await files.FileExistsAsync(executable, CancellationToken.None)) continue;
                foreach (var part in new[] { root, directory, executable })
                    if ((await files.GetAttributesAsync(part, CancellationToken.None)).HasFlag(FileAttributes.ReparsePoint))
                        throw new InvalidDataException("Component links are not supported.");
                var manifest = await reader.ReadAsync(registration, directory, CancellationToken.None);
                var playbooks = manifest == null ? [] : await skills.ReadAsync(manifest, directory, CancellationToken.None);
                result.Add(registration.Id, new(registration, executable, manifest, playbooks, validator.Launch(registration, executable)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                or InvalidDataException or ArgumentException or FormatException or InvalidOperationException)
            {
                _skip(logger, registration.Name, error);
            }
        }
        return result;
    }
}

public sealed class McpComponentValidator(IPath paths) : IMcpComponentValidator
{
    public bool Matches(McpComponent registration, McpComponentManifest manifest) =>
        manifest is { SchemaVersion: 1, Server.Transport: "stdio", Server.Arguments: not null, Skills.Length: <= 128 }
        && manifest.Id == registration.Id && manifest.Name == registration.Name
        && manifest.Server.EntryPoint == registration.EntryPoint
        && manifest.Server.Arguments.SequenceEqual(registration.StdioArguments ?? ["mcp"])
        && !string.IsNullOrWhiteSpace(manifest.Version) && !string.IsNullOrEmpty(manifest.Icon)
        && SkillIcons.IsPath(manifest.Icon)
        && manifest.Skills.All(id => !string.IsNullOrEmpty(id) && SkillNames.IsSlug(id))
        && manifest.Skills.Distinct(StringComparer.OrdinalIgnoreCase).Count() == manifest.Skills.Length;

    public McpServerSettings? Launch(McpComponent registration, string executable)
    {
        if (registration.StdioArguments is not { } arguments) return null;
        var managed = executable.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        return registration.Settings with
        {
            Command = managed ? "dotnet" : executable,
            Arguments = managed ? [executable, .. arguments] : arguments,
            WorkingDirectory = paths.GetDirectoryName(executable)
        };
    }
}

public sealed class McpComponentManifestReader(IFileSystem files, IPath paths,
    IMcpComponentValidator validator) : IMcpComponentManifestReader
{
    public async Task<McpComponentManifest?> ReadAsync(McpComponent component, string directory, CancellationToken token)
    {
        var path = paths.Combine(directory, "component.json");
        if (!await files.FileExistsAsync(path, token)) return null;
        var text = await ReadDocumentAsync(path, token);
        var manifest = JsonSerializer.Deserialize<McpComponentManifest>(text, JsonSerializerOptions.Web);
        if (manifest == null || !validator.Matches(component, manifest))
            throw new InvalidDataException("Invalid component manifest.");
        var bundle = paths.Combine(directory, "manifest.json");
        if (await files.FileExistsAsync(bundle, token))
        {
            var data = JsonElement.Parse(await ReadDocumentAsync(bundle, token, AI.Bundles.McpBundleReader.ManifestLimit));
            if (!data.TryGetProperty("manifest_version", out var format) || format.GetString() is not ("0.3" or "0.4")
                || !data.TryGetProperty("version", out var version) || version.GetString() != manifest.Version
                || !data.TryGetProperty("server", out var server) || !server.TryGetProperty("entry_point", out var entry)
                || entry.GetString() != component.EntryPoint)
                throw new InvalidDataException("The MCPB and component manifests disagree.");
        }
        if (component.EntryPoint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            var name = paths.GetFileNameWithoutExtension(component.EntryPoint);
            var deps = paths.Combine(directory, name + ".deps.json");
            if (await files.FileExistsAsync(deps, token))
            {
                var data = JsonElement.Parse(await ReadDocumentAsync(deps, token, 4_000_000));
                if (!data.TryGetProperty("libraries", out var libraries) ||
                    !libraries.TryGetProperty(name + "/" + manifest.Version.Split('+')[0], out _))
                    throw new InvalidDataException("The installed server version differs from the manifest.");
            }
        }
        return manifest;
    }

    private async Task<string> ReadDocumentAsync(string path, CancellationToken token, int limit = 65536)
    {
        var entry = await files.GetEntryAsync(path, token);
        if (entry == null || entry.IsDirectory || entry.Length > limit || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Invalid component document.");
        return await files.ReadTextAsync(path, token) ?? throw new FileNotFoundException(path);
    }
}

public sealed class ComponentSkillCatalog(IFileSystem files, IPath paths) : IComponentSkillCatalog
{
    public async Task<IReadOnlyList<SkillDefinition>> ReadAsync(McpComponentManifest manifest, string directory, CancellationToken token)
    {
        var result = new List<SkillDefinition>();
        var root = paths.Combine(directory, "skills");
        foreach (var id in manifest.Skills)
        {
            var folder = paths.Combine(root, id);
            var path = paths.Combine(folder, "SKILL.md");
            foreach (var part in new[] { root, folder, path })
            {
                var entry = await files.GetEntryAsync(part, token);
                if (entry == null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.Length > 1_000_000)
                    throw new InvalidDataException("Invalid component skill path.");
            }
            var content = await files.ReadTextAsync(path, token) ?? throw new FileNotFoundException(path);
            var skill = SkillMarkdown.Parse(content, "Built-in");
            if (skill.Id != id || skill.Kind != SkillKinds.Playbook) throw new InvalidDataException("Invalid component playbook.");
            result.Add(skill with { ComponentId = manifest.Id });
        }
        return result;
    }
}
