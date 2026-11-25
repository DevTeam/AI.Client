namespace AI.Acp.Agent;

using AI.Contracts.Runs;
using Host;
using JsonRpc;
using Protocol;

/// <summary>
/// One <c>session/prompt</c>: submits the message, streams the answer from the Host's run events,
/// and says why the turn stopped.
/// </summary>
internal sealed class PromptTurn(IHostApi api, IJsonRpcPeer peer, AcpSession session, string text)
{
    // The run events stream is the fast path; a turn also looks at /api/runs this often, so a frame
    // the stream coalesced away or a stream that broke cannot leave it waiting.
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly TurnText _answer = new();
    private readonly Guid _messageId = Guid.CreateVersion7();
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
                new SubmitChatMessageRequest(Guid.CreateVersion7(), _messageId, text, ChatSubmitMode.Send, session.ChatId),
                cancellationToken);
            // Frames older than the submission describe the previous turn and must not end this one.
            _submittedRevision = run.Revision;
            // A cancel that came while the message was on its way found nothing to stop.
            if (session.CancelRequested) await api.StopAsync(session.ProjectId, session.ChatId, session.ChatId, cancellationToken);
            _draft = run.DraftContent;
            await ObserveAsync(_draft, cancellationToken);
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

                await ObserveAsync(_draft, cancellationToken);
            }

            await ReconcileAsync(cancellationToken);
            return Outcome(run);
        }
        finally
        {
            // An async iterator cannot be disposed while a read is pending: the read is cancelled
            // and its end awaited first, whatever it ends with.
            await stopEvents.CancelAsync();
            if (next is not null) await next.ContinueWith(_ => { }, TaskScheduler.Default);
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
        catch (Exception error) when (error is HttpRequestException or IOException or HostApiException or System.Text.Json.JsonException)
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

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var transcript = await api.GetTranscriptAsync(session.ProjectId, session.ChatId, cancellationToken);
        var start = transcript.Messages.ToList().FindIndex(message => message.Id == _messageId);
        var answers = start < 0
            ? []
            : transcript.Messages.Skip(start + 1)
                .Where(message => message.Role == "Assistant" && !message.ContentOmitted)
                .Select(message => message.Content);
        foreach (var chunk in _answer.Reconcile(answers)) await SendAsync(chunk, cancellationToken);
    }

    private async Task ObserveAsync(string? draft, CancellationToken cancellationToken)
    {
        foreach (var chunk in _answer.ObserveDraft(draft)) await SendAsync(chunk, cancellationToken);
    }

    private Task SendAsync(TextChunk chunk, CancellationToken cancellationToken) =>
        peer.NotifyAsync(AcpMethods.SessionUpdate,
            new SessionNotification(session.Id, new AgentMessageChunk(chunk.MessageId, new TextContent(chunk.Text))),
            cancellationToken);
}
