namespace AI.Application.Tools;

using Contracts.Chat;
using Contracts.Tools;
using Workspace;

/// <summary>A read started ahead of its turn, with the arguments checked before it started.</summary>
public sealed record StartedToolRead(AgentTool Tool, string Arguments, Task<ToolCallResult> Result);

public interface IParallelToolReads
{
    bool CanRunAlongside(AgentTool tool);

    /// <summary>Adds each started call to the caller's batch so it can always cancel and await it.</summary>
    Task StartAsync(IReadOnlyList<ChatToolCall> calls, int startIndex, IReadOnlyList<AgentTool> selectedTools,
        IToolSession? session, IReadOnlyDictionary<string, int> counts, WorkspaceRunKey runKey,
        IDictionary<int, StartedToolRead> started, CancellationToken batchToken, CancellationToken cancellationToken);
}
