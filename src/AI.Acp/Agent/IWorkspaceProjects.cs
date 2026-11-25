namespace AI.Acp.Agent;

using Host;

/// <summary>Maps a session's working directory to the Host project that grants it.</summary>
public interface IWorkspaceProjects
{
    /// <summary>
    /// The project with a grant whose root is <paramref name="workingDirectory"/>. When there is none,
    /// a project named after the directory is created with a recursive read and write grant over it.
    /// </summary>
    Task<Guid> FindOrCreateAsync(IHostApi api, string workingDirectory, CancellationToken cancellationToken);
}
