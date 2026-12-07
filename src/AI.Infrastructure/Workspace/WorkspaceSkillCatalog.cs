namespace AI.Infrastructure.Workspace;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AI.Application.Instructions;
using AI.Application.Projects;
using AI.Application.Skills;
using AI.Contracts.Skills;
using AI.FileSystem;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

public sealed class WorkspaceSkillCatalog(IProjectService projects, IProjectInstructionsRepository settings,
    IFileSystem files, IPath paths) : IWorkspaceSkillCatalog
{
    private static readonly string[] Locations = [".agents", ".claude", ".github"];
    private static readonly FileEnumerationOptions Enumeration = new(SkipInaccessible: true,
        AttributesToSkip: FileAttributes.System, SkipReparsePoints: true);
    private static readonly JsonElement Parameters = JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new { arguments = new { type = "string" } },
        additionalProperties = false
    });
    private const int MaxBrowsedDirectories = 4096;

    public Task<WorkspaceSkills> DiscoverAsync(Guid projectId, CancellationToken cancellationToken,
        IReadOnlyList<string>? targetPaths = null) => DiscoverAsync(projectId, targetPaths, null, cancellationToken);

    public async Task<SkillDefinition?> FindAsync(Guid projectId, string id, CancellationToken cancellationToken)
    {
        var separator = id.LastIndexOf(':');
        if (separator <= 0) return null;
        var matches = await DiscoverAsync(projectId, [], id[..separator], cancellationToken);
        return matches.Skills.FirstOrDefault(skill => skill.Id == id || skill.InvocationId == id);
    }

    private async Task<WorkspaceSkills> DiscoverAsync(Guid projectId, IReadOnlyList<string>? targetPaths,
        string? qualifiedScope, CancellationToken cancellationToken)
    {
        var project = await projects.GetAsync(projectId, cancellationToken);
        if (project is null || !(await settings.GetAsync(projectId, cancellationToken)).IncludeWorkspaceSkills)
            return new([], []);
        var comparer = paths.IsCaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var roots = project.DirectoryGrants.Where(grant => grant.Recursive)
            .Select(grant => Path.TrimEndingDirectorySeparator(grant.CanonicalRoot)).Distinct(comparer)
            .OrderByDescending(root => comparer.Equals(root, project.IdeWorkspaceRoot))
            .ThenBy(root => root, comparer).ToArray();
        var found = new List<SkillDefinition>();
        var diagnostics = new List<WorkspaceSkillDiagnostic>();
        var seen = new HashSet<string>(comparer);
        foreach (var root in roots)
        {
            var primary = comparer.Equals(root, roots[0]);
            var rootPrefix = $"@root-{RootKey(root)}/";
            var pending = new Queue<string>();
            if (qualifiedScope is not null)
            {
                var isRootQualified = qualifiedScope.StartsWith("@root-", StringComparison.Ordinal);
                if (isRootQualified ? !qualifiedScope.StartsWith(rootPrefix, StringComparison.Ordinal) : !primary)
                    continue;
                var relative = isRootQualified ? qualifiedScope[rootPrefix.Length..] : qualifiedScope;
                if (relative == "@root") pending.Enqueue(root);
                else
                {
                    string target;
                    try { target = Path.GetFullPath(Uri.UnescapeDataString(relative), root); }
                    catch (ArgumentException) { continue; }
                    if (IsBelow(root, target)) pending.Enqueue(target);
                }
            }
            else pending.Enqueue(root);
            if (qualifiedScope is null && targetPaths is not null)
            {
                foreach (var path in targetPaths)
                {
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    string target;
                    try { target = Path.GetFullPath(path, root); }
                    catch (ArgumentException) { continue; }
                    for (string? directory = target; directory is not null && IsBelow(root, directory);
                         directory = Path.GetDirectoryName(directory))
                        pending.Enqueue(directory);
                }
            }
            while (pending.TryDequeue(out var directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (roots.Any(other => !comparer.Equals(root, other) && IsBelow(root, other)
                    && (comparer.Equals(other, directory) || IsBelow(other, directory)))) continue;
                if (!seen.Add(directory)) continue;
                if (targetPaths is null && seen.Count > MaxBrowsedDirectories)
                {
                    diagnostics.Add(new(root, "Workspace browsing reached its directory limit. Search with a target path for deeper skills."));
                    break;
                }
                try
                {
                    if (!comparer.Equals(directory, await files.ResolveLinkTargetAsync(directory, cancellationToken)))
                        continue;
                    var relative = Path.GetRelativePath(root, directory).Replace('\\', '/');
                    var atRoot = relative == ".";
                    var prefix = atRoot ? "@root" : string.Join('/', relative.Split('/').Select(Uri.EscapeDataString));
                    if (!atRoot && !prefix.Contains('/')) prefix = "./" + prefix;
                    var stablePrefix = rootPrefix + prefix;
                    if (!primary) prefix = stablePrefix;
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var location in Locations)
                    {
                        var skillRoot = Path.Combine(directory, location, "skills");
                        if (!comparer.Equals(skillRoot, await files.ResolveLinkTargetAsync(skillRoot, cancellationToken)))
                            continue;
                        foreach (var entry in await files.ListEntriesAsync(skillRoot, Enumeration, cancellationToken))
                        {
                            if (!entry.IsDirectory) continue;
                            var file = Path.Combine(entry.Path, "SKILL.md");
                            try
                            {
                                var skill = await ReadAsync(projectId, entry.Name, file, directory, root, atRoot, primary, prefix,
                                    stablePrefix,
                                    comparer, cancellationToken);
                                if (skill is null) continue;
                                if (names.Add(entry.Name)) found.Add(skill);
                                else diagnostics.Add(new(file, "A skill with this name was already loaded in this directory."));
                            }
                            catch (Exception error) when (error is ArgumentException or FormatException or YamlException
                                or IOException or UnauthorizedAccessException)
                            {
                                diagnostics.Add(new(file, error.Message));
                            }
                        }
                    }
                    if (targetPaths is not null) continue;
                    foreach (var entry in (await files.ListEntriesAsync(directory, Enumeration, cancellationToken))
                                 .OrderBy(entry => entry.Name, comparer))
                    {
                        if (entry.IsDirectory && !Locations.Contains(entry.Name, comparer)
                            && (comparer.Equals(entry.Name, "packages")
                                || !WorkspaceInstructionFileReader.SkippedDirectories.Contains(entry.Name)))
                            pending.Enqueue(entry.Path);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    diagnostics.Add(new(directory, error.Message));
                }
            }
        }
        return new(found, diagnostics);
    }

    private async Task<SkillDefinition?> ReadAsync(Guid projectId, string name, string path, string scope, string root,
        bool atRoot, bool primary, string prefix, string stablePrefix, StringComparer comparer, CancellationToken token)
    {
        if (!comparer.Equals(path, await files.ResolveLinkTargetAsync(path, token)))
            throw new ArgumentException("Linked skill files are outside workspace skill discovery.");
        var entry = await files.GetEntryAsync(path, token);
        if (entry is null || entry.IsDirectory) return null;
        if (entry.Length > SkillMarkdown.MaxLength * 4L)
            throw new ArgumentException("SKILL.md exceeds the file size limit.");
        var content = await files.ReadTextAsync(path, token);
        if (content is null) return null;
        if (content.Length > SkillMarkdown.MaxLength)
            throw new ArgumentException("SKILL.md exceeds the character limit.");
        content = content.TrimStart('\uFEFF');
        var lines = content.ReplaceLineEndings("\n").Split('\n');
        var end = Array.IndexOf(lines, "---", 1);
        if (lines[0] != "---" || end < 2)
            throw new ArgumentException("SKILL.md needs YAML frontmatter.");
        var yaml = new YamlStream();
        using var reader = new StringReader(string.Join('\n', lines[1..end]));
        yaml.Load(reader);
        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode header)
            throw new ArgumentException("SKILL.md needs a YAML mapping.");
        string? Field(string key) => header.Children.TryGetValue(new YamlScalarNode(key), out var value)
            ? value is YamlScalarNode scalar ? scalar.Value : throw new ArgumentException($"'{key}' must be a scalar.")
            : null;
        if (Field("name") != name || name.Length is < 1 or > 64 || name[0] == '-' || name[^1] == '-'
            || name.Contains("--", StringComparison.Ordinal)
            || name.Any(character => character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')))
            throw new ArgumentException("Skill name must match its directory and follow the Agent Skills naming rules.");
        var description = Field("description")?.ReplaceLineEndings(" ").Trim();
        if (string.IsNullOrEmpty(description) || description.Length > 1024)
            throw new ArgumentException("Skill description must contain 1 to 1024 characters.");
        var context = Field("context");
        if (context is not (null or "inline" or "fork"))
            throw new ArgumentException("Skill context must be inline or fork.");
        return new SkillDefinition($"{prefix}:{name}", name, description, "Workspace", content, true, Parameters,
            ProjectId: projectId, Kind: SkillKinds.Playbook, Aliases: atRoot && primary ? [name] : null,
            UserInvocable: Field("user-invocable") is not { } user || bool.Parse(user),
            DisableModelInvocation: Field("disable-model-invocation") is { } model && bool.Parse(model),
            ArgumentHint: Field("argument-hint"), Fork: context == "fork",
            Workspace: new(name, path, scope, atRoot, Field("allowed-tools"), root, $"{stablePrefix}:{name}"));
    }

    private static bool IsBelow(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative is not ("." or "..") && !Path.IsPathRooted(relative)
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string RootKey(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..12];
}
