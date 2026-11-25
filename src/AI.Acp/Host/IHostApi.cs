namespace AI.Acp.Host;

using AI.Contracts.Chats;
using AI.Contracts.Projects;
using AI.Contracts.Runs;

/// <summary>The part of the Host's HTTP API the ACP adapter uses.</summary>
public interface IHostApi : IDisposable
{
    Task<IReadOnlyList<ProjectSummary>> ListProjectsAsync(CancellationToken cancellationToken);

    Task<ProjectDetails> GetProjectAsync(Guid projectId, CancellationToken cancellationToken);

    Task<ProjectDetails> CreateProjectAsync(CreateProjectRequest request, CancellationToken cancellationToken);

    Task<ProjectDetails> UpdateSecurityAsync(Guid projectId, UpdateProjectSecurityRequest request, CancellationToken cancellationToken);

    Task<ChatDetails> CreateChatAsync(Guid projectId, CreateChatRequest request, CancellationToken cancellationToken);

    Task<ChatRunSnapshot> SubmitAsync(Guid projectId, Guid chatId, SubmitChatMessageRequest request, CancellationToken cancellationToken);

    Task StopAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken);

    Task<ChatDetails> GetTranscriptAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ChatRunSnapshot>> GetRunsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The run events stream (<c>/api/runs/events</c>), from its first, full snapshot on. It ends when
    /// the Host closes the stream.
    /// </summary>
    IAsyncEnumerable<ChatRunSnapshotUpdate> SubscribeRunsAsync(CancellationToken cancellationToken);
}
