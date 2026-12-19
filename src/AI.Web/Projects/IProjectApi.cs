namespace AI.Web.Projects;

using AI.Contracts.Projects;

public interface IProjectApi
{
    Task<IReadOnlyList<ProjectSummary>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Remembers the order of the projects on the Host, for every client.</summary>
    Task ReorderAsync(IReadOnlyList<Guid> projectIds, CancellationToken cancellationToken);

    /// <summary>Pins or unpins a project on the Host, so the pinned ones lead the sidebar everywhere.</summary>
    Task<bool> PinAsync(Guid id, bool isPinned, CancellationToken cancellationToken);

    Task<ProjectDetails?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<ProjectDetails> CreateAsync(CreateProjectRequest request, CancellationToken cancellationToken);

    Task<ProjectUpdateResult> UpdateAsync(Guid id, UpdateProjectRequest request, CancellationToken cancellationToken);

    /// <summary>Paints the project in an accent swatch, or takes the colour off.</summary>
    Task<ProjectUpdateResult> UpdateColorAsync(Guid id, UpdateProjectColorRequest request, CancellationToken cancellationToken);

    Task<ProjectUpdateResult> UpdateSecurityAsync(
        Guid id,
        UpdateProjectSecurityRequest request,
        CancellationToken cancellationToken);



    Task<ProjectDeleteResult> DeleteAsync(Guid id, long revision, CancellationToken cancellationToken);
    Task<ProjectDetails?> SetToolPolicyAsync(Guid id, ToolPolicySettings policy, CancellationToken cancellationToken);
    Task<ProjectDetails?> RemoveToolPolicyAsync(Guid id, Guid serverId, string name, string schemaHash, CancellationToken cancellationToken);
}
