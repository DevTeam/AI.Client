// ReSharper disable UseCollectionExpression
namespace AI.Application.Projects;

using Settings;
using AI.Contracts.Projects;
using AI.Domain.Projects;
using System.Security.Cryptography;
using System.Text;

public sealed class ProjectService(
    IProjectRepository repository,
    IIdGenerator idGenerator,
    IClock clock,
    IGlobalSettingsRepository globalSettingsRepository,
    IProjectOrderRepository orderRepository,
    IProjectPinRepository pinRepository) : IProjectService
{
    private static readonly string[] WorkspaceTools = ["read", "write", "edit", "delete"];
    private static readonly StringComparer WorkspacePathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    /// <summary>
    /// The pinned projects first, in the order they were pinned, then the rest in the order the
    /// person gave them; a project the order does not name yet (a new one) follows them, by name.
    /// </summary>
    public async Task<IReadOnlyList<ProjectSummary>> ListAsync(CancellationToken cancellationToken)
    {
        var positions = (await orderRepository.LoadAsync(cancellationToken)).Distinct()
            .Select((id, index) => (id, index)).ToDictionary(item => item.id, item => item.index);
        // A pin of a deleted project is ignored rather than listed as a hole in the group.
        var pins = (await pinRepository.LoadAsync(cancellationToken)).Distinct()
            .Select((id, index) => (id, index)).ToDictionary(item => item.id, item => item.index);
        return (await repository.ListAsync(cancellationToken))
            .OrderBy(item => pins.ContainsKey(item.Project.Id.Value) ? 0 : 1)
            .ThenBy(item => pins.GetValueOrDefault(item.Project.Id.Value, int.MaxValue))
            .ThenBy(item => positions.GetValueOrDefault(item.Project.Id.Value, int.MaxValue))
            .ThenBy(item => item.Project.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => ToSummary(item.Project, item.Revision, pins.ContainsKey(item.Project.Id.Value)))
            .ToArray();
    }

    public Task ReorderAsync(ReorderProjectsRequest request, CancellationToken cancellationToken) =>
        orderRepository.SaveAsync(request.ProjectIds, cancellationToken);

    public async Task<bool> PinAsync(Guid id, PinProjectRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var projectId = new ProjectId(id);
        if (await repository.GetAsync(projectId, cancellationToken) is null) return false;

        // Whole list in, whole list out: pinning twice is the same list, and unpinning a project
        // that is not pinned leaves the others as they are.
        var pins = (await pinRepository.LoadAsync(cancellationToken)).Distinct().ToList();
        pins.Remove(id);
        // A newly pinned project goes last among the pinned ones, so the order already in force
        // does not change under the person who made it.
        if (request.IsPinned) pins.Add(id);
        await pinRepository.SaveAsync(pins, cancellationToken);
        return true;
    }

    public async Task<ProjectDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var projectId = new ProjectId(id);
        var stored = await repository.GetAsync(projectId, cancellationToken);
        return stored is not null ? ToDetails(stored.Project, stored.Revision) : null;
    }

    public async Task<ProjectDetails> CreateAsync(CreateProjectRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var project = new Project(new ProjectId(idGenerator.Create()), request.Name, request.Description, clock.UtcNow);
        // New projects start with no explicit connection so new chats fall back to the global
        // default. Pinning one here would force the user to overwrite the field the moment they
        // want to follow the global default.
        project.SetConnection(null, clock.UtcNow);
        var result = await repository.SaveAsync(project, 0, cancellationToken);
        return ToDetails(project, result.Revision);
    }

    public async Task<ProjectUpdateResult> OpenIdeWorkspaceAsync(OpenIdeWorkspaceRequest request, CancellationToken cancellationToken)
    {
        var root = request.WorkspaceRoot;
        var projectId = new ProjectId(WorkspaceId("ide-workspace", root));
        var stored = await repository.GetAsync(projectId, cancellationToken);
        if (stored is null)
        {
            // An unambiguous existing project keeps its identity and its chats.
            var candidates = (await repository.ListAsync(cancellationToken))
                .Where(item => item.Project.IdeWorkspaceRoot is { } bound
                    ? SameWorkspacePath(bound, root)
                    : item.Project.DirectoryGrants.Any(grant => SameWorkspacePath(grant.CanonicalRoot, root)))
                .ToArray();
            stored = candidates.FirstOrDefault(item => item.Project.IdeWorkspaceRoot is not null)
                ?? (candidates.Length == 1 ? candidates[0] : null);
            projectId = stored?.Project.Id ?? projectId;
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var now = clock.UtcNow;
            var project = stored?.Project ?? new Project(projectId, DirectoryName(root), null, now);
            var grants = WorkspaceGrants(projectId, project.DirectoryGrants, root);
            if (project.IdeWorkspaceRoot is { } bound && !SameWorkspacePath(bound, root))
                return ProjectUpdateResult.Conflict(stored!.Revision);
            if (project.IdeWorkspaceRoot is not null && grants.SequenceEqual(project.DirectoryGrants))
                return ProjectUpdateResult.Updated(ToDetails(project, stored!.Revision));

            project.BindIdeWorkspace(root);
            project.ReplaceSecuritySettings(grants, project.McpServers, project.ToolPolicies,
                now < project.UpdatedAt ? project.UpdatedAt : now);
            var result = await repository.SaveAsync(project, stored?.Revision ?? 0, cancellationToken);
            if (result.IsSaved) return ProjectUpdateResult.Updated(ToDetails(project, result.Revision));
            stored = await repository.GetAsync(projectId, cancellationToken);
        }

        return ProjectUpdateResult.Conflict(stored?.Revision ?? 0);
    }

    private static List<DirectoryGrant> WorkspaceGrants(ProjectId projectId,
        IReadOnlyCollection<DirectoryGrant> previous, string root)
    {
        var grants = new List<DirectoryGrant>();
        var hasRootGrant = false;
        foreach (var grant in previous)
        {
            if (SameWorkspacePath(grant.CanonicalRoot, root))
            {
                hasRootGrant = true;
                grants.Add(grant.Recursive && WorkspaceTools.All(grant.ToolNames.Contains) ? grant
                    : new DirectoryGrant(grant.Id, grant.DisplayName, grant.CanonicalRoot, true,
                        grant.ToolNames.Union(WorkspaceTools)));
            }
            else if (grant.Id != WorkspaceGrantId(projectId, grant.CanonicalRoot))
            {
                // Keep manual grants. Older IDE clients generated separate grants for other folders.
                grants.Add(grant);
            }
        }

        if (!hasRootGrant)
            grants.Add(new DirectoryGrant(WorkspaceGrantId(projectId, root), DirectoryName(root), root, true, WorkspaceTools));
        return grants;
    }

    private static DirectoryGrantId WorkspaceGrantId(ProjectId projectId, string path) =>
        new(WorkspaceId($"ide-workspace-grant:{projectId.Value:N}", path));

    private static Guid WorkspaceId(string prefix, string path)
    {
        var key = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? path.ToUpperInvariant() : path;
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{prefix}\n{key}")).AsSpan(0, 16));
    }

    private static bool SameWorkspacePath(string left, string right) =>
        WorkspacePathComparer.Equals(Path.TrimEndingDirectorySeparator(left), Path.TrimEndingDirectorySeparator(right));

    private static string DirectoryName(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    public async Task<ProjectUpdateResult> UpdateAsync(Guid id, UpdateProjectRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var projectId = new ProjectId(id);
        var stored = await repository.GetAsync(projectId, cancellationToken);
        if (stored is null)
        {
            return ProjectUpdateResult.NotFound();
        }

        var project = stored.Project;
        project.UpdateDetails(request.Name, request.Description, clock.UtcNow);
        // 'UseDefaultConnection' is the explicit way to clear an explicit choice; a null
        // 'ConnectionId' on its own would still mean "leave the stored value untouched" so
        // callers editing only the name do not accidentally flip the project onto the global
        // default.
        // The explicit type is needed: both branches can be null, so 'var' would refuse to
        // resolve the type of the conditional. The setter accepts a nullable id.
        ConnectionId? newConnection = request.UseDefaultConnection
            ? null
            : request.ConnectionId is { } connectionId ? new ConnectionId(connectionId) : null;
        project.SetConnection(newConnection, clock.UtcNow);
        var result = await repository.SaveAsync(project, request.Revision, cancellationToken);
        return result.IsSaved
            ? ProjectUpdateResult.Updated(ToDetails(project, result.Revision))
            : ProjectUpdateResult.Conflict(result.Revision);
    }

    public Task<ProjectDeleteResult> DeleteAsync(Guid id, long expectedRevision, CancellationToken cancellationToken) =>
        repository.DeleteAsync(new ProjectId(id), expectedRevision, cancellationToken);





    public async Task<ProjectUpdateResult> UpdateSecurityAsync(
        Guid id,
        UpdateProjectSecurityRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var projectId = new ProjectId(id);
        var stored = await repository.GetAsync(projectId, cancellationToken);
        if (stored is null)
        {
            return ProjectUpdateResult.NotFound();
        }

        var project = stored.Project;
        project.ReplaceSecuritySettings(
            request.DirectoryGrants.Select(item => new DirectoryGrant(
                new DirectoryGrantId(item.Id),
                item.DisplayName,
                item.CanonicalRoot,
                item.Recursive,
                item.ToolNames)),
            request.McpServers.Select(item => new McpServerBinding(
                new McpServerId(item.Id),
                item.DisplayName,
                ParseTransport(item.Transport),
                item.Enabled)),
            request.ToolPolicies.Select(item => new ToolPolicy(
                new ToolIdentity(new McpServerId(item.ServerId), item.Name, item.SchemaHash),
                ParseDecision(item.Decision),
                item.MaxCallsPerRun,
                item.TimeoutSeconds is { } timeout ? TimeSpan.FromSeconds(timeout) : null)),
            clock.UtcNow, request.PrimaryDirectory, request.ClearPrimaryDirectory);
        var result = await repository.SaveAsync(project, request.Revision, cancellationToken);
        return result.IsSaved
            ? ProjectUpdateResult.Updated(ToDetails(project, result.Revision))
            : ProjectUpdateResult.Conflict(result.Revision);
    }

    public async Task<ProjectUpdateResult> AddDirectoryGrantAsync(
        Guid id, long expectedRevision, DirectoryGrantSettings grant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grant);
        var stored = await repository.GetAsync(new ProjectId(id), cancellationToken);
        if (stored is null) return ProjectUpdateResult.NotFound();

        var project = stored.Project;
        project.AddDirectoryGrant(new DirectoryGrant(
            new DirectoryGrantId(grant.Id), grant.DisplayName, grant.CanonicalRoot,
            grant.Recursive, grant.ToolNames), clock.UtcNow);
        var result = await repository.SaveAsync(project, expectedRevision, cancellationToken);
        return result.IsSaved
            ? ProjectUpdateResult.Updated(ToDetails(project, result.Revision))
            : ProjectUpdateResult.Conflict(result.Revision);
    }

    public async Task<ProjectUpdateResult> AddDirectoryGrantsAsync(
        Guid id, long expectedRevision, IReadOnlyList<DirectoryGrantSettings> grants, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grants);
        if (grants.Count == 0) throw new ArgumentException("At least one directory grant is required.", nameof(grants));
        // Construct every grant before touching the aggregate, including when storage is in memory.
        var additions = grants.Select(grant =>
        {
            ArgumentNullException.ThrowIfNull(grant);
            return new DirectoryGrant(new DirectoryGrantId(grant.Id), grant.DisplayName,
                grant.CanonicalRoot, grant.Recursive, grant.ToolNames);
        }).ToArray();
        var stored = await repository.GetAsync(new ProjectId(id), cancellationToken);
        if (stored is null) return ProjectUpdateResult.NotFound();
        if (stored.Revision != expectedRevision) return ProjectUpdateResult.Conflict(stored.Revision);

        stored.Project.AddDirectoryGrants(additions, clock.UtcNow);
        var result = await repository.SaveAsync(stored.Project, expectedRevision, cancellationToken);
        return result.IsSaved
            ? ProjectUpdateResult.Updated(ToDetails(stored.Project, result.Revision))
            : ProjectUpdateResult.Conflict(result.Revision);
    }

    public async Task<ProjectUpdateResult> SetPrimaryDirectoryAsync(
        Guid id, long expectedRevision, string? primaryDirectory, CancellationToken cancellationToken)
    {
        var stored = await repository.GetAsync(new ProjectId(id), cancellationToken);
        if (stored is null) return ProjectUpdateResult.NotFound();
        if (stored.Revision != expectedRevision) return ProjectUpdateResult.Conflict(stored.Revision);

        stored.Project.SetPrimaryDirectory(primaryDirectory, clock.UtcNow);
        var result = await repository.SaveAsync(stored.Project, expectedRevision, cancellationToken);
        return result.IsSaved
            ? ProjectUpdateResult.Updated(ToDetails(stored.Project, result.Revision))
            : ProjectUpdateResult.Conflict(result.Revision);
    }

    public async Task<ProjectUpdateResult> RemoveDirectoryGrantAsync(
        Guid id, long expectedRevision, Guid grantId, CancellationToken cancellationToken)
    {
        var stored = await repository.GetAsync(new ProjectId(id), cancellationToken);
        if (stored is null) return ProjectUpdateResult.NotFound();

        var project = stored.Project;
        project.RemoveDirectoryGrant(new DirectoryGrantId(grantId), clock.UtcNow);
        var result = await repository.SaveAsync(project, expectedRevision, cancellationToken);
        return result.IsSaved
            ? ProjectUpdateResult.Updated(ToDetails(project, result.Revision))
            : ProjectUpdateResult.Conflict(result.Revision);
    }

    public async Task<ProjectDetails?> SetToolPolicyAsync(Guid id, ToolPolicySettings policy, CancellationToken cancellationToken)
    {
        var stored = await repository.GetAsync(new ProjectId(id), cancellationToken);
        if (stored is null) return null;
        if (stored.Project.McpServers.All(server => server.Id.Value != policy.ServerId))
        {
            var server = (await globalSettingsRepository.LoadAsync(cancellationToken)).McpServers
                .SingleOrDefault(item => item.Id == policy.ServerId) ?? throw new ArgumentException("MCP server not found.");
            stored.Project.AddMcpServer(new McpServerBinding(new McpServerId(server.Id), server.Name,
                ParseTransport(server.Transport), server.Enabled), clock.UtcNow);
        }
        stored.Project.SetToolPolicy(new ToolPolicy(new ToolIdentity(new McpServerId(policy.ServerId), policy.Name,
            policy.SchemaHash), ParseDecision(policy.Decision), policy.MaxCallsPerRun,
            policy.TimeoutSeconds is { } timeout ? TimeSpan.FromSeconds(timeout) : null), clock.UtcNow);
        var result = await repository.SaveAsync(stored.Project, stored.Revision, cancellationToken);
        return result.IsSaved ? ToDetails(stored.Project, result.Revision) : null;
    }

    public async Task<ProjectDetails?> RemoveToolPolicyAsync(Guid id, Guid serverId, string name,
        string schemaHash, CancellationToken cancellationToken)
    {
        var stored = await repository.GetAsync(new ProjectId(id), cancellationToken);
        if (stored is null) return null;
        stored.Project.RemoveToolPolicy(new ToolIdentity(new McpServerId(serverId), name, schemaHash), clock.UtcNow);
        var result = await repository.SaveAsync(stored.Project, stored.Revision, cancellationToken);
        return result.IsSaved ? ToDetails(stored.Project, result.Revision) : null;
    }

    public async Task<ProjectUpdateResult> UpdateColorAsync(
        Guid id, UpdateProjectColorRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stored = await repository.GetAsync(new ProjectId(id), cancellationToken);
        if (stored is null) return ProjectUpdateResult.NotFound();
        if (stored.Revision != request.Revision) return ProjectUpdateResult.Conflict(stored.Revision);

        stored.Project.SetColor(request.Color, clock.UtcNow);
        var result = await repository.SaveAsync(stored.Project, request.Revision, cancellationToken);
        return result.IsSaved
            ? ProjectUpdateResult.Updated(ToDetails(stored.Project, result.Revision))
            : ProjectUpdateResult.Conflict(result.Revision);
    }

    private static ProjectSummary ToSummary(Project project, long revision, bool isPinned = false) =>
        new(project.Id.Value, project.Name, project.Description, project.UpdatedAt, revision, project.ConnectionId?.Value,
            isPinned, project.IdeWorkspaceRoot is not null, project.PrimaryDirectory, project.Color);

    private static ProjectDetails ToDetails(Project project, long revision) =>
        new(
            project.Id.Value,
            project.Name,
            project.Description,
            project.CreatedAt,
            project.UpdatedAt,
            revision,
            project.DirectoryGrants.Select(item => new DirectoryGrantSettings(
                item.Id.Value,
                item.DisplayName,
                item.CanonicalRoot,
                item.Recursive,
                item.ToolNames.Order(StringComparer.Ordinal).ToArray())).ToArray(),
            project.McpServers.Select(item => new McpServerSettings(
                item.Id.Value,
                item.DisplayName,
                item.Transport.ToString(),
                item.Enabled)).ToArray(),
            project.ToolPolicies.Select(item => new ToolPolicySettings(
                item.Tool.ServerId.Value,
                item.Tool.Name,
                item.Tool.SchemaHash,
                item.Decision.ToString(),
                item.MaxCallsPerRun,
                item.Timeout is { } timeout ? checked((long)timeout.TotalSeconds) : null)).ToArray(),
            project.ConnectionId?.Value,
            project.IdeWorkspaceRoot,
            project.PrimaryDirectory,
            project.Color);

    private static McpTransportKind ParseTransport(string value) =>
        Enum.TryParse<McpTransportKind>(value, true, out var transport)
            ? transport
            : throw new ArgumentException($"Unsupported MCP transport '{value}'.", nameof(value));

    private static ToolPolicyDecision ParseDecision(string value) =>
        Enum.TryParse<ToolPolicyDecision>(value, true, out var decision)
            ? decision
            : throw new ArgumentException($"Unsupported tool policy decision '{value}'.", nameof(value));
}
