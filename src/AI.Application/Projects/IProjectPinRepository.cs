namespace AI.Application.Projects;

/// <summary>
/// The projects pinned to the top of the sidebar, kept apart from the projects themselves: pinning
/// a project is not an edit of it and must not change its revision or race an edit in progress.
/// </summary>
public interface IProjectPinRepository
{
    /// <summary>The pinned project ids, first to last; empty while nothing is pinned.</summary>
    Task<IReadOnlyList<Guid>> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(IReadOnlyList<Guid> projectIds, CancellationToken cancellationToken);
}
