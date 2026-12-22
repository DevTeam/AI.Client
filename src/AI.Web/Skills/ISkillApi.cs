namespace AI.Web.Skills;

using AI.Contracts.Skills;

public interface ISkillApi
{
    Task<IReadOnlyList<SkillDefinition>> ListStoredAsync(Guid projectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<SkillDefinition>> ListAsync(Guid? projectId, CancellationToken cancellationToken);

    /// <summary>
    /// The same list without the SKILL.md documents, for a reader that shows names and descriptions
    /// only. The document is read once a skill is opened or run.
    /// </summary>
    Task<IReadOnlyList<SkillDefinition>> ListBriefAsync(Guid? projectId, CancellationToken cancellationToken) =>
        ListAsync(projectId, cancellationToken);

    Task<IReadOnlyList<SkillDefinition>> ListRootBriefAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>
    /// The project's workspace skills and the issues their discovery found, from one walk over the
    /// project's directories.
    /// </summary>
    Task SetWorkspaceEnabledAsync(Guid projectId, IReadOnlyDictionary<string, bool> changes, CancellationToken token);
    Task<WorkspaceSkills> DiscoverWorkspaceAsync(Guid projectId, CancellationToken cancellationToken);
    Task<SkillDefinition?> ResolveAsync(string id, Guid? projectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<SkillRunRecord>> ListRunsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<WorkspaceSkillDiagnostic>> ListWorkspaceDiagnosticsAsync(Guid projectId, CancellationToken cancellationToken);
    Task<SkillDefinition> SaveAsync(SkillWriteRequest request, CancellationToken cancellationToken);
    Task DeleteAsync(SkillDefinition skill, CancellationToken cancellationToken);
}
