namespace AI.Application.Skills;

using AI.Contracts.Skills;

public interface ISkillCatalog
{
    IReadOnlyList<SkillDefinition> List();
    SkillDefinition? GetById(string id);
    Task<IReadOnlyList<SkillDefinition>> ListStoredAsync(Guid? projectId, CancellationToken cancellationToken) =>
        ListAsync(projectId, cancellationToken);
    Task<IReadOnlyList<SkillDefinition>> ListAsync(Guid? projectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<SkillDefinition>> ListForPathsAsync(Guid? projectId, IReadOnlyList<string> paths,
        CancellationToken cancellationToken) => ListAsync(projectId, cancellationToken);
    Task<SkillDefinition?> GetByIdAsync(string id, Guid? projectId, CancellationToken cancellationToken);
    Task<SkillDefinition?> GetForPathsAsync(string id, Guid projectId, IReadOnlyList<string> paths,
        CancellationToken cancellationToken) => GetByIdAsync(id, projectId, cancellationToken);
    Task<SkillWriteResult> SaveAsync(SkillWriteRequest request, CancellationToken cancellationToken);
    Task<SkillWriteResult> DeleteAsync(string id, string scope, Guid? projectId, long revision,
        CancellationToken cancellationToken);
    Task DeleteProjectAsync(Guid projectId, CancellationToken cancellationToken);
}
