namespace AI.Application.Tools;

using System.Text.Json;
using Contracts.Chat;
using Contracts.Tools;
using Workspace;

public sealed class ParallelToolReads(IToolPolicyResolver policies, IWorkspaceChangeTracker workspace,
    IToolResultModelProjector modelProjector) : IParallelToolReads
{
    /// <summary>
    /// A tool declared read-only may run with other reads once the independent policy check has
    /// already allowed it. The annotation never grants access; it only schedules an allowed call.
    /// A wait or a question still runs in sequence because its time belongs to an event or person.
    /// </summary>
    public bool CanRunAlongside(AgentTool tool) =>
        tool.Descriptor.Annotations?.ReadOnlyHint == true
        && tool.OriginalName is not ("trigger_wait" or "process_wait" or "subtask_wait")
        && !tool.AsksTheUser;

    /// <summary>
    /// Starts every call of the batch that may run alongside the others: a declared read-only call
    /// that its policy allows without confirmation and within its call limit. A batch with fewer
    /// than two such calls starts nothing here and runs in turn as before.
    /// </summary>
    public async Task StartAsync(IReadOnlyList<ChatToolCall> calls, int startIndex,
        IReadOnlyList<AgentTool> selectedTools, IToolSession? session, IReadOnlyDictionary<string, int> counts,
        WorkspaceRunKey runKey, IDictionary<int, StartedToolRead> started, CancellationToken batchToken,
        CancellationToken cancellationToken)
    {
        if (session is null || calls.Count - startIndex < 2) return;
        var candidates = new List<(int Index, AgentTool Tool, string Arguments, EffectiveToolPolicy Policy)>();
        var planned = new Dictionary<string, int>(counts, StringComparer.Ordinal);
        for (var index = startIndex; index < calls.Count; index++)
        {
            var call = calls[index];
            if (selectedTools.SingleOrDefault(item => item.ModelDefinition.Name == call.Name) is not { } tool
                || !CanRunAlongside(tool)) break;
            var count = planned[call.Name] = planned.GetValueOrDefault(call.Name) + 1;
            string arguments;
            try
            {
                arguments = session.ValidateArguments(tool, call.Arguments);
            }
            catch (Exception error) when (error is ArgumentException or JsonException)
            {
                // Its turn in the batch reports the error, and it remains a barrier to later calls.
                break;
            }
            var policy = await policies.ResolveAsync(runKey.ProjectId, runKey.ChatId, runKey.BranchId,
                tool.ServerId, tool.OriginalName, tool.SchemaHash, arguments, cancellationToken);
            if (policy.Decision != "Allow" || count > policy.MaxCalls) break;
            candidates.Add((index, tool, policy.Command?.Subject.Arguments ?? arguments, policy));
        }
        if (candidates.Count < 2) return;
        foreach (var (index, tool, arguments, policy) in candidates)
        {
            await workspace.RecordIntentAsync(runKey, tool.Descriptor, arguments, cancellationToken);
            started.Add(index, new StartedToolRead(tool, arguments, ReadAsync(session, tool, arguments, policy, batchToken, cancellationToken)));
        }
    }

    private async Task<ToolCallResult> ReadAsync(IToolSession session, AgentTool tool, string arguments,
        EffectiveToolPolicy policy, CancellationToken batchToken, CancellationToken cancellationToken)
    {
        // Off the caller's thread at once, so a server that does its work before its first await
        // cannot hold up the reads started after it.
        await Task.Yield();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(batchToken);
        var patience = new ToolCallPatience(timeout, TimeSpan.FromSeconds(policy.TimeoutSeconds + 2));
        try
        {
            return await session.CallAsync(tool, arguments, new Progress<ToolProgress>(_ => patience.Renew()), timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !batchToken.IsCancellationRequested)
        {
            var content = new[] { ToolContent.OfText($"The tool went silent for {policy.TimeoutSeconds} seconds. "
                + "Its effects may have occurred. Do not automatically repeat it.") };
            return new ToolCallResult(content, null, null, true, modelProjector.Project(content, null, true));
        }
    }
}
