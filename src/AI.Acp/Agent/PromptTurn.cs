namespace AI.Acp.Agent;

using System.Text.Json;
using AI.Contracts.Chats;
using AI.Contracts.Runs;
using Host;
using JsonRpc;
using Protocol;

/// <summary>
/// One <c>session/prompt</c>: submits the message, streams the answer and the tool calls from the
/// Host's run events, asks the client what the run waits for, and says why the turn stopped.
/// </summary>
internal sealed class PromptTurn(
    IHostApi api,
    IJsonRpcPeer peer,
    AcpSession session,
    PromptContent content,
    IToolCallDescriber describer,
    IUserPromptForms? forms,
    TextWriter log)
{
    // The run events stream is the fast path; a turn also looks at /api/runs this often, so a frame
    // the stream coalesced away or a stream that broke cannot leave it waiting.
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly TurnText _answer = new();
    private readonly TurnTools _tools = new(describer);
    private readonly Guid _messageId = Guid.CreateVersion7();
    private readonly HashSet<Guid> _seenMessages = [];
    private readonly HashSet<Guid> _asked = [];
    private readonly List<Task> _questions = [];
    private bool _afterMessage;
    private string? _draft;
    private long _submittedRevision;

    public async Task<PromptResult> RunAsync(CancellationToken cancellationToken)
    {
        using var stopEvents = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var events = api.SubscribeRunsAsync(stopEvents.Token).GetAsyncEnumerator(stopEvents.Token);
        Task<bool>? next = null;
        try
        {
            // The first frame is the full state before the message; waiting for it means nothing the
            // turn does afterwards can be missed by the subscription.
            next = await FirstFrameAsync(events, cancellationToken);
            var run = await api.SubmitAsync(session.ProjectId, session.ChatId,
                new SubmitChatMessageRequest(Guid.CreateVersion7(), _messageId, content.Text, ChatSubmitMode.Send, session.ChatId,
                    Resources: content.Resources.Count > 0 ? content.Resources : null),
                cancellationToken);
            // Frames older than the submission describe the previous turn and must not end this one.
            _submittedRevision = run.Revision;
            // A cancel that came while the message was on its way found nothing to stop.
            if (session.CancelRequested) await api.StopAsync(session.ProjectId, session.ChatId, session.ChatId, cancellationToken);
            _draft = run.DraftContent;
            await ObserveAsync(run, stopEvents.Token, cancellationToken);
            while (!Finished(run))
            {
                ChatRunSnapshotUpdate? update = null;
                if (next is not null)
                {
                    var tick = Task.Delay(PollInterval, cancellationToken);
                    if (await Task.WhenAny(next, tick) == next)
                    {
                        if (await SafeAsync(next)) update = events.Current;
                        // A stream that ended or broke leaves the turn to polling.
                        next = update is null ? null : events.MoveNextAsync().AsTask();
                    }
                }
                else
                {
                    await Task.Delay(PollInterval / 2, cancellationToken);
                }

                if (update is not null)
                {
                    run = Apply(update, run);
                }
                else if ((await api.GetRunsAsync(cancellationToken)).FirstOrDefault(Current) is { } polled)
                {
                    run = polled;
                    _draft = polled.DraftContent;
                }

                await ObserveAsync(run, stopEvents.Token, cancellationToken);
            }

            await ReconcileAsync(cancellationToken);
            return Outcome(run);
        }
        finally
        {
            // An async iterator cannot be disposed while a read is pending: the read is cancelled
            // and its end awaited first, whatever it ends with. Questions still open with the client
            // are abandoned the same way: the run no longer waits for them.
            await stopEvents.CancelAsync();
            if (next is not null) await next.ContinueWith(_ => { }, TaskScheduler.Default);
            await Task.WhenAll(_questions).ContinueWith(_ => { }, TaskScheduler.Default);
            try { await events.DisposeAsync(); }
            catch (OperationCanceledException) { }
            catch (HttpRequestException) { }
            catch (IOException) { }
        }
    }

    private static async Task<Task<bool>?> FirstFrameAsync(IAsyncEnumerator<ChatRunSnapshotUpdate> events, CancellationToken cancellationToken)
    {
        var first = events.MoveNextAsync().AsTask();
        var timeout = Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        if (await Task.WhenAny(first, timeout) != first) return first;
        return await SafeAsync(first) ? events.MoveNextAsync().AsTask() : null;
    }

    private static async Task<bool> SafeAsync(Task<bool> next)
    {
        try { return await next; }
        catch (Exception error) when (error is HttpRequestException or IOException or HostApiException or JsonException)
        {
            return false;
        }
    }

    private bool Ours(ChatRunSnapshot run) => run.ChatId == session.ChatId && run.BranchId == session.ChatId;

    private bool Current(ChatRunSnapshot run) => Ours(run) && run.Revision >= _submittedRevision;

    private ChatRunSnapshot Apply(ChatRunSnapshotUpdate update, ChatRunSnapshot run)
    {
        if (update.Runs.FirstOrDefault(Current) is { } changed)
        {
            run = changed;
            _draft = changed.DraftContent;
        }

        // An append extends the draft only when it starts where the one held ends; otherwise the
        // next whole snapshot or poll brings it.
        foreach (var append in update.DraftAppends ?? [])
        {
            if (append.ChatId == session.ChatId && append.BranchId == session.ChatId && append.BaseLength == (_draft?.Length ?? 0))
                _draft = (_draft ?? string.Empty) + append.Content;
        }

        return run;
    }

    /// <summary>
    /// The turn is over once the message has left the queue and nothing generates, or the run stopped
    /// for good. A completed run still holding the message is the previous turn's state.
    /// </summary>
    private bool Finished(ChatRunSnapshot run) => run.Status switch
    {
        ChatRunStatus.Generating => false,
        ChatRunStatus.Failed or ChatRunStatus.Interrupted or ChatRunStatus.Paused => true,
        _ => run.Queue.All(item => item.Id != _messageId)
    };

    private PromptResult Outcome(ChatRunSnapshot run)
    {
        if (session.CancelRequested) return new PromptResult(AcpStopReasons.Cancelled);
        return run.Status switch
        {
            ChatRunStatus.Failed => throw new JsonRpcException(run.Error ?? "The turn failed."),
            ChatRunStatus.Interrupted => throw new JsonRpcException("The turn was interrupted because the Host stopped."),
            // Stopped from another window: for this client the turn was cancelled.
            ChatRunStatus.Paused => new PromptResult(AcpStopReasons.Cancelled),
            _ => new PromptResult(AcpStopReasons.EndTurn)
        };
    }

    private async Task ObserveAsync(ChatRunSnapshot run, CancellationToken questions, CancellationToken cancellationToken)
    {
        foreach (var chunk in _answer.ObserveDraft(_draft)) await SendAsync(Chunk(chunk), cancellationToken);
        await ObserveMessagesAsync(run.MessageDelta?.Appends.Select(append => append.Message) ?? [], cancellationToken);
        foreach (var update in _tools.ObserveActive(run.ActiveTools)) await SendAsync(update, cancellationToken);
        // A frame that left the file changes out kept the ones sent before; null is not "none".
        if (run.WorkspaceChanges is { } changes)
            foreach (var update in _tools.ObserveChanges(changes)) await SendAsync(update, cancellationToken);
        if (run.PendingApproval is { } approval && _asked.Add(approval.Id))
            _questions.Add(Guard(AskApprovalAsync(approval, questions)));
        if (run.PendingPrompt is { } prompt && _asked.Add(prompt.Id))
            _questions.Add(Guard(AskPromptAsync(prompt, questions)));
    }

    /// <summary>Tool calls and results among messages stored after this turn's message.</summary>
    private async Task ObserveMessagesAsync(IEnumerable<ChatMessageView> messages, CancellationToken cancellationToken)
    {
        var fresh = new List<ChatMessageView>();
        foreach (var message in messages)
        {
            if (message.Id == _messageId)
            {
                _afterMessage = true;
                continue;
            }

            if (_afterMessage && _seenMessages.Add(message.Id)) fresh.Add(message);
        }

        if (fresh.Count == 0) return;
        var updates = await _tools.ObserveMessagesAsync(fresh,
            message => api.GetMessageContentAsync(session.ProjectId, session.ChatId, message.Id, cancellationToken));
        foreach (var update in updates) await SendAsync(update, cancellationToken);
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var transcript = await api.GetTranscriptAsync(session.ProjectId, session.ChatId, cancellationToken);
        await ObserveMessagesAsync(transcript.Messages, cancellationToken);
        var start = transcript.Messages.ToList().FindIndex(message => message.Id == _messageId);
        // A finished turn keeps its file changes on its last answer, not on the run.
        if (start >= 0 && transcript.Messages.Skip(start + 1).LastOrDefault(message => message.WorkspaceChanges is not null) is { } changed)
            foreach (var update in _tools.ObserveChanges(changed.WorkspaceChanges)) await SendAsync(update, cancellationToken);
        var answers = start < 0
            ? []
            : transcript.Messages.Skip(start + 1)
                .Where(message => message.Role == "Assistant" && !message.ContentOmitted)
                .Select(message => message.Content);
        foreach (var chunk in _answer.Reconcile(answers)) await SendAsync(Chunk(chunk), cancellationToken);
    }

    private async Task AskApprovalAsync(ToolApproval approval, CancellationToken cancellationToken)
    {
        var view = describer.DescribeCall(approval.Name, approval.Arguments);
        var callId = _tools.FindOpen(approval.Name, approval.Arguments) ?? approval.Id.ToString();
        var options = new List<PermissionOption>
        {
            new("allow", "Allow", AcpPermissionKind.AllowOnce),
            new("allow-chat", "Always allow in this chat", AcpPermissionKind.AllowAlways)
        };
        var patterns = approval.Command?.Options ?? [];
        options.AddRange(patterns.Select((pattern, index) =>
            new PermissionOption($"allow-command-{index}", $"Always allow `{pattern}` in this chat", AcpPermissionKind.AllowAlways)));
        options.Add(new PermissionOption("deny", "Deny", AcpPermissionKind.RejectOnce));
        var title = approval.Command?.Display is { Length: > 0 } command ? $"Run `{command}`" : view.Title;
        var warningContent = approval.Command?.Warnings is { Count: > 0 } warnings
            ? new[] { new ToolCallContent(new TextContent(string.Join("\n", warnings))) }
            : null;

        var chosen = await AskAsync(new PermissionToolCall(callId, title, view.Kind, AcpToolStatus.Pending, warningContent,
            view.Locations.Count > 0 ? view.Locations : null, view.RawInput), options, cancellationToken);
        var decision = chosen switch
        {
            "allow" => new ToolApprovalDecision(approval.Id, ToolApprovalAction.Allow),
            "allow-chat" => new ToolApprovalDecision(approval.Id, ToolApprovalAction.AllowForChat),
            { } id when id.StartsWith("allow-command-", StringComparison.Ordinal)
                        && int.TryParse(id["allow-command-".Length..], out var index) && index < patterns.Count
                => new ToolApprovalDecision(approval.Id, ToolApprovalAction.AllowForChat, patterns[index]),
            // A refusal, a dismissed dialog and an unknown answer are all a no.
            _ => new ToolApprovalDecision(approval.Id, ToolApprovalAction.Deny)
        };
        await api.DecideToolAsync(session.ProjectId, session.ChatId, session.ChatId, decision, cancellationToken);
    }

    /// <summary>
    /// A client that takes form elicitations gets the prompt as a form. Otherwise a single-choice
    /// question with plain options is asked as a permission request whose options are the answers, and
    /// anything richer stays for the AI Client window, where it can be answered in full.
    /// </summary>
    private async Task AskPromptAsync(UserPrompt prompt, CancellationToken cancellationToken)
    {
        if (forms is not null)
        {
            var result = await peer.RequestAsync(AcpMethods.Elicit, forms.Request(session.Id, prompt), cancellationToken);
            await api.AnswerPromptAsync(session.ProjectId, session.ChatId, session.ChatId, forms.Response(prompt, result), cancellationToken);
            return;
        }

        if (prompt.Questions is not [{ MultiSelect: false, Options.Count: > 0, PathKind: null, PickerKind: null, Input: null } question])
            return;
        var options = question.Options
            .Select((option, index) => new PermissionOption($"option-{index}",
                option.Recommended ? $"{option.Label} (recommended)" : option.Label, AcpPermissionKind.AllowOnce))
            .Append(new PermissionOption("skip", "Skip the question", AcpPermissionKind.RejectOnce))
            .ToArray();
        var chosen = await AskAsync(new PermissionToolCall($"ask-{prompt.Id}", question.Text, AcpToolKind.Other, AcpToolStatus.Pending),
            options, cancellationToken);
        var response = chosen is { } id && id.StartsWith("option-", StringComparison.Ordinal)
                                         && int.TryParse(id["option-".Length..], out var index) && index < question.Options.Count
            ? new UserPromptResponse(prompt.Id, UserPromptOutcome.Answered, [new UserPromptAnswer(question.Id, [index], null)])
            : new UserPromptResponse(prompt.Id, UserPromptOutcome.Dismissed, []);
        await api.AnswerPromptAsync(session.ProjectId, session.ChatId, session.ChatId, response, cancellationToken);
    }

    /// <summary>The option the client chose, or null when it cancelled the request.</summary>
    private async Task<string?> AskAsync(PermissionToolCall call, IReadOnlyList<PermissionOption> options, CancellationToken cancellationToken)
    {
        var result = await peer.RequestAsync(AcpMethods.RequestPermission,
            new RequestPermissionParams(session.Id, call, options), cancellationToken);
        var answer = result.ValueKind == JsonValueKind.Object ? result.Deserialize<RequestPermissionResult>(AcpJson.Options) : null;
        return answer?.Outcome is { Outcome: "selected", OptionId: { } optionId } ? optionId : null;
    }

    /// <summary>A question that fails is logged; the run still waits for it, and the AI Client window can answer it.</summary>
    private async Task Guard(Task question)
    {
        try
        {
            await question;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is JsonRpcException or HostApiException or HttpRequestException or JsonException)
        {
            await log.WriteLineAsync($"ACP: a question to the client failed: {error.Message}".AsMemory(), CancellationToken.None);
        }
    }

    private SessionNotification Chunk(TextChunk chunk) =>
        new(session.Id, new AgentMessageChunk(chunk.MessageId, new TextContent(chunk.Text)));

    private Task SendAsync(object update, CancellationToken cancellationToken) =>
        SendAsync(new SessionNotification(session.Id, update), cancellationToken);

    private Task SendAsync(SessionNotification notification, CancellationToken cancellationToken) =>
        peer.NotifyAsync(AcpMethods.SessionUpdate, notification, cancellationToken);
}
