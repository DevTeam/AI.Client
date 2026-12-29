namespace AI.Infrastructure.Storage;

using AI.Application.Projects;
using AI.Application.Skills;
using AI.FileSystem;
using AI.Contracts.Skills;
using Microsoft.Extensions.Logging;
using Pure.DI;

/// <summary>Built-in, user and project SKILL.md files. Writes replace one file atomically.</summary>
public sealed class SkillCatalog([Tag("built-in")] ISkillCatalog builtIns, IUserStorageLocation location,
    IFileSystem files, IProjectService projects, ILogger<SkillCatalog> logger, IWorkspaceSkillCatalog? workspace = null,
    AI.Application.Settings.IGlobalSettingsRepository? settings = null,
    AI.Application.Settings.IMcpComponentCatalog? components = null)
    : ISkillCatalog, IDisposable
{
    private static readonly Action<ILogger, string, string, Exception?> Skipped =
        LoggerMessage.Define<string, string>(LogLevel.Warning, new EventId(1301, "SkillFileSkipped"),
            "SkillFileSkipped Path={Path} Reason={Reason}");

    private readonly AsyncGate _gate = new();

    /// <summary>
    /// Parsed skills by path, kept until the file that produced one changes. The catalog is listed
    /// on every run and every guide is read through it, so re-reading and re-validating the same
    /// SKILL.md — a dozen JSON schemas each time — was paid for on every turn.
    /// </summary>
    private readonly Dictionary<string, ParsedSkill> _parsed = new(StringComparer.Ordinal);

    /// <summary>One version of a file and what it parsed to; <c>Skill</c> is null when it was rejected.</summary>
    private sealed record ParsedSkill(DateTimeOffset LastWriteTime, long Length, SkillDefinition? Skill);

    public void Dispose() => _gate.Dispose();
    public IReadOnlyList<SkillDefinition> List() => builtIns.List();
    public SkillDefinition? GetById(string id) => builtIns.GetById(id);

    public Task<IReadOnlyList<SkillDefinition>> ListAsync(Guid? projectId, CancellationToken cancellationToken) =>
        ListAsync(projectId, null, cancellationToken);

    public Task<IReadOnlyList<SkillDefinition>> ListForPathsAsync(Guid? projectId, IReadOnlyList<string> paths,
        CancellationToken cancellationToken) => ListAsync(projectId, paths, cancellationToken);

    private async Task<IReadOnlyList<SkillDefinition>> ListAsync(Guid? projectId, IReadOnlyList<string>? targetPaths,
        CancellationToken cancellationToken)
    {
        var stored = await ListStoredAsync(projectId, cancellationToken);
        if (projectId is not { } current || workspace is null) return stored;
        var found = await workspace.DiscoverAsync(current, cancellationToken, targetPaths);
        return [.. stored, .. found.Skills];
    }

    public async Task<IReadOnlyList<SkillDefinition>> ListStoredAsync(Guid? projectId, CancellationToken cancellationToken)
    {
        var available = builtIns.List();
        if (components != null)
        {
            var installed = await components.GetAsync(cancellationToken);
            available = available.Concat(installed.Values.SelectMany(package => package.Skills))
                .DistinctBy(skill => skill.Id).OrderBy(skill => skill.Name, StringComparer.Ordinal).ToArray();
        }
        if (settings != null && available.Any(skill => skill.ComponentId.HasValue))
        {
            var global = await settings.LoadAsync(cancellationToken);
            var details = projectId is { } current ? await projects.GetAsync(current, cancellationToken) : null;
            var enabled = global.McpServers.Where(server => server.Enabled && server.Policy != "Deny"
                && server.OfferedWith(details?.McpServers.SingleOrDefault(item => item.Id == server.Id)))
                .Select(server => server.Id).ToHashSet();
            available = available.Where(skill => skill.ComponentId is not { } owner || enabled.Contains(owner)).ToArray();
        }
        using (await _gate.EnterAsync(cancellationToken))
        {
            var user = await LoadScopeAsync("User", null, cancellationToken);
            var project = projectId is { } id
                ? await LoadScopeAsync("Project", id, cancellationToken) : [];
            return [.. available, .. user, .. project];
        }
    }

    public async Task<SkillDefinition?> GetByIdAsync(string id, Guid? projectId, CancellationToken cancellationToken)
    {
        if (id.Contains(':') && projectId is { } current && workspace is not null)
            return await workspace.FindAsync(current, id, cancellationToken);
        return Resolve(id, await ListAsync(projectId, [], cancellationToken));
    }

    public async Task<SkillDefinition?> GetForPathsAsync(string id, Guid projectId, IReadOnlyList<string> paths,
        CancellationToken cancellationToken) => Resolve(id, await ListForPathsAsync(projectId, paths, cancellationToken));

    private static SkillDefinition? Resolve(string id, IReadOnlyList<SkillDefinition> skills) =>
        skills.Where(skill => skill.Id == id || skill.InvocationId == id)
            .MaxBy(skill => skill.ScopePriority())
        ?? skills.GroupBy(skill => skill.Id, StringComparer.Ordinal)
            .Select(group => group.MaxBy(skill => skill.ScopePriority())!)
            .Where(skill => skill.Aliases?.Contains(id, StringComparer.OrdinalIgnoreCase) == true)
            .MaxBy(skill => skill.Workspace is null ? skill.ScopePriority() + 1 : 0);

    public async Task<SkillWriteResult> SaveAsync(SkillWriteRequest request, CancellationToken cancellationToken)
    {
        if (request.Scope is not ("User" or "Project"))
            return new("Rejected", Error: "Choose User or Project scope.");
        if (request.Scope == "Project" && (request.ProjectId is null
            || await projects.GetAsync(request.ProjectId.Value, cancellationToken) is null))
            return new("Rejected", Error: "Project not found.");
        if (request.Scope == "User" && request.ProjectId is not null)
            return new("Rejected", Error: "A user skill cannot name a project.");
        SkillDefinition parsed;
        try { parsed = ParseEditable(request.Content, request.Scope, request.ProjectId); }
        catch (Exception error) when (error is ArgumentException or FormatException or System.Text.Json.JsonException)
        { return new("Rejected", Error: error.Message); }

        using var lease = await _gate.EnterAsync(cancellationToken);
        var own = await LoadScopeAsync(request.Scope, request.ProjectId, cancellationToken);
        var existing = own.SingleOrDefault(skill => skill.Id == parsed.Id);
        if ((existing?.Revision ?? 0) != request.Revision)
            return new("Conflict", existing, "The skill revision changed. Reload it before saving.");
        var revision = checked(request.Revision + 1);
        var savedContent = SkillMarkdown.WithMetadata(request.Content, revision, request.Enabled);
        var saved = SkillMarkdown.Parse(savedContent, request.Scope, request.ProjectId);
        var path = PathFor(request.Scope, request.ProjectId, saved.Id);
        await files.WriteTextAsync(path + ".tmp", savedContent, cancellationToken);
        await files.MoveAsync(path + ".tmp", path, true, cancellationToken);
        _parsed.Remove(path);
        return new("Saved", saved);
    }

    public async Task<SkillWriteResult> DeleteAsync(string id, string scope, Guid? projectId, long revision,
        CancellationToken cancellationToken)
    {
        if (scope is not ("User" or "Project") || scope == "Project" && projectId is null)
            return new("Rejected", Error: "Choose a writable skill scope.");
        using var lease = await _gate.EnterAsync(cancellationToken);
        var current = (await LoadScopeAsync(scope, projectId, cancellationToken))
            .SingleOrDefault(skill => skill.Id == id);
        if (current is null) return new("NotFound");
        if (current.Revision != revision)
            return new("Conflict", current, "The skill revision changed. Reload it before deleting.");
        await files.DeleteFileAsync(PathFor(scope, projectId, id), cancellationToken);
        _parsed.Remove(PathFor(scope, projectId, id));
        return new("Deleted", current);
    }

    public async Task DeleteProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        using var lease = await _gate.EnterAsync(cancellationToken);
        var root = DirectoryFor("Project", projectId);
        foreach (var file in await files.ListFilesRecursivelyAsync(root, "SKILL.md", cancellationToken))
            await files.DeleteFileAsync(file, cancellationToken);
        foreach (var path in _parsed.Keys.Where(path => path.StartsWith(root, StringComparison.OrdinalIgnoreCase)).ToArray())
            _parsed.Remove(path);
    }

    private async Task<IReadOnlyList<SkillDefinition>> LoadScopeAsync(string scope, Guid? projectId,
        CancellationToken cancellationToken)
    {
        if (scope == "Project" && projectId is null) return [];
        var root = DirectoryFor(scope, projectId);
        var paths = await files.ListFilesRecursivelyAsync(root, "SKILL.md", cancellationToken);
        var skills = new List<SkillDefinition>();
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var id = Path.GetFileName(Path.GetDirectoryName(path));
            if (string.IsNullOrEmpty(id)) continue;
            if (path != PathFor(scope, projectId, id)) continue;
            present.Add(path);
            if (await ParseAsync(path, id, scope, projectId, cancellationToken) is { } skill) skills.Add(skill);
        }
        foreach (var path in _parsed.Keys.Where(path => path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                     && !present.Contains(path)).ToArray())
            _parsed.Remove(path);
        return skills.OrderBy(skill => skill.Name, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// The skill in the file, parsed once per version of it. A file edited outside the app may break
    /// the rules a save enforces; skipping it keeps every other skill, and every run that lists them,
    /// working — and the skip is remembered too, so a broken file is not re-read every turn.
    /// </summary>
    private async Task<SkillDefinition?> ParseAsync(string path, string id, string scope, Guid? projectId,
        CancellationToken cancellationToken)
    {
        var entry = await files.GetEntryAsync(path, cancellationToken);
        if (entry is null || entry.IsDirectory) return null;
        if (_parsed.TryGetValue(path, out var cached) && cached.LastWriteTime == entry.LastWriteTime && cached.Length == entry.Length)
            return cached.Skill;
        var content = await files.ReadTextAsync(path, cancellationToken);
        if (content is null) return null;
        SkillDefinition? parsed;
        try
        {
            var skill = ParseEditable(content, scope, projectId);
            if (skill.Id != id) throw new ArgumentException("The skill ID must match its directory name.");
            parsed = skill;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or System.Text.Json.JsonException)
        {
            Skipped(logger, path, error.Message, null);
            parsed = null;
        }
        _parsed[path] = new(entry.LastWriteTime, entry.Length, parsed);
        return parsed;
    }

    private SkillDefinition ParseEditable(string content, string scope, Guid? projectId)
    {
        var skill = SkillMarkdown.Parse(content, scope, projectId);
        if (builtIns.GetById(skill.Id)?.HasReservedId() == true)
            throw new ArgumentException("A built-in executor reserves this skill ID.");
        return skill;
    }

    private string DirectoryFor(string scope, Guid? projectId) => scope == "User"
        ? Path.Combine(location.RootDirectory, "skills", "user")
        : Path.Combine(location.RootDirectory, "skills", "projects", projectId!.Value.ToString());

    private string PathFor(string scope, Guid? projectId, string id) =>
        Path.Combine(DirectoryFor(scope, projectId), id, "SKILL.md");
}
