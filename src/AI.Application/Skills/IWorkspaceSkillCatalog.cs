namespace AI.Application.Skills;

using AI.Contracts.Skills;

public interface IWorkspaceSkillCatalog
{
    Task<WorkspaceSkills> DiscoverAsync(Guid projectId, CancellationToken cancellationToken,
        IReadOnlyList<string>? targetPaths = null);
    Task<SkillDefinition?> FindAsync(Guid projectId, string id, CancellationToken cancellationToken);
}
