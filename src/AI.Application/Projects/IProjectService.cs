namespace AI.Application.Projects;

using AI.Contracts.Projects;

public interface IProjectService
{
    Task<IReadOnlyList<ProjectSummary>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Remembers the order the person gave the projects; <see cref="ListAsync"/> follows it.</summary>
    Task ReorderAsync(ReorderProjectsRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Pins a project to the top of the sidebar or unpins it; <see cref="ListAsync"/> lists the
    /// pinned ones first, in the order they were pinned. Returns false when there is no such project.
    /// </summary>
    Task<bool> PinAsync(Guid id, PinProjectRequest request, CancellationToken cancellationToken);

    Task<ProjectDetails?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<ProjectDetails> CreateAsync(CreateProjectRequest request, CancellationToken cancellationToken);
    Task<ProjectUpdateResult> OpenIdeWorkspaceAsync(OpenIdeWorkspaceRequest request, CancellationToken cancellationToken);

    Task<ProjectUpdateResult> UpdateAsync(Guid id, UpdateProjectRequest request, CancellationToken cancellationToken);

    /// <summary>Paints the project in an accent swatch or takes the colour off.</summary>
    Task<ProjectUpdateResult> UpdateColorAsync(Guid id, UpdateProjectColorRequest request, CancellationToken cancellationToken);

    Task<ProjectUpdateResult> UpdateSecurityAsync(
        Guid id,
        UpdateProjectSecurityRequest request,
        CancellationToken cancellationToken);

    Task<ProjectUpdateResult> AddDirectoryGrantAsync(
        Guid id, long expectedRevision, DirectoryGrantSettings grant, CancellationToken cancellationToken);

    Task<ProjectUpdateResult> AddDirectoryGrantsAsync(
        Guid id, long expectedRevision, IReadOnlyList<DirectoryGrantSettings> grants, CancellationToken cancellationToken);

    Task<ProjectUpdateResult> SetPrimaryDirectoryAsync(
        Guid id, long expectedRevision, string? primaryDirectory, CancellationToken cancellationToken);

    Task<ProjectUpdateResult> RemoveDirectoryGrantAsync(
        Guid id, long expectedRevision, Guid grantId, CancellationToken cancellationToken);

    Task<ProjectDetails?> SetToolPolicyAsync(Guid id, ToolPolicySettings policy, CancellationToken cancellationToken);
    Task<ProjectDetails?> RemoveToolPolicyAsync(Guid id, Guid serverId, string name, string schemaHash, CancellationToken cancellationToken);



    Task<ProjectDeleteResult> DeleteAsync(Guid id, long expectedRevision, CancellationToken cancellationToken);
}
