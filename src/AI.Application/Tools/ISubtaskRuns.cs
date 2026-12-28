namespace AI.Application.Tools;

using AI.Contracts.Tools;
using System.Text.Json;

/// <summary>Delegated work belongs to one parent run, independently of individual MCP calls.</summary>
public interface ISubtaskRuns
{
    const int DefaultTimeoutSeconds = 86_400;
    // Largest whole-second delay supported by CancellationTokenSource.
    const int MaxTimeoutSeconds = 4_294_967;
    const int WaitLimitMs = 180_000;

    IAsyncDisposable Begin(ToolRunContext owner, CancellationToken cancellationToken);
    int NextConnection(ToolRunContext owner);
    bool IsExcluded(ToolRunContext owner, Guid connectionId);
    void Exclude(ToolRunContext owner, Guid connectionId);
    SubtaskSnapshot Start(ToolRunContext owner, string task,
        Func<Action<string>, CancellationToken, Task<SubtaskCompletion>> execute,
        int timeoutSeconds = DefaultTimeoutSeconds);
    Task<SubtaskWaitResult> WaitAsync(ToolRunContext owner, IReadOnlyList<string> taskIds, bool all,
        int waitTimeoutMs, IProgress<SubtaskProgress>? progress, CancellationToken cancellationToken);
    Task<SubtaskWaitResult> StopAsync(ToolRunContext owner, IReadOnlyList<string> taskIds, CancellationToken cancellationToken);
    IReadOnlyList<SubtaskSnapshot> Outstanding(ToolRunContext owner);
    IReadOnlyList<SubtaskTranscriptEntry> Transcript(ToolRunContext owner, IReadOnlyList<string> taskIds);
    void Acknowledge(ToolRunContext owner, JsonElement? result);
    Task StopAllAsync(ToolRunContext owner);
}

public sealed record SubtaskProgress(int Done, int Total, string Message);
