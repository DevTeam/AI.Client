namespace AI.Acp.Agent;

using AI.Contracts.Chats;
using AI.Contracts.Runs;
using AI.Contracts.Workspace;
using Protocol;

/// <summary>
/// Turns the tool calls of a turn, as the run snapshots and stored messages show them, into
/// <c>tool_call</c> and <c>tool_call_update</c> notifications, each state sent once.
/// </summary>
/// <remarks>
/// A call is announced from whichever the adapter sees first: the assistant message that asks for it
/// (pending) or the run's active tools (in progress). Its result comes from the tool message that
/// answers it. Snapshots can skip states, so any of them may be the first and only one seen.
///
/// The Host measures file changes for the turn as a whole, not per call. A changed file's diff is
/// added to the finished call that named the file, which is the call that changed it in practice.
/// </remarks>
public sealed class TurnTools(IToolCallDescriber describer)
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly Dictionary<string, Call> _calls = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    /// <summary>Whether a call with this name and these arguments is announced and not finished; its id.</summary>
    public string? FindOpen(string name, string? arguments) =>
        _calls.FirstOrDefault(pair => !pair.Value.Finished && pair.Value.Name == name && pair.Value.Arguments == arguments).Key;

    public IReadOnlyList<object> ObserveActive(IReadOnlyList<ActiveToolInvocation>? active)
    {
        var updates = new List<object>();
        foreach (var invocation in active ?? [])
        {
            if (!_calls.TryGetValue(invocation.CallId, out var call))
            {
                call = Announce(invocation.CallId, invocation.Name, invocation.Arguments, AcpToolStatus.InProgress, updates);
                call.Running = true;
            }
            else if (!call.Running && !call.Finished)
            {
                call.Running = true;
                updates.Add(new ToolCallProgress(invocation.CallId, AcpToolStatus.InProgress));
            }
        }

        return updates;
    }

    /// <param name="messages">Messages the turn stored, in order; ones seen before are skipped.</param>
    /// <param name="loadContent">Loads a tool message's content that the view left out.</param>
    public async Task<IReadOnlyList<object>> ObserveMessagesAsync(
        IEnumerable<ChatMessageView> messages, Func<ChatMessageView, Task<string?>> loadContent)
    {
        var updates = new List<object>();
        foreach (var message in messages)
        {
            if (message.Role == "Assistant")
            {
                foreach (var request in message.ToolCalls ?? [])
                {
                    if (!_calls.ContainsKey(request.Id)) Announce(request.Id, request.Name, request.Arguments, AcpToolStatus.Pending, updates);
                }
            }
            else if (message is { Role: "Tool", ToolCallId: { } callId })
            {
                if (_calls.TryGetValue(callId, out var call) && call.Finished) continue;
                call ??= Announce(callId, "tool", null, AcpToolStatus.InProgress, updates);
                call.Finished = true;
                var content = message.ContentOmitted ? await loadContent(message) : null;
                if (message.Plan is { } plan) updates.Add(Plan(plan));
                var result = describer.DescribeResult(call.Name, call.Arguments, message, content);
                call.Result = result.Content;
                call.Locations.AddRange(result.Locations.Where(location => !call.Locations.Contains(location)));
                updates.Add(new ToolCallProgress(
                    callId,
                    result.Failed ? AcpToolStatus.Failed : AcpToolStatus.Completed,
                    Content: result.Content.Count > 0 ? result.Content : null,
                    Locations: result.Locations.Count > 0 ? result.Locations : null));
            }
        }

        return updates;
    }

    /// <summary>The turn's file changes so far; each diff not sent yet goes to the call that named its file.</summary>
    public IReadOnlyList<object> ObserveChanges(WorkspaceChangeSet? changes)
    {
        var touched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in changes?.Files ?? [])
        {
            if (file.Diff is not { Length: > 0 } diff) continue;
            var owner = _order.LastOrDefault(id => _calls[id] is { Finished: true } call
                                                   && call.Locations.Any(location => PathComparer.Equals(location.Path, file.Path)));
            if (owner is null || _calls[owner].Diffs.TryGetValue(file.Path, out var sent) && sent == diff) continue;
            _calls[owner].Diffs[file.Path] = diff;
            touched.Add(owner);
        }

        // Content replaces what a client shows for the call, so it carries the result again.
        return touched.Select(id =>
        {
            var call = _calls[id];
            var content = call.Result.Concat(call.Diffs.Values.Select(diff =>
                new ToolCallContent(new TextContent($"```diff\n{diff.TrimEnd()}\n```")))).ToArray();
            return (object)new ToolCallProgress(id, Content: content);
        }).ToArray();
    }

    /// <summary>The chat's plan as an ACP plan; ACP has no skipped or failed step, so those count as done.</summary>
    private static PlanUpdate Plan(AI.Contracts.Plans.ChatPlan plan) =>
        new([.. plan.Steps.Select(step => new PlanEntry(
            step.Note is { Length: > 0 } note ? $"{step.Title} — {note}" : step.Title,
            "medium",
            step.Status switch
            {
                AI.Contracts.Plans.ChatPlanStepStatus.Pending => "pending",
                AI.Contracts.Plans.ChatPlanStepStatus.InProgress => "in_progress",
                _ => "completed"
            }))]);

    private Call Announce(string id, string name, string? arguments, string status, List<object> updates)
    {
        var call = new Call(name, arguments);
        _calls[id] = call;
        _order.Add(id);
        var view = describer.DescribeCall(name, arguments);
        call.Locations.AddRange(view.Locations);
        updates.Add(new ToolCallStart(id, view.Title, view.Kind, status,
            Locations: view.Locations.Count > 0 ? view.Locations : null, RawInput: view.RawInput));
        return call;
    }

    private sealed class Call(string name, string? arguments)
    {
        public string Name { get; } = name;

        public string? Arguments { get; } = arguments;

        public bool Running { get; set; }

        public List<ToolCallLocation> Locations { get; } = [];

        public IReadOnlyList<ToolCallContent> Result { get; set; } = [];

        public Dictionary<string, string> Diffs { get; } = new(PathComparer);

        public bool Finished { get; set; }
    }
}
