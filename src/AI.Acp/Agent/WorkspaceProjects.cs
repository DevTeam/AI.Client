namespace AI.Acp.Agent;

using AI.Contracts.Projects;
using Host;

public sealed class WorkspaceProjects : IWorkspaceProjects
{
    // What the Web app's "Read/write" grant mode allows.
    private static readonly string[] ReadWriteTools = ["read", "write", "edit", "delete"];

    public async Task<Guid> FindOrCreateAsync(IHostApi api, string workingDirectory, CancellationToken cancellationToken)
    {
        var root = Normalize(workingDirectory);
        Guid? matchingProject = null;
        foreach (var summary in await api.ListProjectsAsync(cancellationToken))
        {
            var project = await api.GetProjectAsync(summary.Id, cancellationToken);
            if (project.IdeWorkspaceRoot is { } workspace && SamePath(workspace, root)) return project.Id;
            if (project.DirectoryGrants.Any(grant => SamePath(grant.CanonicalRoot, root))) matchingProject ??= project.Id;
        }
        if (matchingProject is { } match) return match;

        var name = Path.GetFileName(root) is { Length: > 0 } leaf ? leaf : root;
        var created = await api.CreateProjectAsync(
            new CreateProjectRequest(name, $"Opened over ACP for {root}."), cancellationToken);
        await api.UpdateSecurityAsync(created.Id, new UpdateProjectSecurityRequest(
            created.Revision,
            [.. created.DirectoryGrants, new DirectoryGrantSettings(Guid.CreateVersion7(), name, root, true, ReadWriteTools)],
            created.McpServers,
            created.ToolPolicies), cancellationToken);
        return created.Id;
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    // The Host canonicalizes grants, which on Windows may change the case of a path; a directory
    // there is the same whatever the case.
    private static bool SamePath(string grantRoot, string root) =>
        string.Equals(Normalize(grantRoot), root,
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
