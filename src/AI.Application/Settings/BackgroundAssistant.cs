namespace AI.Application.Settings;

using System.Text.Json;
using Application.Chats;
using Application.Notifications;
using Application.Projects;
using Application.Runs;
using Application.Skills;
using Application.Tools;
using Application.Users;
using Contracts.Chats;
using Contracts.Runs;
using Contracts.Settings;
using Contracts.Skills;
using Contracts.Workspace;
using Domain.Users;
using Pure.DI;

/// <summary>Delivers operational observations to the assistant chat and publishes its validated decisions.</summary>
public sealed class BackgroundAssistant(IGlobalSettingsRepository settings, IUserContext users, IUserScope scopes,
    IAppDataChangeSignal changes, IChatService chats, Func<IChatRunDispatcher> dispatcher,
    IConnectionChoice connectionChoice, IClock clock, [Tag("built-in")] ISkillCatalog catalog,
    IAssistantReviewAnswer reviewAnswer) : IBackgroundAssistant
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan ActivityLease = TimeSpan.FromSeconds(30);
    private readonly SkillTrigger? _trigger = catalog.GetById(BackgroundAssistantChatKindPolicy.ReviewSkillId)?.Trigger;
    private readonly Lock _gate = new();
    private readonly Dictionary<UserId, UserState> _states = [];
    private bool _stopping;

    public async Task<BackgroundAssistantStatus> GetAsync(CancellationToken cancellationToken)
    {
        var global = await settings.LoadAsync(cancellationToken);
        if (global.ChatAutomation is { BackgroundAssistant: false }) return new(false, [], _trigger?.IdleSeconds);
        var enabledConnections = global.Connections.Where(item => item.Enabled).Select(item => item.Id).ToHashSet();
        lock (_gate)
        {
            var state = GetState();
            return new(true, state.Suggestions.Values
                .Where(item => item.ConnectionId is not { } id || enabledConnections.Contains(id)).ToArray(), _trigger?.IdleSeconds);
        }
    }

    public void ReportUserActivity(UserActivityReport activity)
    {
        if (_trigger is null) return;
        lock (_gate)
        {
            if (_stopping) return;
            var state = GetState();
            if (!state.Enabled) return;
            var now = clock.UtcNow;
            if (state.Clients.TryGetValue(activity.ClientId, out var previous) && previous.Sequence >= activity.Sequence)
                return;
            foreach (var expired in state.Clients.Where(item => item.Value.ReceivedAt <= now - ActivityLease * 2).Select(item => item.Key).ToArray())
                state.Clients.Remove(expired);
            state.Clients[activity.ClientId] = new ClientActivity(activity.Sequence, activity.Active, now);
            if (LatestActivityExpiry(state) > now) state.InactiveSince = null;
            else state.InactiveSince ??= now;
            StartWorker(state);
            UpdateActivityDeadline(state, now);
        }
    }

    public bool IsUserAvailableForReview()
    {
        lock (_gate)
        {
            var state = GetState();
            return !_stopping && state.Enabled && ActivityAllowsReview(state);
        }
    }

    public AssistantSuggestionSubmission StageSuggestions(ToolRunContext run, IReadOnlyList<AssistantReviewProposal?> suggestions)
    {
        lock (_gate)
        {
            var state = GetState();
            if (_stopping || !state.Enabled || run.Kind != BackgroundAssistantChatKindPolicy.AssistantKind
                || state.Publication is not { } review || review.ProjectId != run.ProjectId
                || review.ChatId != run.ChatId || run.ChatId != run.BranchId || review.Token.IsCancellationRequested)
                return new(false, 0, [new(null, null, "There is no active assistant review for this run.")]);
            if (suggestions.Count > review.Batch.Length)
                return new(false, 0, [new(null, null, "Submit at most one suggestion per observation in the current review.")]);

            var accepted = new List<AssistantReviewProposal>();
            var issues = new List<AssistantSuggestionIssue>();
            var seen = new HashSet<Guid>();
            for (var index = 0; index < suggestions.Count; index++)
            {
                var proposal = AssistantReviewAnswer.Normalize(suggestions[index]);
                var id = suggestions[index]?.ObservationId;
                var (key, observation) = review.Batch.FirstOrDefault(item => item.Value.Id == id);
                string? reason = null;
                if (observation is null) reason = "Use an observation ID from the current review.";
                else if (state.Latest.GetValueOrDefault(key) != observation.Id) reason = "This observation has changed. Omit it from the submission.";
                else if (!seen.Add(observation.Id)) reason = "Submit only one suggestion for this observation.";
                else if (proposal is null) reason = "Provide a nonempty title and message.";
                else if (ToSuggestion(observation, proposal) is null) reason = "The requested action is unavailable for this observation.";
                if (reason is not null) issues.Add(new(index, id, reason));
                else accepted.Add(proposal!);
            }
            if (issues.Count > 0) return new(false, 0, issues);

            review.Suggestions = accepted;
            return new(true, accepted.Count, []);
        }
    }

    private static DateTimeOffset? LatestActivityExpiry(UserState state) =>
        state.Clients.Values.Where(client => client.Active)
            .Select(client => (DateTimeOffset?)client.ReceivedAt + ActivityLease).Max();

    private bool ActivityAllowsReview(UserState state) =>
        _trigger is null || LatestActivityExpiry(state) > clock.UtcNow;

    private void UpdateActivityDeadline(UserState state, DateTimeOffset now)
    {
        if (_trigger is not { CancelWhenInactive: true } || state.Cancellation is not { IsCancellationRequested: false } cancellation) return;
        var inactiveAt = state.InactiveSince ?? LatestActivityExpiry(state) ?? now;
        var deadline = inactiveAt.AddSeconds(_trigger.InactivityGraceSeconds);
        if (deadline > now)
            cancellation.CancelAfter(deadline - now);
        else
            _ = cancellation.CancelAsync();
    }

    public long Observe()
    {
        lock (_gate)
        {
            var state = GetState();
            return state.Enabled && !_stopping ? state.Generation : 0;
        }
    }

    public void Record(ConnectionSettings connection, long observation, Guid projectId, Guid chatId, HttpRequestException? failure)
    {
        var key = $"connection:{connection.Id:D}";
        bool cleared;
        lock (_gate)
        {
            var state = GetState();
            if (_stopping || !state.Enabled || observation != state.Generation) return;
            if (failure is null)
            {
                cleared = Remove(state, key);
                state.Failures.Remove(connection.Id);
            }
            else
            {
                if (!state.Failures.TryGetValue(connection.Id, out var series))
                    state.Failures[connection.Id] = series = new FailureSeries();
                series.Chats.Add(chatId);
                var signal = new Observation(Guid.NewGuid(), "connectionFailure", connection.Name, projectId,
                    ConnectionId: connection.Id, Status: failure.StatusCode?.ToString() ?? failure.HttpRequestError.ToString(),
                    Attempts: ++series.Attempts, AffectedChats: series.Chats.Count);
                Publish(state, key, signal);
                return;
            }
        }
        if (cleared) changes.Notify();
    }

    public void ObserveRun(ChatRunSnapshot? previous, ChatRunSnapshot current, ChatDetails? chat)
    {
        if (!current.ShowInMainRuns || chat?.ArchivedAt is not null
            || current.Status == previous?.Status && current.PendingPrompt?.Id == previous?.PendingPrompt?.Id) return;
        var key = $"run:{current.ChatId:D}:{current.BranchId:D}";
        var terminal = current.Status is ChatRunStatus.Completed or ChatRunStatus.Failed or ChatRunStatus.Interrupted or ChatRunStatus.Paused;
        var evidence = terminal || current.PendingPrompt is not null ? ReadWorkEvidence(chat, current) : null;
        // An expired or answered live question removes its card. Terminal state is reviewed once
        // the run has recorded what happened after the question.
        bool cleared;
        lock (_gate)
        {
            var state = GetState();
            if (_stopping || !state.Enabled) return;
            cleared = Remove(state, key);
            if (current.Status is ChatRunStatus.Interrupted or ChatRunStatus.Failed
                || evidence is { Plan: not null } or { Question: not null } or { ChangedPaths.Length: > 0 })
                Publish(state, key, new Observation(Guid.NewGuid(), "runStatus", chat?.Title ?? "Chat",
                    current.ProjectId, current.ChatId, current.BranchId,
                    Status: current.Status.ToString(), Reason: current.Interruption?.Cause.ToString() ?? current.FailureCode.ToString(),
                    Tool: current.Interruption?.ToolName,
                    CanResume: current.RecoveryActions?.Contains(RunRecoveryAction.Resume) == true, Evidence: evidence,
                    BranchName: chat?.Branches?.FirstOrDefault(branch => branch.Id == current.BranchId)?.Title));
        }
        if (cleared) changes.Notify();
    }

    private static WorkEvidence ReadWorkEvidence(ChatDetails? chat, ChatRunSnapshot run)
    {
        var head = run.HeadMessageId;
        QuestionEvidence? question = run.PendingPrompt is { } pending
            ? new QuestionEvidence(pending.Id, "pending",
                pending.Questions.Select(item => new QuestionItem(item.Text, Answered: false, Assumed: false)).ToArray())
            : null;
        PlanEvidence? planEvidence = null;
        var paths = new List<string>();
        AddChangedPaths(paths, run.WorkspaceChanges);
        var messages = chat?.Messages.ToDictionary(message => message.Id) ?? [];
        var foundPlan = false;
        var foundReply = question is not null;
        var inLatestTurn = true;
        while (head is { } id && messages.TryGetValue(id, out var message))
        {
            if (inLatestTurn)
            {
                AddChangedPaths(paths, message.WorkspaceChanges);
                if (!foundReply && message.UserAnswer is { } reply)
                {
                    foundReply = true;
                    question = new QuestionEvidence(id, reply.Outcome, reply.Answers
                        .Select(item => new QuestionItem(item.Question, !string.IsNullOrWhiteSpace(item.Answer), item.Assumed)).ToArray());
                }
            }
            else if (paths.Count == 0)
                AddChangedPaths(paths, message.WorkspaceChanges);
            if (!foundPlan && message.Plan is { } plan)
            {
                foundPlan = true;
                var steps = plan.Steps.Select(step => new PlanItem(step.Title, step.Status.ToString())).ToArray();
                var criteria = (plan.Criteria ?? []).Select(criterion => new PlanItem(criterion.Text, criterion.Status.ToString())).ToArray();
                planEvidence = new PlanEvidence(plan.Title, steps, criteria);
            }
            if (message.StartsTurn) inLatestTurn = false;
            if (!inLatestTurn && foundPlan && paths.Count > 0) break;
            head = message.ParentId;
        }
        return new WorkEvidence(planEvidence, question, paths.Distinct().Take(8).ToArray(), run.HeadMessageId,
            run.HeadMessageId is { } leaf ? messages.GetValueOrDefault(leaf)?.CreatedAt : null);
    }

    private static void AddChangedPaths(List<string> paths, WorkspaceChangeSet? changes)
    {
        if (changes is null) return;
        paths.AddRange(changes.Files.Take(32).Select(file => file.Path).Where(Path.IsPathFullyQualified));
    }

    public void SettingsChanged(bool enabled)
    {
        lock (_gate)
        {
            var state = GetState();
            if (state.Enabled == enabled) return;
            state.Enabled = enabled;
            state.Generation++;
            state.Pending.Clear();
            state.Latest.Clear();
            state.Suggestions.Clear();
            state.Failures.Clear();
            if (!enabled)
            {
                state.Clients.Clear();
                if (state.Cancellation is { } cancellation) _ = cancellation.CancelAsync();
            }
        }
        changes.Notify();
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task[] running;
        lock (_gate)
        {
            _stopping = true;
            foreach (var state in _states.Values)
                if (state.Cancellation is { } cancellation) _ = cancellation.CancelAsync();
            running = _states.Values.Select(state => state.Worker).OfType<Task>().ToArray();
        }
        await Task.WhenAll(running).WaitAsync(cancellationToken);
    }

    private void Publish(UserState state, string key, Observation signal)
    {
        state.Latest[key] = signal.Id;
        state.Pending[key] = signal;
        StartWorker(state);
    }

    private void StartWorker(UserState state)
    {
        if (_stopping || !state.Enabled || state.Worker is not null || state.Pending.Count == 0 || !ActivityAllowsReview(state)) return;
        var user = users.Current;
        var cancellation = new CancellationTokenSource();
        state.Cancellation = cancellation;
        var generation = state.Generation;
        state.Worker = Task.Run(() => WorkAsync(user, state, generation, cancellation), CancellationToken.None);
        UpdateActivityDeadline(state, clock.UtcNow);
    }

    private async Task WorkAsync(UserId user, UserState state, long generation, CancellationTokenSource cancellation)
    {
        using var scope = scopes.Enter(user);
        var token = cancellation.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                // Connection and run completion commonly report the same incident in one burst.
                await Task.Delay(TimeSpan.FromMilliseconds(750), token);
                KeyValuePair<string, Observation>[] batch;
                Guid[] failingConnections;
                lock (_gate)
                {
                    if (!ActivityAllowsReview(state)) return;
                    batch = state.Pending.Take(16).ToArray();
                    if (batch.Length == 0) return;
                    foreach (var item in batch) state.Pending.Remove(item.Key);
                    failingConnections = state.Failures.Keys.ToArray();
                }
                try
                {
                    if (!await ReviewAsync(state, batch, failingConnections, token))
                    {
                        RestoreBatch(state, generation, batch);
                        return;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    RestoreBatch(state, generation, batch);
                    throw;
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or
                    InvalidOperationException or HttpRequestException or ArgumentException or JsonException or Domain.Common.DomainException)
                {
                    // The next observation can start a fresh review if this connection or project disappeared.
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lock (_gate)
            {
                state.Cancellation = null;
                state.Worker = null;
                cancellation.Dispose();
                StartWorker(state);
            }
        }
    }

    private void RestoreBatch(UserState state, long generation, KeyValuePair<string, Observation>[] batch)
    {
        lock (_gate)
        {
            if (_stopping || !state.Enabled || generation != state.Generation) return;
            foreach (var (key, signal) in batch)
                if (state.Latest.GetValueOrDefault(key) == signal.Id)
                    state.Pending.TryAdd(key, signal);
        }
    }

    // False means that the activity condition changed before this batch could be submitted.
    private async Task<bool> ReviewAsync(UserState state, KeyValuePair<string, Observation>[] batch,
        IReadOnlyCollection<Guid> failingConnections, CancellationToken token)
    {
        var global = await settings.LoadAsync(token);
        if (global.ChatAutomation is { BackgroundAssistant: false }) return true;
        lock (_gate) batch = batch.Where(item => state.Latest.GetValueOrDefault(item.Key) == item.Value.Id).ToArray();
        if (batch.Length == 0) return true;
        var eligible = global.Connections.Where(connection => !failingConnections.Contains(connection.Id)).ToArray();
        var connection = connectionChoice.Choose(eligible) ?? connectionChoice.Choose(global.Connections);
        if (connection is null) return true;

        var runs = dispatcher();
        var chat = state.Chat;
        if (chat is not null)
            chat = await chats.GetHeaderAsync(chat.ProjectId, chat.Id, token);
        if (chat is null)
        {
            chat = await chats.CreateAsync(batch[0].Value.ProjectId, new CreateChatRequest("Background assistant",
                connection.Id, Kind: BackgroundAssistantChatKindPolicy.AssistantKind.Value), token);
        }
        else if (chat.ConnectionId != connection.Id)
        {
            chat = await chats.UpdateEndpointAsync(chat.ProjectId, chat.Id, new UpdateChatEndpointRequest(connection.Id, chat.Revision), token)
                ?? throw new InvalidOperationException("The assistant connection changed during review.");
        }
        state.Chat = chat;
        var existingRun = (await runs.GetSnapshotAsync(token)).FirstOrDefault(run => run.ChatId == chat.Id);
        if (existingRun is { Queue.Count: > 0 })
            await runs.ClearAllAsync(chat.ProjectId, chat.Id, chat.Id, token);

        var message = JsonSerializer.Serialize(new { observations = batch.Select(item => item.Value) }, Json);
        if (!IsUserAvailableForReview()) return false;
        var messageId = Guid.NewGuid();
        var publication = new ReviewPublication(chat.ProjectId, chat.Id, batch, token);
        lock (_gate) state.Publication = publication;
        try
        {
            await runs.SubmitAsync(chat.ProjectId, chat.Id,
                new SubmitChatMessageRequest(Guid.NewGuid(), messageId, message), token);
            await foreach (var frame in runs.SubscribeAsync(token))
            {
                var run = frame.FirstOrDefault(item => item.ChatId == chat.Id);
                if (run is null) continue;
                if (run.Status == ChatRunStatus.Completed && run.HeadMessageId is { } head)
                {
                    if (run.Queue.Any(item => item.Id == messageId)) continue;
                    IReadOnlyList<AssistantReviewProposal?>? suggestions;
                    lock (_gate) suggestions = publication.Suggestions;
                    if (suggestions is null)
                    {
                        var transcript = await chats.GetTranscriptAsync(chat.ProjectId, chat.Id, token);
                        var answer = transcript?.Messages.FirstOrDefault(item => item.Id == head && item.Role == "Assistant");
                        if (answer is not null) suggestions = reviewAnswer.Read(answer.Content)?.Suggestions;
                    }
                    if (suggestions is not null) ApplyReview(state, batch, suggestions, token);
                    token.ThrowIfCancellationRequested();
                    return true;
                }
                if (run.Status is ChatRunStatus.Failed or ChatRunStatus.Paused or ChatRunStatus.Interrupted)
                {
                    token.ThrowIfCancellationRequested();
                    return true;
                }
            }
        }
        finally
        {
            lock (_gate) state.Publication = null;
            if (token.IsCancellationRequested)
                await runs.StopAsync(chat.ProjectId, chat.Id, chat.Id, CancellationToken.None);
        }
        return true;
    }

    private void ApplyReview(UserState state, KeyValuePair<string, Observation>[] batch,
        IReadOnlyList<AssistantReviewProposal?> suggestions, CancellationToken token)
    {
        bool changed = false;
        lock (_gate)
        {
            if (token.IsCancellationRequested || !state.Enabled) return;
            foreach (var (key, signal) in batch)
            {
                if (state.Latest.GetValueOrDefault(key) != signal.Id) continue;
                var proposed = suggestions.FirstOrDefault(item => item?.ObservationId == signal.Id);
                if (proposed is not null && ToSuggestion(signal, proposed) is { } suggestion)
                {
                    state.Suggestions[key] = suggestion;
                    changed = true;
                }
                else
                    changed |= state.Suggestions.Remove(key);
            }
        }
        if (changed) changes.Notify();
    }

    private static AssistantSuggestion? ToSuggestion(Observation signal, AssistantReviewProposal proposed)
    {
        var action = proposed.Action switch
        {
            "none" => AssistantSuggestionAction.None,
            "openChat" when signal.ChatId is not null => AssistantSuggestionAction.OpenChat,
            "openQuestion" when signal.Evidence?.Question?.State == "pending" => AssistantSuggestionAction.OpenQuestion,
            "resume" when signal.CanResume => AssistantSuggestionAction.Resume,
            "openConnection" when signal.ConnectionId is not null => AssistantSuggestionAction.OpenConnection,
            _ => (AssistantSuggestionAction?)null
        };
        return action is { } valid ? new AssistantSuggestion(signal.Id, proposed.Title!, proposed.Message!,
            valid, signal.ProjectId, signal.ChatId, signal.BranchId, signal.ConnectionId,
            signal.Evidence?.Question?.Id ?? signal.Evidence?.HeadMessageId,
            signal.Evidence?.Question is { State: "pending" } question ? question.Id : null) : null;
    }

    private static bool Remove(UserState state, string key)
    {
        state.Pending.Remove(key);
        state.Latest.Remove(key);
        return state.Suggestions.Remove(key);
    }

    private UserState GetState()
    {
        var user = users.Current;
        if (!_states.TryGetValue(user, out var state)) _states[user] = state = new UserState();
        return state;
    }

    private sealed class UserState
    {
        public bool Enabled { get; set; } = true;
        public long Generation { get; set; } = 1;
        public Dictionary<string, Observation> Pending { get; } = [];
        public Dictionary<string, Guid> Latest { get; } = [];
        public Dictionary<string, AssistantSuggestion> Suggestions { get; } = [];
        public Dictionary<Guid, FailureSeries> Failures { get; } = [];
        public Dictionary<Guid, ClientActivity> Clients { get; } = [];
        public DateTimeOffset? InactiveSince { get; set; }
        public Task? Worker { get; set; }
        public CancellationTokenSource? Cancellation { get; set; }
        public ChatDetails? Chat { get; set; }
        public ReviewPublication? Publication { get; set; }
    }

    private sealed class ReviewPublication(Guid projectId, Guid chatId,
        KeyValuePair<string, Observation>[] batch, CancellationToken token)
    {
        public Guid ProjectId { get; } = projectId;
        public Guid ChatId { get; } = chatId;
        public KeyValuePair<string, Observation>[] Batch { get; } = batch;
        public CancellationToken Token { get; } = token;
        public IReadOnlyList<AssistantReviewProposal>? Suggestions { get; set; }
    }

    private sealed record ClientActivity(long Sequence, bool Active, DateTimeOffset ReceivedAt);

    private sealed class FailureSeries
    {
        public int Attempts { get; set; }
        public HashSet<Guid> Chats { get; } = [];
    }

    private sealed record Observation(Guid Id, string Type, string Name, Guid ProjectId,
        Guid? ChatId = null, Guid? BranchId = null, Guid? ConnectionId = null, string? Status = null,
        string? Reason = null, string? Tool = null, bool CanResume = false, int Attempts = 0, int AffectedChats = 0,
        WorkEvidence? Evidence = null, string? BranchName = null);

    private sealed record WorkEvidence(PlanEvidence? Plan, QuestionEvidence? Question, string[] ChangedPaths,
        Guid? HeadMessageId, DateTimeOffset? LastActivityAt);

    private sealed record QuestionEvidence(Guid Id, string State, QuestionItem[] Items);
    private sealed record QuestionItem(string Text, bool Answered, bool Assumed);

    private sealed record PlanEvidence(string? Title, PlanItem[] Steps, PlanItem[] Criteria);
    private sealed record PlanItem(string Text, string Status);
}
