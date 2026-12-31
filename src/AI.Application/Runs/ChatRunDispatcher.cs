// ReSharper disable UseCollectionExpression
namespace AI.Application.Runs;

using Chat;
using Tools;
using Tools.Commands;
using Chats;
using Projects;
using Settings;
using Contracts.Chats;
using Contracts.Runs;
using Contracts.Projects;
using Contracts.Settings;
using Contracts.Skills;
using Contracts.Workspace;
using Workspace;
using AI.Application.Resources;
using AI.Application.Memory;
using AI.Application.Instructions;
using AI.Application.Skills;
using AI.Application.Usage;
using Contracts.Usage;
using Domain.Runs;
using Domain.Chats;
using AI.Application.Schedules;
using AI.Application.Users;
using AI.Application.Agents;
using Domain.Users;
using System.Collections.Concurrent;
using System.Threading.Channels;

public sealed class ChatRunDispatcher(
    IChatRunRepository repository, IBrowserSessions browsers, IChatService chats, IChatMutations chatMutations, IProjectService projects,
    IGlobalSettingsRepository settings, IGlobalSettingsService globalSettings, IAgentHarness agent,
    IGlobalSecretStore secretStore, IClock clock, IIdGenerator ids, IChatSynchronization synchronization,
    IWorkspaceChangeTracker workspace, IToolPolicyResolver policies,
    IChatContextBuilder contextBuilder, IChatBranchIds branchIds, IResourceService resources, IReviewService reviews,
    IResourceModelProjection resourceProjection, IMemoryService memory, IProjectInstructionsService projectInstructions,
    ISkillRunner skillRunner, ISkillCatalog skillCatalog, IChatReplySuggestions replySuggestions,
    IToolAutoApprover autoApprover, ITokenUsageMeter usageMeter, ITokenUsageAggregator usageAggregator,
    IHistoryCheckpointService historyCheckpoints, IConnectionChoice connectionChoice,
    Func<IChatKindPolicyRegistry> kindPolicies, IModelMessageHeader headers, ITeamStatusBrief teamStatus,
    ITeamAssignmentPolicy assignments, ITeamCompletionPolicy completionPolicy,
    IChatTemporaryDirectory temporaryDirectory, IChatBranchSettingsResolver branchSettings,
    IChatScheduleStore scheduleStore, ICommandRuleService commandRules, IUserContext users, IUserScope userScope,
    IChatRunSnapshotProjector snapshots, IChatRunRecovery recovery, IBackgroundAssistant assistant)
    : IChatRunDispatcher, IUserPromptBroker, IAsyncDisposable
{
    private const int RecentMessageCapacity = 8;
    /// <summary>
    /// How often a waiting confirmation re-reads the standing policy. Human-scale waiting, so the
    /// cost is negligible and it catches a grant made anywhere — the card, the settings screen, or
    /// a tool — without every writer having to know that a prompt is open.
    /// </summary>
    private static readonly TimeSpan PolicyRecheck = TimeSpan.FromSeconds(2);

    private readonly ConcurrentDictionary<RunKey, Runtime> _runtimes = new();
    private readonly Dictionary<(UserId User, Guid ProjectId, Guid ChatId, Guid? BranchId), Task<SkillRunRecord>> _titleTasks = [];
    private readonly Lock _titleTasksGate = new();
    private readonly ConcurrentDictionary<Guid, Subscriber> _subscribers = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _publicationLock = new();
    private readonly ConcurrentDictionary<Guid, byte> _maintenance = new();
    private readonly ConcurrentDictionary<Guid, byte> _deletingProjects = new();
    private readonly Lock _updateGate = new();
    private volatile bool _updating;

    public bool TryEnterUpdateMaintenance()
    {
        lock (_updateGate)
        lock (_titleTasksGate)
        {
            if (_runtimes.Values.Any(runtime => runtime.Worker is { IsCompleted: false }
                    || runtime.Snapshot.Status == ChatRunStatus.Generating
                    || runtime.Snapshot.PendingApproval is not null || runtime.Snapshot.PendingPrompt is not null)
                || _titleTasks.Values.Any(task => !task.IsCompleted)) return false;
            _updating = true;
            return true;
        }
    }

    public void LeaveUpdateMaintenance()
    {
        lock (_updateGate) _updating = false;
        foreach (var runtime in _runtimes.Values) StartWorker(runtime);
    }

    public async Task WarmUpAsync(CancellationToken cancellationToken)
    {
        await foreach (var (state, chat) in recovery.RecoverAsync(cancellationToken))
        {
            var runtime = new Runtime(state, users.Current, snapshots.Create(state, chat));
            if (_runtimes.TryAdd(new RunKey(state.ProjectId, state.ChatId, state.BranchId), runtime)
                && runtime.Snapshot.Status is ChatRunStatus.Interrupted or ChatRunStatus.Completed or ChatRunStatus.Paused or ChatRunStatus.Failed)
                assistant.ObserveRun(null, runtime.Snapshot, chat);
        }

        // The recovered runs become visible the moment recovery is done: the Host may already be
        // serving the UI, whose first snapshot is taken as it connects. Without this the runs this
        // method just restored stayed invisible to a client that subscribed while it was running,
        // until some other change happened to publish them. Recovery is not atomic — a client that
        // connects mid-way still sees a prefix of the list — and a failure publishes nothing, so a
        // half-recovered set is never advertised as the whole truth.
        Publish();
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync(CancellationToken.None);
        _shutdown.Dispose();
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken)
    {
        await _shutdown.CancelAsync();
        Task[] titleTasks;
        lock (_titleTasksGate) titleTasks = _titleTasks.Values.Select(task => (Task)task).ToArray();
        await Task.WhenAll(_runtimes.Values.Select(runtime => runtime.Worker ?? Task.CompletedTask).Concat(titleTasks))
            .WaitAsync(cancellationToken);
        foreach (var subscriber in _subscribers.Values) subscriber.Channel.Writer.TryComplete();
    }

    public Task<IReadOnlyList<ChatRunSnapshot>> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<ChatRunSnapshot>>(Snapshots(users.Current));
    }

    public async IAsyncEnumerable<IReadOnlyList<ChatRunSnapshot>> SubscribeAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var id = ids.Create();
        var channel = Channel.CreateBounded<IReadOnlyList<ChatRunSnapshot>>(new BoundedChannelOptions(1)
        { FullMode = BoundedChannelFullMode.DropOldest });
        var user = users.Current;
        _subscribers[id] = new Subscriber(user, channel);
        try
        {
            lock (_publicationLock) channel.Writer.TryWrite(Snapshots(user));
            await foreach (var snapshot in channel.Reader.ReadAllAsync(cancellationToken)) yield return snapshot;
        }
        finally { _subscribers.TryRemove(id, out _); }
    }

    public Task<ChatRunSnapshot> SubmitAsync(Guid projectId, Guid chatId, SubmitChatMessageRequest request,
        CancellationToken cancellationToken) => SubmitCoreAsync(projectId, chatId, request, true, cancellationToken);

    public Task<ChatRunSnapshot> SubmitUnattendedAsync(Guid projectId, Guid chatId, SubmitChatMessageRequest request,
        CancellationToken cancellationToken) => SubmitCoreAsync(projectId, chatId, request, false, cancellationToken);

    public Task<ChatRunSnapshot> SubmitFromRunAsync(Guid projectId, Guid chatId, SubmitChatMessageRequest request,
        ChatMessageSender sender, CancellationToken cancellationToken) =>
        SubmitCoreAsync(projectId, chatId, request, true, cancellationToken, sender);

    private async Task<ChatRunSnapshot> SubmitCoreAsync(Guid projectId, Guid chatId, SubmitChatMessageRequest request,
        bool interactive, CancellationToken cancellationToken, ChatMessageSender? sender = null)
    {
        if (_updating) throw new InvalidOperationException("The application is restarting to install an update. Try again after it reconnects.");
        _shutdown.Token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Content) && request.Resources is not { Count: > 0 })
            throw new ArgumentException("A message needs text or a resource reference.");
        if (request.OperationId == Guid.Empty || request.MessageId == Guid.Empty || !Enum.IsDefined(request.Mode))
            throw new ArgumentException("Valid operation, message and submission mode are required.");
        if (request.BranchSettings is not null && request.Mode != ChatSubmitMode.Fork)
            throw new ArgumentException("Initial branch settings are only available for a fork.");
        if (request.BranchSettings?.ApprovalMode is { } initialMode && !Enum.IsDefined(initialMode))
            throw new ArgumentException("Unknown initial branch approval mode.");
        // Interrupting has to finish before the queue is rewritten: the worker commits the
        // truncated answer and releases the active command on its way out, and rewriting the
        // queue underneath it would race both.
        if (request.Mode is ChatSubmitMode.SendNow or ChatSubmitMode.Replace)
            await InterruptBranchAsync(projectId, chatId, request.BranchId ?? chatId, request.OperationId, cancellationToken);
        // A person's message sent while Stop is still unwinding belongs after the stop, not in the
        // turn being stopped: the stop is let finish first.
        if (request.Mode == ChatSubmitMode.Send && sender is null)
            await AwaitStopAsync(projectId, chatId, request.BranchId ?? chatId, cancellationToken);
        using var lease = await synchronization.EnterAsync(chatId, cancellationToken);
        if (_maintenance.ContainsKey(chatId) || _deletingProjects.ContainsKey(projectId)) throw new InvalidOperationException("Chat is being changed.");
        _ = await projects.GetAsync(projectId, cancellationToken) ?? throw new InvalidOperationException("Project not found.");
        var chat = await chats.GetAsync(projectId, chatId, cancellationToken) ?? throw new InvalidOperationException("Chat not found.");
        _ = kindPolicies().Resolve(new ChatKind(chat.Kind));
        var branchId = request.Mode == ChatSubmitMode.Fork ? request.MessageId : request.BranchId ?? chat.Id;
        var sourceBranchId = request.BranchId ?? chat.Id;
        var sourceBranch = chat.Branches?.SingleOrDefault(branch => branch.Id == sourceBranchId)
            ?? throw new ArgumentException("Branch does not exist.");
        var runtime = await GetRuntimeAsync(projectId, chatId, branchId, chat, cancellationToken);
        // An id repeated with the same message is a retry and changes nothing; repeated with another
        // message it is a model reusing a made-up id, and returning the old result as if the new
        // message had been accepted would lose it without a word.
        var known = (chat.Messages.SingleOrDefault(message => message.Id == request.MessageId)?.Content
            ?? runtime.State.Queue.SingleOrDefault(item => item.Id == request.MessageId)?.Content)?.Trim();
        if (runtime.State.Operations.Contains(request.OperationId))
        {
            if (known is not null && known != request.Content.Trim())
                throw new ArgumentException("This operationId was already used for a different message. Use a fresh random UUID for every new message.");
            return runtime.Snapshot;
        }
        if (known is not null)
            throw new ArgumentException("This message id is already used in the chat. Use a fresh random UUID for every new message.");
        if (request.BranchSettings?.ConnectionId is { } requestedConnection)
        {
            var available = (await settings.LoadAsync(cancellationToken)).Connections;
            if (available.All(connection => connection.Id != requestedConnection || !connection.Enabled))
                throw new ArgumentException("Initial branch connection must name an enabled connection.");
        }
        var validatedResources = await resources.ValidateForChatAsync(projectId, chatId, request.Resources, cancellationToken);
        // The branch of an aside moves under it by design — a running turn is what it is meant for —
        // so neither the revision nor a parent applies to it.
        if (request.Mode == ChatSubmitMode.Aside)
            return await SubmitAsideAsync(runtime, chat, sourceBranch, request.OperationId, new QueuedRunMessage(
                request.MessageId, request.Content.Trim(), clock.UtcNow,
                Resources: ResourceReferences.ToDomain(validatedResources), Interactive: interactive,
                IsAside: true, Sender: sender), cancellationToken);
        if (request.ExpectedBranchRevision is { } branchRevision && branchRevision != sourceBranch.Revision
            && request.Mode != ChatSubmitMode.Replace)
            throw new InvalidOperationException("The branch changed. Reload it before submitting.");
        if (request.ParentMessageId is { } parent && chat.Messages.All(message => message.Id != parent))
            throw new ArgumentException("Parent message does not exist.");
        // Refused here, where the caller can still choose another name, rather than when the worker
        // makes the branch and nobody is left to correct it.
        ChatBranchMember? reservedMember = null;
        if (request is { Mode: ChatSubmitMode.Fork, BranchMember: { } newMember })
        {
            if (string.IsNullOrWhiteSpace(newMember.Name) || string.IsNullOrWhiteSpace(newMember.Role)
                || newMember.Name.Trim().Length > 32 || newMember.Role.Trim().Length > 48)
                throw new ArgumentException("A teammate needs a name of up to 32 characters and a role of up to 48.");
            if (chat.Branches?.Any(branch => string.Equals(branch.Member?.Name, newMember.Name.Trim(),
                    StringComparison.OrdinalIgnoreCase)) == true
                // A fork submitted a moment ago has no branch yet, only its queued command.
                || _runtimes.Values.Where(item => item.State.ChatId == chatId).SelectMany(item => item.State.Queue)
                    .Any(item => string.Equals(item.BranchMember?.Name, newMember.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"The team already has a teammate named '{newMember.Name.Trim()}'.");
            // The colour is chosen here, while the accepted team is still in one order, and not when
            // the branch is written: every fork has a run of its own, so the writes reach the chat in
            // whatever order those runs commit and a colour derived from them would swap swatches
            // between identical teams. The queued commands count as teammates already accepted.
            var taken = (chat.Branches ?? []).Select(branch => branch.Member?.Color).OfType<string>()
                .Concat(_runtimes.Values.Where(item => item.State.ChatId == chatId).SelectMany(item => item.State.Queue)
                    .Select(item => item.BranchMember?.Color).OfType<string>())
                .ToArray();
            reservedMember = new ChatBranchMember(newMember.Name.Trim(), newMember.Role.Trim(), ChatBranchMember.Next(taken));
        }
        if (request.Mode != ChatSubmitMode.Fork && chat.Branches?.All(branch => branch.Id != branchId) == true
            && runtime.State.Queue.Count == 0 && branchId != request.MessageId)
            throw new ArgumentException("Branch does not exist.");
        if (request.Mode is ChatSubmitMode.SendNow or ChatSubmitMode.Replace && runtime.State.Status == RunStatus.Generating)
            throw new InvalidOperationException("The branch started generating again. Send the message once more.");
        Guid? replaceId = null;
        var parentId = request.ParentMessageId;
        var parentMode = request.ParentMode switch
        {
            Contracts.Runs.MessageParentMode.Root => Domain.Runs.MessageParentMode.Root,
            Contracts.Runs.MessageParentMode.Explicit => Domain.Runs.MessageParentMode.Explicit,
            _ => Domain.Runs.MessageParentMode.BranchHead
        };
        if (request.Mode == ChatSubmitMode.Replace)
        {
            var source = chat.Messages.SingleOrDefault(message => message.Id == request.ReplaceSourceId)
                ?? throw new ArgumentException("Replacement message does not exist.");
            if (!IsAncestor(chat, sourceBranch.HeadMessageId, source.Id))
                throw new ArgumentException("Replacement message does not belong to the selected branch.");
            replaceId = source.Id;
            parentId = source.ParentId;
            parentMode = parentId is null ? Domain.Runs.MessageParentMode.Root : Domain.Runs.MessageParentMode.Explicit;
        }
        else if (request.Mode == ChatSubmitMode.Fork)
        {
            if (parentMode == Domain.Runs.MessageParentMode.Root)
            {
                parentId = null;
            }
            else
            {
                parentMode = Domain.Runs.MessageParentMode.Explicit;
                parentId ??= sourceBranch.HeadMessageId;
                if (parentId is null || !IsAncestor(chat, sourceBranch.HeadMessageId, parentId.Value))
                    throw new ArgumentException("Fork parent does not belong to the selected branch.");
            }
        }
        else if (parentMode != Domain.Runs.MessageParentMode.BranchHead)
        {
            // Only a Fork or a Replace chooses where its message attaches. Everything else joins the
            // head of the branch when it runs, so an explicit parent supplied here — an old branch
            // head named by a report, for instance — would already be stale by then and the domain
            // would refuse it after it had been queued, leaving the branch stuck on a failed command.
            // A parent still naming the current head is accepted as it always meant the head.
            if (parentMode != Domain.Runs.MessageParentMode.Explicit || parentId != sourceBranch.HeadMessageId)
                throw new ArgumentException("Only a fork or a replacement takes a parent message; an ordinary message joins the branch head.", nameof(request));
            parentMode = Domain.Runs.MessageParentMode.BranchHead;
            parentId = null;
        }
        var before = Clone(runtime.State);
        // Replacement abandons the selected branch from the source message onward. Keeping a
        // committed command or prepared rows from that abandoned tail would either resume the old
        // answer first or later execute messages against a context that no longer exists.
        if (request.Mode == ChatSubmitMode.Replace) runtime.State.Clear();
        // Sent while a turn is generating, a message is for that turn: it reads it at its next step,
        // and only if it ends first does the message run as a turn of its own.
        var generating = runtime.State.Status == RunStatus.Generating;
        var joinsTurn = request.Mode == ChatSubmitMode.Send && (sender is not null || generating);
        runtime.State.Enqueue(request.OperationId, new QueuedRunMessage(request.MessageId, request.Content.Trim(), clock.UtcNow,
            parentMode, parentId, replaceId, request.Mode == ChatSubmitMode.Fork ? sourceBranchId : null,
            sourceBranch.Revision, Resources: ResourceReferences.ToDomain(validatedResources), Interactive: interactive,
            Sender: sender, BranchTitle: request.Mode == ChatSubmitMode.Fork ? request.BranchTitle : null,
            BranchMember: reservedMember,
            BranchSettings: BranchSettingsMapping.ToDomain(request.BranchSettings),
            // A teammate's report or question waits for no one: a lead busy with a turn reads it
            // there, instead of polling for it and then spending a whole turn on it afterwards.
            JoinsTurn: joinsTurn));
        if (joinsTurn && sender is null)
        {
            // Ahead of what was queued for later: a turn that ends before reading the message
            // leaves it as the very next turn, not as one more behind the queue.
            var position = runtime.State.Queue.TakeWhile(item => item.Stage == QueuedRunStage.UserCommitted
                || item.IsAside || item.JoinsTurn).Count();
            runtime.State.Move(request.MessageId, position);
        }
        if (joinsTurn && generating) await runtime.JoinSignal.CancelAsync();
        if (request.Mode == ChatSubmitMode.Queue)
        {
            // Queued for later, the message waits behind the turn in flight without disturbing it.
            // With nothing running it holds the branch instead, so several messages can be written
            // before any of them runs; Resume or a sent message lets them go.
            // A worker still unwinding after its last turn counts as nothing running; one with more
            // queued work does not, and pausing it would hold that work too.
            if (runtime.State.Status is RunStatus.Idle or RunStatus.Completed
                && runtime.State.Queue.All(item => item.Id == request.MessageId || item.IsAside))
                runtime.State.Pause();
        }
        else if (request.Mode == ChatSubmitMode.SendNow)
        {
            // The interrupted command is abandoned, not kept for a retry: the user answered the
            // question of what to do with it by typing something else and asking for it now.
            runtime.ResumeRequested = false;
            runtime.State.DropCommitted();
            runtime.State.Move(request.MessageId, 0);
        }
        else
        {
            // After Stop a person's message is the next thing to do, not "go on": the stopped turn
            // stays as it was stopped instead of being run again ahead of the message.
            if (request.Mode == ChatSubmitMode.Send && sender is null && runtime.State.Status == RunStatus.Paused
                && runtime.State.Queue.Any(item => item.Stage == QueuedRunStage.UserCommitted))
                runtime.State.DropCommitted();
            runtime.ResumeRequested = runtime.Cancellation?.IsCancellationRequested == true;
            runtime.State.Resume();
        }
        try { await SaveAsync(runtime, chat, cancellationToken); }
        catch { runtime.State = before; throw; }
        StartWorker(runtime);
        return runtime.Snapshot;
    }

    /// <summary>
    /// An aside never starts a turn. With a command in flight — generating, or stopped with its
    /// user message already in the transcript — it waits for that turn's next step boundary;
    /// otherwise there is no turn to join and it is appended at once.
    /// </summary>
    private async Task<ChatRunSnapshot> SubmitAsideAsync(Runtime runtime, ChatDetails chat, ChatBranchView branch,
        Guid operationId, QueuedRunMessage aside, CancellationToken token)
    {
        var before = Clone(runtime.State);
        try
        {
            if (runtime.State.Status == RunStatus.Generating
                || runtime.State.Queue.Any(item => item.Stage == QueuedRunStage.UserCommitted))
            {
                runtime.State.Enqueue(operationId, aside);
            }
            else
            {
                runtime.State.RememberOperation(operationId);
                chat = await AppendAsidesAsync(runtime, chat, [aside], branch.HeadMessageId, ChatMessageDelivery.Aside, token);
            }
            await SaveAsync(runtime, chat, token);
        }
        catch { runtime.State = before; throw; }
        return runtime.Snapshot;
    }

    /// <summary>
    /// Writes asides as user messages under <paramref name="parent"/>, in the order they were
    /// submitted, and drops each from the queue once it is in the transcript. A failure part-way
    /// leaves the rest queued rather than lost.
    /// </summary>
    private async Task<ChatDetails> AppendAsidesAsync(Runtime runtime, ChatDetails chat,
        IReadOnlyList<QueuedRunMessage> asides, Guid? parent, ChatMessageDelivery delivery, CancellationToken token)
    {
        foreach (var aside in asides)
        {
            var baseRevision = chat.Revision;
            chat = await chatMutations.AppendMessageCoreAsync(chat.ProjectId, chat.Id,
                new AppendChatMessageRequest(aside.Id, parent, "User", aside.Content, chat.Revision,
                    BranchId: runtime.State.BranchId, Resources: ResourceReferences.ToContract(aside.Resources),
                    Delivery: (MessageDelivery)delivery, Sender: MessageSenderMapping.ToContract(aside.Sender)),
                RetainedMessageIds(chat.Id), token)
                ?? throw new InvalidOperationException("Message conflict.");
            TrackMessage(runtime, baseRevision, chat, aside.Id);
            runtime.State.Remove(aside.Id);
            parent = aside.Id;
        }
        return chat;
    }

    /// <summary>
    /// Hands the running turn the asides and team messages that arrived since its last step. Called
    /// by the agent after a tool batch's results, the only point where a user message keeps the
    /// history valid.
    /// </summary>
    private async Task<IReadOnlyList<ChatCompletionMessage>> TakeAsidesIntoTurnAsync(Runtime runtime,
        CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(runtime.State.ChatId, token);
        var asides = runtime.State.TurnJoiners;
        if (asides.Count == 0 || runtime.ToolHead is not { } head) return [];
        // Everything waiting is taken now, so the next wait has nothing to give way to yet.
        RenewJoinSignal(runtime);
        var chat = await chats.GetAsync(runtime.State.ProjectId, runtime.State.ChatId, token)
            ?? throw new InvalidOperationException("Chat not found.");
        chat = await AppendAsidesAsync(runtime, chat, asides, head, ChatMessageDelivery.InTurn, token);
        runtime.ToolHead = asides[^1].Id;
        await SaveAsync(runtime, chat, token);
        var taken = new List<ChatCompletionMessage>();
        foreach (var aside in asides)
        {
            var message = chat.Messages.Single(item => item.Id == aside.Id);
            var projected = await resourceProjection.ProjectAsync(chat.ProjectId, chat.Id, message.Content,
                message.Resources, token);
            taken.Add(new ChatCompletionMessage("user", message.Content,
                ModelContent: headers.Apply(message, chat, projected, runtime.State.BranchId), MessageId: message.Id,
                ImageAssetIds: message.Resources?.Where(item => item.Kind == AI.Contracts.Resources.ChatResourceKind.Image)
                    .Select(item => item.AssetId).OfType<string>().ToArray(), JoinsTurn: true));
        }
        return taken;
    }

    // Not disposed: the agent may still hold the old token, and a source with no timer owns nothing
    // that needs releasing.
    private static void RenewJoinSignal(Runtime runtime)
    {
        if (runtime.JoinSignal.IsCancellationRequested) runtime.JoinSignal = new CancellationTokenSource();
    }

    /// <summary>
    /// The asides an attempt took, from its user message to <paramref name="head"/>, as they were
    /// queued: a retry prunes that attempt, and what the person added must not go with it.
    /// </summary>
    private static List<QueuedRunMessage> TakenAsides(ChatDetails chat, Guid? head, Guid userId)
    {
        var byId = chat.Messages.ToDictionary(message => message.Id);
        var taken = new List<QueuedRunMessage>();
        var cursor = head;
        while (cursor is { } id && id != userId && byId.TryGetValue(id, out var message))
        {
            if (message.Delivery == MessageDelivery.InTurn)
            {
                // A person's message, or a team message that asks for something, joined the turn
                // instead of waiting for its own; on a retry it must still get one if the new
                // attempt ends before taking it.
                var joins = message.Sender is null || message.Sender.Intent is "question" or "answer" or "blocker" or "done";
                taken.Add(new QueuedRunMessage(message.Id, message.Content, message.CreatedAt,
                    Resources: ResourceReferences.ToDomain(message.Resources), IsAside: !joins,
                    Sender: message.Sender is { } sender ? new ChatMessageSender(sender.ChatId, sender.BranchId, sender.Intent, sender.ProjectId) : null,
                    JoinsTurn: joins));
            }
            cursor = message.ParentId;
        }
        taken.Reverse();
        return taken;
    }

    private async Task<bool> NeedsTeamReportAsync(Runtime runtime, Guid turnId, CancellationToken token)
    {
        var (projectId, chatId, branchId) = (runtime.State.ProjectId, runtime.State.ChatId, runtime.State.BranchId);
        if (branchId == chatId) return false;
        using var lease = await synchronization.EnterAsync(chatId, token);
        var chat = await chats.GetAsync(projectId, chatId, token);
        return chat is not null && NeedsTeamReport(chat, branchId, turnId);
    }

    // Read the two branch heads and the receiving queue under the same chat lock.
    private bool NeedsTeamReport(ChatDetails chat, Guid branchId, Guid turnId)
    {
        if (branchId == chat.Id || assignments.Lead(chat, branchId) is not { } leadId) return false;
        TryGetOwnRuntime(new RunKey(chat.ProjectId, chat.Id, leadId), out var lead);
        return completionPolicy.NeedsReport(chat, branchId, turnId, lead?.Snapshot);
    }

    /// <summary>Wake the immediate lead when a teammate failed, stalled or omitted its report.</summary>
    private async Task ReportToLeadAsync(Runtime runtime, string report, CancellationToken token)
    {
        var (projectId, chatId, branchId) = (runtime.State.ProjectId, runtime.State.ChatId, runtime.State.BranchId);
        if (branchId == chatId) return;
        var chat = await chats.GetAsync(projectId, chatId, token);
        if (chat is null || assignments.Lead(chat, branchId) is not { } leadId) return;
        var id = ids.Create();
        // The teammate's own answer is the report either way; a lead that cannot be told now is
        // no reason to fail the turn that is telling it.
        try
        {
            await SubmitCoreAsync(projectId, chatId, new SubmitChatMessageRequest(id, id,
                    report, ChatSubmitMode.Send, leadId),
                true, token, new ChatMessageSender(chatId, branchId, "blocker", projectId));
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException
            or UnauthorizedAccessException or Domain.Common.DomainException) { }
    }

    public Task<ChatRunSnapshot?> StopAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken, Guid? operationId = null) =>
        MutateAsync(projectId, chatId, branchId, runtime => { runtime.ResumeRequested = false; runtime.Cancellation?.Cancel(); runtime.State.Pause(); }, operationId, cancellationToken);
    public Task<ChatRunSnapshot?> MarkReadAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken, Guid? operationId = null) =>
        MutateAsync(projectId, chatId, branchId, runtime => runtime.State.MarkRead(), operationId, cancellationToken);
    public Task<ChatRunSnapshot?> ResumeAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken, Guid? operationId = null) =>
        MutateAsync(projectId, chatId, branchId, runtime => { runtime.ResumeRequested = true; runtime.State.Resume(); }, operationId, cancellationToken);
    public Task<ChatRunSnapshot?> SkipFailedAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken, Guid? operationId = null) =>
        MutateAsync(projectId, chatId, branchId, runtime => runtime.State.SkipFailed(), operationId, cancellationToken);
    public Task<ChatRunSnapshot?> RebaseAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken, Guid? operationId = null) =>
        MutateAsync(projectId, chatId, branchId, (runtime, chat) =>
        {
            if (runtime.State.Queue.Count == 0) return;
            var queued = runtime.State.Queue[0];
            var anchorBranchId = queued.ParentBranchId ?? branchId;
            var anchor = chat.Branches?.SingleOrDefault(item => item.Id == anchorBranchId)
                ?? throw new InvalidOperationException("The branch required to rebase this message no longer exists.");
            runtime.State.RebaseFirst(anchor.Revision, anchor.HeadMessageId);
        }, operationId, cancellationToken);
    /// <summary>
    /// Removes every command that has not been sent yet and nothing else. It used to depend on
    /// whether a worker happened to be unwinding, so the same click removed a different number of
    /// messages depending on timing; now it removes exactly the rows the queue panel shows.
    /// </summary>
    public Task<ChatRunSnapshot?> ClearAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken, Guid? operationId = null) =>
        MutateAsync(projectId, chatId, branchId, runtime => runtime.State.ClearPending(), operationId, cancellationToken);

    /// <summary>
    /// Abandons the command the run is working from, or stopped on, and lets the rest of the
    /// queue continue. What the transcript keeps is the user message and whatever truncated
    /// answer the attempt produced; what it does not keep is a run stuck on a command nobody
    /// intends to retry.
    /// </summary>
    public async Task<ChatRunSnapshot?> DiscardAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken, Guid? operationId = null)
    {
        await InterruptBranchAsync(projectId, chatId, branchId, operationId ?? Guid.Empty, cancellationToken);
        return await MutateAsync(projectId, chatId, branchId, runtime => runtime.State.DropCommitted(), operationId, cancellationToken);
    }

    /// <summary>
    /// Stops the branch and empties the queue, the command in flight included. The destructive
    /// counterpart to <see cref="ClearAsync"/>, asked for explicitly.
    /// </summary>
    public async Task<ChatRunSnapshot?> ClearAllAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken, Guid? operationId = null)
    {
        await InterruptBranchAsync(projectId, chatId, branchId, operationId ?? Guid.Empty, cancellationToken);
        return await MutateAsync(projectId, chatId, branchId, runtime => runtime.State.Clear(), operationId, cancellationToken);
    }
    public Task<ChatRunSnapshot?> UpdateQueuedAsync(Guid projectId, Guid chatId, Guid branchId, Guid messageId, UpdateQueuedMessageRequest request, CancellationToken cancellationToken) =>
        MutateAsync(projectId, chatId, branchId, runtime =>
        {
            if (runtime.ActiveMessageId == messageId) throw new InvalidOperationException("This message has already been sent, so it can no longer be edited.");
            if (request.Content is not null) runtime.State.Update(messageId, request.Content);
            if (request.Position is { } position)
                runtime.State.Move(messageId, Math.Max(runtime.State.Queue.Count(item => item.Stage == QueuedRunStage.UserCommitted), position));
        }, request.OperationId, cancellationToken);
    public async Task<ChatRunSnapshot?> RemoveQueuedAsync(Guid projectId, Guid chatId, Guid branchId, Guid messageId, CancellationToken cancellationToken, Guid? operationId = null)
    {
        // The browser may still show a Prepared snapshot while the worker has already claimed
        // the row. Honour the click against that exact message instead of returning 409: stop it,
        // wait until its partial answer/tool history is settled, then drop its committed command.
        // A different active message is never interrupted by this targeted operation.
        await InterruptMessageAsync(projectId, chatId, branchId, messageId, operationId ?? Guid.Empty, cancellationToken);
        return await MutateAsync(projectId, chatId, branchId, runtime =>
        {
            var queued = runtime.State.Queue.FirstOrDefault(item => item.Id == messageId);
            if (queued is null) return;
            if (queued.Stage == QueuedRunStage.UserCommitted)
                runtime.State.DropCommitted();
            else if (runtime.State.Status == RunStatus.Failed && runtime.State.Queue.Count > 0 && runtime.State.Queue[0].Id == messageId)
                runtime.State.SkipFailed();
            else
                runtime.State.Remove(messageId);
        }, operationId, cancellationToken);
    }

    /// <summary>
    /// Abandons the command currently being generated and immediately starts the selected waiting
    /// command. Other prepared commands keep their relative order behind it.
    /// </summary>
    public async Task<ChatRunSnapshot?> SendQueuedNowAsync(Guid projectId, Guid chatId, Guid branchId, Guid messageId,
        CancellationToken cancellationToken, Guid? operationId = null)
    {
        await InterruptBranchAsync(projectId, chatId, branchId, operationId ?? Guid.Empty, cancellationToken);
        return await MutateAsync(projectId, chatId, branchId, runtime =>
        {
            if (runtime.State.Queue.All(item => item.Id != messageId || item.Stage != QueuedRunStage.Prepared))
                throw new InvalidOperationException("This message is no longer waiting in the queue.");
            runtime.State.DropCommitted();
            runtime.State.Move(messageId, 0);
        }, operationId, cancellationToken);
    }

    private Task<ChatRunSnapshot?> MutateAsync(Guid projectId, Guid chatId, Guid branchId, Action<Runtime> mutate,
        Guid? operationId, CancellationToken token) =>
        MutateAsync(projectId, chatId, branchId, (runtime, _) => mutate(runtime), operationId, token);

    private async Task<ChatRunSnapshot?> MutateAsync(Guid projectId, Guid chatId, Guid branchId,
        Action<Runtime, ChatDetails> mutate, Guid? operationId, CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(chatId, token);
        if (_maintenance.ContainsKey(chatId) || _deletingProjects.ContainsKey(projectId)) throw new InvalidOperationException("Chat is being changed.");
        var chat = await chats.GetAsync(projectId, chatId, token);
        if (chat is null) return null;
        var runtime = await GetRuntimeAsync(projectId, chatId, branchId, chat, token);
        if (operationId is { } duplicate && runtime.State.Operations.Contains(duplicate)) return runtime.Snapshot;
        var before = Clone(runtime.State);
        try { if (operationId is { } id) runtime.State.RememberOperation(id); mutate(runtime, chat); await SaveAsync(runtime, chat, token); }
        catch { runtime.State = before; throw; }
        StartWorker(runtime);
        return runtime.Snapshot;
    }

    private async Task<Runtime> GetRuntimeAsync(Guid projectId, Guid chatId, Guid branchId, ChatDetails chat, CancellationToken token)
    {
        var key = new RunKey(projectId, chatId, branchId);
        if (_runtimes.TryGetValue(key, out var runtime))
            return runtime.User == users.Current ? runtime : throw new InvalidOperationException("The run belongs to another user.");
        var state = await repository.GetAsync(projectId, chatId, branchId, token) ?? new ChatRunState(projectId, chatId, branchId);
        runtime = new Runtime(state, users.Current, snapshots.Create(state, chat));
        return _runtimes.GetOrAdd(key, runtime);
    }

    private void StartWorker(Runtime runtime)
    {
        lock (_updateGate)
        {
            if (_updating) return;
            if (_shutdown.IsCancellationRequested || runtime.Worker is { IsCompleted: false }
                || runtime.State.Queue.Count == 0 || runtime.State.Status is RunStatus.Paused or RunStatus.Interrupted or RunStatus.Failed) return;
            runtime.Worker = userScope.Run(runtime.User, () => ProcessAsync(runtime));
        }
    }

    private async Task ProcessAsync(Runtime runtime)
    {
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                QueuedRunMessage queued;
                ChatCompletionRequest request;
                ConnectionSettings connection;
                long connectionObservation;
                CancellationToken token;
                bool nameChat;
                using (await synchronization.EnterAsync(runtime.State.ChatId, CancellationToken.None))
                {
                    if (runtime.State.Queue.Count == 0 || runtime.State.Status is RunStatus.Paused or RunStatus.Interrupted or RunStatus.Failed) return;
                    queued = runtime.State.Queue[0];
                    if (queued.IsAside)
                    {
                        // Left behind by a command that was dropped before it reached a step
                        // boundary: no turn will take it now, so it joins the history as it is.
                        var current = await chats.GetAsync(runtime.State.ProjectId, runtime.State.ChatId, CancellationToken.None)
                            ?? throw new InvalidOperationException("Chat not found.");
                        current = await AppendAsidesAsync(runtime, current, runtime.State.Asides,
                            current.Branches?.SingleOrDefault(branch => branch.Id == runtime.State.BranchId)?.HeadMessageId,
                            ChatMessageDelivery.Aside, CancellationToken.None);
                        await SaveAsync(runtime, current, CancellationToken.None);
                        continue;
                    }
                    runtime.ActiveMessageId = queued.Id;
                    runtime.ResumeRequested = false;
                    runtime.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                    token = runtime.Cancellation.Token;
                    RenewJoinSignal(runtime);
                    runtime.State.Start();
                    // A previous attempt at this same command may have been cut short, leaving a
                    // truncated answer and its tool messages on the branch. Retrying replaces that
                    // attempt rather than continuing from it, so the branch is rewound to the user
                    // message first and the abandoned tail pruned.
                    runtime.ToolHead = null;
                    var chat = await chats.GetAsync(runtime.State.ProjectId, runtime.State.ChatId, token) ?? throw new InvalidOperationException("Chat not found.");
                    if (chat.Messages.Any(message => message.Id == PartialReplyId(queued.Id))
                        && chat.Branches?.SingleOrDefault(branch => branch.Id == runtime.State.BranchId) is { } attemptBranch
                        && IsAncestor(chat, attemptBranch.HeadMessageId, queued.Id))
                    {
                        var taken = TakenAsides(chat, attemptBranch.HeadMessageId, queued.Id);
                        if (await chatMutations.RewindBranchCoreAsync(chat.ProjectId, chat.Id, runtime.State.BranchId,
                                queued.Id, RetainedMessageIds(chat.Id), token) is { } rewound)
                        {
                            runtime.State.ReturnAsides(taken);
                            chat = rewound;
                        }
                    }
                    if (chat.Messages.Any(message => message.Id == ReplyId(queued.Id)))
                    {
                        runtime.State.Remove(queued.Id);
                        runtime.State.Complete(true);
                        runtime.ActiveMessageId = null;
                        runtime.Cancellation.Dispose();
                        runtime.Cancellation = null;
                        chat = await chatMutations.PruneMessagesCoreAsync(chat.ProjectId, chat.Id,
                            RetainedMessageIds(chat.Id), token) ?? chat;
                        await SaveAsync(runtime, chat, token);
                        continue;
                    }
                    // A command whose user message is already in the transcript — resumed after Stop,
                    // retried after a failure or an interrupted turn — is the latest thing that
                    // happened to the chat, so it lifts the chat in the sidebar the way a reply
                    // does. Otherwise a task resumed after a long pause stays below the fold of the
                    // sidebar with nothing there to say it is running.
                    if (queued.Stage == QueuedRunStage.UserCommitted && chat.ShowInMainRuns)
                        chat = await MarkResumedActivityAsync(runtime, chat, token);
                    await SaveAsync(runtime, chat, token);
                    var project = await projects.GetAsync(chat.ProjectId, token) ?? throw new InvalidOperationException("Project not found.");
                    var global = await settings.LoadAsync(token);
                    // The chain honours a branch override first, then the chat's and project's
                    // connections, then the global default. A project left on 'Default' (no
                    // explicit connection) follows whatever the global default currently is, which
                    // is the point of the feature. A disabled link in the chain is passed over, as
                    // the composer passes over it: the chat runs on the model it shows.
                    // Retaining the command until completion makes restart/resume safe: an already committed user message is reused.
                    if (chat.Messages.All(message => message.Id != queued.Id))
                    {
                        var parent = ResolveParent(chat, runtime.State.BranchId, queued);
                        var baseRevision = chat.Revision;
                        chat = await chatMutations.AppendMessageCoreAsync(chat.ProjectId, chat.Id,
                            new AppendChatMessageRequest(queued.Id, parent, "User", queued.Content, chat.Revision,
                                BranchId: runtime.State.BranchId, ParentBranchId: queued.ParentBranchId,
                                ReplaceSourceId: queued.ReplaceSourceId,
                                Resources: ResourceReferences.ToContract(queued.Resources), Sender: MessageSenderMapping.ToContract(queued.Sender),
                                BranchTitle: queued.BranchTitle,
                                BranchMember: queued.BranchMember is { } member ? new TeamMember(member.Name, member.Role, member.Color) : null,
                                BranchSettings: BranchSettingsMapping.ToContract(queued.BranchSettings)),
                            RetainedMessageIds(chat.Id, queued.Id), token)
                            ?? throw new InvalidOperationException("Message conflict.");
                        TrackMessage(runtime, baseRevision, chat, queued.Id);
                    }
                    runtime.State.MarkUserCommitted(queued.Id);
                    // The first message says what the chat is about, so naming starts beside the
                    // turn instead of waiting for its answer, which may take minutes of tool work.
                    nameChat = IsFirstTurnOfUnnamedChat(runtime, chat)
                        && (global.ChatAutomation ?? new ChatAutomationSettings()).AutoTitle;
                    connection = connectionChoice.Choose(global.Connections,
                        branchSettings.ConnectionId(chat, runtime.State.BranchId), project.ConnectionId)
                        ?? throw new InvalidOperationException("Choose an enabled connection for this chat.");
                    connectionObservation = !runtime.Snapshot.ShowInMainRuns || global.ChatAutomation is { BackgroundAssistant: false }
                        ? 0 : assistant.Observe();
                    if (queued.BranchSettings?.ConnectionId is { } initialConnection
                        && connection.Id != initialConnection.Value)
                        throw new InvalidOperationException("The new branch's selected connection is no longer enabled.");
                    if (connection.ImageInput == AI.Contracts.Settings.ImageInputMode.Disabled &&
                        queued.Resources?.Any(item => item.Kind == AI.Domain.Resources.ChatResourceKind.Image) == true)
                        throw new InvalidOperationException("This connection is set to reject image input. Choose another connection or enable image input in its settings.");
                    var behavior = kindPolicies().Resolve(new ChatKind(chat.Kind)).Behavior;
                    request = new ChatCompletionRequest(connection.BaseUrl, connection.Model,
                        await secretStore.GetAsync("connection", connection.Id, token),
                        await resourceProjection.ProjectAsync(runtime.State.ProjectId, runtime.State.ChatId, queued.Content,
                            ResourceReferences.ToContract(queued.Resources), token), connection.Id,
                        // The branch's history as the model is to see it: in full, or from the
                        // summary of its deepest checkpoint on.
                        behavior.ContextTurns is { } contextTurns
                            ? await contextBuilder.BuildRecentTurnsAsync(chat, ResumeHead(chat, runtime.State.BranchId, queued.Id),
                                contextTurns, token, runtime.State.BranchId)
                            : behavior.UseFullHistory
                            ? chat.Messages.Select(message => new ChatCompletionMessage(message.Role.ToLowerInvariant(),
                            message.Content, message.ToolCalls, message.ToolCallId,
                            ModelContent: message.Role == "User" ? headers.Apply(message, chat, message.Content, runtime.State.BranchId) : null,
                            ImageAssetIds: message.Resources?.Where(item => item.Kind == AI.Contracts.Resources.ChatResourceKind.Image)
                                .Select(item => item.AssetId).OfType<string>().ToArray(), EffectUnknown: message.EffectUnknown)).ToArray()
                            : await historyCheckpoints.ApplyAsync(chat.ProjectId, chat.Id,
                                await contextBuilder.BuildAsync(chat, ResumeHead(chat, runtime.State.BranchId, queued.Id), token,
                                    runtime.State.BranchId), token),
                        Kind: new ChatKind(chat.Kind), KindState: chat.KindState,
                        KindStateVersion: chat.KindStateVersion, ProjectId: runtime.State.ProjectId,
                        TeamStatus: teamStatus.Describe(chat, runtime.State.BranchId, _runtimes.Values
                            .Where(item => item.State.ChatId == chat.Id).Select(item => item.Snapshot).ToArray()),
                        ReasoningEffort: branchSettings.ReasoningEffort(chat, runtime.State.BranchId)
                            ?? connection.ReasoningEffort,
                        InvokedSkillId: queued.Resources?.FirstOrDefault(item =>
                            item.Kind == AI.Domain.Resources.ChatResourceKind.Skill)?.Path,
                        SkillTargetPaths: queued.Resources?.Where(item =>
                            item.Kind is AI.Domain.Resources.ChatResourceKind.File or AI.Domain.Resources.ChatResourceKind.Directory
                            && item.Source == AI.Domain.Resources.ChatResourceSource.Workspace).Select(item => item.Path).ToArray(),
                        InvokedSkillArguments: queued.Content);
                    if (connection.ImageInput == AI.Contracts.Settings.ImageInputMode.Disabled)
                        request = request with { ContextMessages = request.ContextMessages?
                            .Select(item => item with { ImageAssetIds = null }).ToArray() };
                    runtime.ToolHead = ResumeHead(chat, runtime.State.BranchId, queued.Id);
                    await SaveAsync(runtime, chat, token);
                }
                // Started outside the turn's usage scope below: the title is the chat's request.
                if (nameChat) _ = StartTitleSkill(runtime.User, runtime.State.ProjectId, runtime.State.ChatId);

                // Every request below is this turn's, including those of its subtasks, its routing
                // and its compaction; the scope ends with the agent so the title and reply
                // suggestions started afterwards are the chat's rather than the turn's.
                runtime.TurnRecords.Clear();
                runtime.TurnUsage = null;
                var browserStarted = DateTimeOffset.UtcNow;
                WorkspaceChangeSet workspaceChanges;
                using (usageMeter.Begin(new TokenUsageScope(TokenUsagePurpose.Answer, runtime.State.ProjectId,
                           runtime.State.ChatId, runtime.State.BranchId, queued.Id,
                           (record, ct) => ReportTokenUsageAsync(runtime, record, ct))))
                {
                    try
                    {
                        workspaceChanges = await agent.RunAsync(new AgentRunRequest(runtime.State.ProjectId, runtime.State.ChatId,
                                runtime.State.BranchId, request, Interactive: queued.Interactive,
                                OverlayPromptsAllowed: queued.Interactive),
                            new RunSink(this, runtime, queued.Id), token);
                    }
                    catch (HttpRequestException error) when (connectionObservation != 0 && !token.IsCancellationRequested)
                    {
                        assistant.Record(connection, connectionObservation, runtime.State.ProjectId, runtime.State.ChatId, error);
                        throw;
                    }
                    if (connectionObservation != 0 && !token.IsCancellationRequested)
                        assistant.Record(connection, connectionObservation, runtime.State.ProjectId, runtime.State.ChatId, null);
                }
                var (usedBrowser, browserSite) = await browsers.FinishTurnAsync(runtime.State.ProjectId, runtime.State.ChatId,
                    runtime.State.BranchId, ReplyId(queued.Id), browserStarted);
                bool suggestTitle;
                bool suggestBranchTitle;
                Guid? answeredHead = null;
                bool missingReport;
                using (await synchronization.EnterAsync(runtime.State.ChatId, token))
                {
                    token.ThrowIfCancellationRequested();
                    var chat = await chats.GetAsync(runtime.State.ProjectId, runtime.State.ChatId, token) ?? throw new InvalidOperationException("Chat not found.");
                    // Stable reply id avoids duplicate assistant messages if the process stops between chat and run commits.
                    var replyId = ReplyId(queued.Id);
                    // A terminal tool already persisted the turn's result. No empty assistant message is needed.
                    var endedWithTool = kindPolicies().Resolve(request.Kind).Behavior.FinishOnSuccess is { Count: > 0 }
                        && string.IsNullOrWhiteSpace(runtime.State.StreamingContent) && workspaceChanges.IsEmpty
                        && chat.Messages.Any(message => message.Id == runtime.ToolHead && message.Role == "Tool");
                    if (!endedWithTool && chat.Messages.All(message => message.Id != replyId))
                    {
                        var baseRevision = chat.Revision;
                        chat = await chatMutations.AppendMessageCoreAsync(chat.ProjectId, chat.Id,
                            new AppendChatMessageRequest(replyId, runtime.ToolHead ?? queued.Id, "Assistant", runtime.State.StreamingContent, chat.Revision,
                                BranchId: runtime.State.BranchId,
                                WorkspaceChanges: workspaceChanges.IsEmpty ? null : workspaceChanges,
                                BrowserBranchId: usedBrowser ? runtime.State.BranchId : null, BrowserSite: browserSite),
                            RetainedMessageIds(chat.Id), token)
                            ?? throw new InvalidOperationException("Response conflict.");
                        TrackMessage(runtime, baseRevision, chat, replyId);
                    }
                    runtime.State.Remove(queued.Id);
                    runtime.State.Complete(true);
                    // Asides that came after the turn's last step boundary: the model did not read
                    // them, and they join the history right after the reply, ahead of whatever
                    // command is queued next.
                    var asides = runtime.State.Asides;
                    if (asides.Count > 0)
                        chat = await AppendAsidesAsync(runtime, chat, asides, replyId, ChatMessageDelivery.Aside, token);
                    // The persisted reply now owns the final copy; keeping the live copy would
                    // duplicate it if the branch is later paused with another queued message.
                    runtime.WorkspaceChanges = null;
                    runtime.ActiveMessageId = null;
                    runtime.Cancellation.Dispose();
                    runtime.Cancellation = null;
                    chat = await chatMutations.PruneMessagesCoreAsync(chat.ProjectId, chat.Id,
                        RetainedMessageIds(chat.Id), token) ?? chat;
                    await SaveAsync(runtime, chat, token);
                    missingReport = NeedsTeamReport(chat, runtime.State.BranchId, queued.Id);
                    // Still unnamed after the answer means naming from the first message failed or
                    // is still running; one more try then also sees the answer.
                    suggestTitle = IsFirstTurnOfUnnamedChat(runtime, chat);
                    suggestBranchTitle = chat.Branches?.Any(branch => branch.Id == runtime.State.BranchId
                        && branch.Id != chat.Id && branch.AutoTitlePending && branch.RootMessageId == queued.Id) == true;
                    // A reply is drafted only for the answer the user is left with: with more
                    // messages queued behind it, the next one is already the reply, and an aside
                    // written under it is not an answer to reply to.
                    if (runtime.State.Queue.Count == 0 && asides.Count == 0 && kindPolicies().Resolve(new ChatKind(chat.Kind)).Behavior.SuggestReplies)
                        answeredHead = chat.Branches?.SingleOrDefault(branch => branch.Id == runtime.State.BranchId)?.HeadMessageId;
                }
                // The lead must be able to inspect the saved answer when this wakes it.
                if (missingReport)
                    await ReportToLeadAsync(runtime,
                        "The teammate ended its turn without a completion report. Check the assignment before proceeding.", token);
                if (suggestTitle || suggestBranchTitle || answeredHead is not null)
                {
                    var automation = (await settings.LoadAsync(token)).ChatAutomation ?? new ChatAutomationSettings();
                    if (automation.AutoTitle && (suggestTitle || suggestBranchTitle))
                        _ = StartTitleSkill(runtime.User, runtime.State.ProjectId, runtime.State.ChatId,
                            suggestBranchTitle ? runtime.State.BranchId : null);
                    if (answeredHead is { } head && automation.SuggestReplies)
                        replySuggestions.Start(runtime.State.ProjectId, runtime.State.ChatId, runtime.State.BranchId, head);
                }
            }
        }
        catch (Exception error)
        {
            using var lease = await synchronization.EnterAsync(runtime.State.ChatId, CancellationToken.None);
            await CommitPartialAnswerAsync(runtime);
            // Clear can empty the queue while a cancelled worker is still unwinding. Keep the
            // Idle state established by Clear instead of changing the empty queue back to Paused.
            // A Host shutdown cancels the same token as Stop. Pausing here made a restart look as
            // if the user had stopped the run; it is an interruption, like a crash after restart.
            if (error is OperationCanceledException && _shutdown.IsCancellationRequested
                && runtime.State.Status == RunStatus.Generating)
            {
                runtime.State.Interrupt(clock.UtcNow, runtime.ActiveTools.Values.FirstOrDefault()?.Name);
            }
            // Only the turn's own token being cancelled means Stop, Clear or a removal. A cancellation
            // from anywhere else — a timeout inside a tool server's start, say — used to pause the
            // branch as if the person had stopped it, with no error to say what happened.
            else if (error is OperationCanceledException && runtime.Cancellation is { IsCancellationRequested: true })
            {
                if (runtime.State.Queue.Count > 0) runtime.State.Pause();
            }
            // Unlike a retryable failure, a structural one (missing parent, changed or deleted
            // branch) can never run again and leaves nothing for the user to resume, retry or
            // rebase, so its entry is dropped instead of blocking the queue. Any message queued
            // behind it then starts normally from the finally block below.
            else
            {
                runtime.State.FailUnrecoverable(Describe(error), FailureKind(error));
                // A failure writes no message, yet it is the outcome the user has to look at, so
                // it lifts the chat in the sidebar the same way a finished reply does.
                try { await chatMutations.MarkActivityCoreAsync(runtime.State.ProjectId, runtime.State.ChatId, CancellationToken.None); }
                catch (Exception markError) when (markError is IOException or UnauthorizedAccessException
                    or InvalidOperationException or Domain.Common.DomainException) { }
                // Started outside this lease: telling the lead submits into the main branch, which
                // takes the same chat lock.
                if (!_shutdown.IsCancellationRequested)
                {
                    var failure = Describe(error);
                    _ = userScope.Run(runtime.User, () => ReportToLeadAsync(runtime,
                        $"Failed: {failure}\nThe branch is stopped until someone retries or discards its turn.",
                        _shutdown.Token));
                }
            }
            if (error is OperationCanceledException && runtime.ResumeRequested && !_shutdown.IsCancellationRequested) runtime.State.Resume();
            try { await SaveAsync(runtime, await chats.GetAsync(runtime.State.ProjectId, runtime.State.ChatId, CancellationToken.None), CancellationToken.None); }
            catch (Exception saveError) when (saveError is IOException or UnauthorizedAccessException)
            {
                runtime.State.Fail(saveError.Message, RunFailureKind.Storage);
                runtime.Snapshot = snapshots.Create(runtime.State, null, runtime.ActiveMessageId) with
                {
                    Context = runtime.Context,
                    TurnUsage = runtime.TurnUsage,
                    Kind = runtime.Snapshot.Kind,
                    InteractionSurface = runtime.Snapshot.InteractionSurface,
                    ShowInMainRuns = runtime.Snapshot.ShowInMainRuns
                };
                Publish();
            }
        }
        finally
        {
            using var lease = await synchronization.EnterAsync(runtime.State.ChatId, CancellationToken.None);
            // Successful turns complete their tracker when ChatAgent returns the change set for
            // the final message. An interrupted attempt keeps its baselines for resume/retry or
            // a new user message continuing the same unfinished round.
            if (runtime.State.Status != RunStatus.Completed)
                runtime.WorkspaceChanges = await workspace.SnapshotAsync(WorkspaceKey(runtime), CancellationToken.None);
            runtime.Cancellation?.Dispose();
            runtime.Cancellation = null;
            runtime.ActiveMessageId = null;
            runtime.Approval = null;
            runtime.PendingApproval = null;
            // A question outlives neither its run nor its turn: whoever was waiting on the answer
            // is already gone, so the card has to go with them rather than linger unanswerable.
            runtime.Prompt?.TrySetResult(new UserPromptResponse(runtime.PendingPrompt?.Id ?? Guid.Empty,
                UserPromptOutcome.Interrupted, []));
            runtime.Prompt = null;
            runtime.PendingPrompt = null;
            runtime.ActiveTools.Clear();
            runtime.Draft.Clear();
            runtime.DraftToolCall = null;
            runtime.Snapshot = runtime.Snapshot with
            {
                PendingApproval = null,
                PendingPrompt = null,
                ActiveTools = [],
                DraftContent = null,
                DraftToolCall = null,
                // This block patches the last published snapshot instead of rebuilding it, so
                // every field the worker just released has to be named here. Leaving this one out
                // left the run advertising an active command it had already finished with.
                ActiveMessageId = runtime.ActiveMessageId,
                WorkspaceChanges = runtime.State.Status == RunStatus.Completed ? null : runtime.WorkspaceChanges
            };
            Publish();
            runtime.Worker = null;
            StartWorker(runtime);
        }
    }

    private static bool IsFirstTurnOfUnnamedChat(Runtime runtime, ChatDetails chat) =>
        runtime.State.BranchId == chat.Id && chat.AutoTitlePending
        && chat.Messages.Count(message => message.Role == "User" && message.Delivery == MessageDelivery.Turn) == 1;

    public async Task<SkillRunRecord?> SuggestBranchTitleAsync(
        Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var task = StartTitleSkill(users.Current, projectId, chatId, branchId);
        return task is null ? null : await task.WaitAsync(cancellationToken);
    }

    private Task<SkillRunRecord>? StartTitleSkill(UserId user, Guid projectId, Guid chatId, Guid? branchId = null)
    {
        var key = (user, projectId, chatId, branchId);
        lock (_titleTasksGate)
        {
            if (_updating || _shutdown.IsCancellationRequested) return null;
            if (_titleTasks.TryGetValue(key, out var pending)) return pending;
            var invocation = SkillInvocation.AutomaticTitle(projectId, chatId, branchId);
            var task = userScope.Run(user, () => skillRunner.RunAsync(invocation, _shutdown.Token));
            _titleTasks[key] = task;
            _ = task.ContinueWith(_ =>
            {
                lock (_titleTasksGate) _titleTasks.Remove(key);
            }, TaskScheduler.Default);
            return task;
        }
    }

    public async Task<bool> DecideToolAsync(Guid projectId, Guid chatId, Guid branchId, ToolApprovalDecision decision, CancellationToken token)
    {
        Runtime runtime;
        ToolApproval approval;
        using (await synchronization.EnterAsync(chatId, token))
        {
            if (!TryGetOwnRuntime(new RunKey(projectId, chatId, branchId), out runtime!)
                || runtime.PendingApproval?.Id != decision.ApprovalId
                || runtime.Cancellation?.IsCancellationRequested != false)
                return false;
            approval = runtime.PendingApproval;
        }

        switch (decision.Action)
        {
            case ToolApprovalAction.Allow:
            case ToolApprovalAction.Deny:
                break;
            // A remembered command is saved as a rule for that command, never as the whole tool:
            // and only a pattern the card offered, so a client cannot widen what the person saw.
            case ToolApprovalAction.AllowForChat or ToolApprovalAction.AllowForProject or ToolApprovalAction.AllowGlobally
                when decision.Pattern is { } pattern:
                if (approval.Command?.Options.Contains(pattern, StringComparer.Ordinal) != true) return false;
                var request = decision.Action switch
                {
                    ToolApprovalAction.AllowForChat => new CreateCommandRuleRequest(CommandRule.Chat, projectId, chatId, pattern, "Allow", approval.Name),
                    ToolApprovalAction.AllowForProject => new CreateCommandRuleRequest(CommandRule.Project, projectId, null, pattern, "Allow", approval.Name),
                    _ => new CreateCommandRuleRequest(CommandRule.Global, null, null, pattern, "Allow", approval.Name)
                };
                await commandRules.AddAsync(request, token);
                break;
            case ToolApprovalAction.AllowForChat:
                var chat = await chats.GetAsync(projectId, chatId, token);
                var chatExisting = chat?.ToolPolicies?.SingleOrDefault(item => item.ServerId == approval.ServerId
                    && item.Name == approval.Name && item.SchemaHash == approval.SchemaHash);
                var chatPolicy = new ToolPolicySettings(approval.ServerId, approval.Name, approval.SchemaHash,
                    "Allow", chatExisting?.MaxCallsPerRun, chatExisting?.TimeoutSeconds);
                if (await chats.SetToolPolicyAsync(projectId, chatId, chatPolicy, token) is null) return false;
                break;
            case ToolApprovalAction.AllowForProject:
                var project = await projects.GetAsync(projectId, token);
                var projectExisting = project?.ToolPolicies.SingleOrDefault(item => item.ServerId == approval.ServerId
                    && item.Name == approval.Name && item.SchemaHash == approval.SchemaHash);
                var projectPolicy = new ToolPolicySettings(approval.ServerId, approval.Name, approval.SchemaHash,
                    "Allow", projectExisting?.MaxCallsPerRun, projectExisting?.TimeoutSeconds);
                if (await projects.SetToolPolicyAsync(projectId, projectPolicy, token) is null) return false;
                break;
            case ToolApprovalAction.AllowGlobally:
                var global = await settings.LoadAsync(token);
                var globalExisting = global.ToolPolicies.SingleOrDefault(item => item.ServerId == approval.ServerId
                    && item.Name == approval.Name && item.SchemaHash == approval.SchemaHash);
                await globalSettings.SetToolPolicyAsync(new McpToolPolicySettings(approval.ServerId,
                    approval.Name, approval.SchemaHash, "Allow",
                    globalExisting?.MaxCallsPerRun ?? McpToolPolicySettings.DefaultMaxCallsPerRun,
                    globalExisting?.TimeoutSeconds ?? approval.TimeoutSeconds), token);
                break;
            default:
                return false;
        }

        using var lease = await synchronization.EnterAsync(chatId, token);
        if (runtime.PendingApproval?.Id != decision.ApprovalId) return false;
        // The same answer sent twice, by a double click or a card that has not gone yet, is not a
        // conflict; only a different answer to an approval already decided is.
        return runtime.Approval is { } pending && (pending.TrySetResult(decision.Action)
            || pending.Task.IsCompletedSuccessfully && pending.Task.Result == decision.Action);
    }

    private async Task<ToolApprovalAction> ApproveAsync(Runtime runtime, AgentTool tool, string arguments, long timeout,
        ToolCallPosition position, CancellationToken token)
    {
        var (projectId, chatId, branchId) = (runtime.State.ProjectId, runtime.State.ChatId, runtime.State.BranchId);
        // The chat's mode answers first; a card is only for what it leaves to the person. In
        // automatic mode the assessment is that answer, so the card waits for it. In manual mode it
        // is only advice: the card goes up at once and the advice joins it when it arrives, so the
        // person never waits on a model to see what they are asked.
        var mode = await autoApprover.ModeAsync(projectId, chatId, branchId, token);
        if (mode == ToolApprovalMode.FullAccess) return ToolApprovalAction.Allow;
        var automatic = mode == ToolApprovalMode.Auto
            ? await autoApprover.DecideAsync(projectId, chatId, branchId, tool, arguments, token)
            : ToolAutoApproval.Ask;
        if (automatic.Allowed) return ToolApprovalAction.Allow;
        if (runtime.State.Queue.FirstOrDefault(item => item.Id == runtime.ActiveMessageId)?.Interactive == false)
            return ToolApprovalAction.Deny;
        var command = (await policies.ResolveAsync(projectId, chatId, branchId, tool.ServerId, tool.OriginalName,
            tool.SchemaHash, arguments, token)).Command;
        var completion = new TaskCompletionSource<ToolApprovalAction>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (await synchronization.EnterAsync(runtime.State.ChatId, token))
        {
            runtime.PendingApproval = new ToolApproval(ids.Create(), tool.ServerId, tool.OriginalName,
                tool.SchemaHash, arguments, timeout, position.Index, position.BatchSize, automatic.Reason,
                command is null ? null : new CommandApproval(command.Subject.Display, command.Subject.Options,
                    command.Subject.Warnings, command.Rule?.Decision == "Ask" ? command.Rule.Pattern : null));
            runtime.Approval = completion;
            runtime.State.Append("");
            await SaveAsync(runtime, await chats.GetAsync(runtime.State.ProjectId, runtime.State.ChatId, token), token);
        }
        var approvalId = runtime.PendingApproval.Id;
        using var advising = CancellationTokenSource.CreateLinkedTokenSource(token);
        var advice = mode == ToolApprovalMode.Ask
            ? AdviseAsync(runtime, approvalId, tool, arguments, advising.Token)
            : Task.CompletedTask;
        try
        {
            while (true)
            {
                try { return await completion.Task.WaitAsync(PolicyRecheck, token); }
                catch (TimeoutException) { }
                // The card is not the only way to answer it. Someone who goes to settings and
                // grants the tool there has answered just as clearly, and expects the call they
                // were looking at to proceed — so the standing policy is re-read while waiting.
                var policy = await policies.ResolveAsync(runtime.State.ProjectId, runtime.State.ChatId, branchId,
                    tool.ServerId, tool.OriginalName, tool.SchemaHash, arguments, token);
                if (policy.Decision == "Allow") return ToolApprovalAction.Allow;
                if (policy.Decision == "Deny") return ToolApprovalAction.Deny;
                // Switching the chat's mode while the card waits answers it too: Full access lets the
                // call through, and "Approve for me" gets the one assessment it would have had.
                var current = await autoApprover.ModeAsync(projectId, chatId, branchId, token);
                if (current == mode) continue;
                mode = current;
                if (current == ToolApprovalMode.Ask) continue;
                // The assessment takes seconds while the card stays answerable. The person's answer
                // wins: waiting for the assessment kept the card on screen after it was accepted,
                // and the next click on it was refused as an approval that no longer exists.
                using var assessing = CancellationTokenSource.CreateLinkedTokenSource(token);
                var assessment = autoApprover.DecideAsync(projectId, chatId, branchId, tool, arguments, assessing.Token);
                if (await Task.WhenAny(assessment, completion.Task) == completion.Task)
                {
                    await assessing.CancelAsync();
                    try { await assessment; }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                    return await completion.Task;
                }
                if ((await assessment).Allowed) return ToolApprovalAction.Allow;
            }
        }
        finally
        {
            await advising.CancelAsync();
            await advice;
            using var lease = await synchronization.EnterAsync(runtime.State.ChatId, CancellationToken.None);
            runtime.PendingApproval = null;
            runtime.Approval = null;
            // A refused call publishes nothing until the model speaks again, so the card is taken
            // down here rather than left to be answered a second time.
            runtime.Snapshot = runtime.Snapshot with { PendingApproval = null };
            Publish();
        }
    }

    /// <summary>
    /// Adds the risk assessment to a card that is already on screen, if it is still the card being
    /// answered when the assessment arrives. Advice that fails or comes too late is simply not shown.
    /// </summary>
    private async Task AdviseAsync(Runtime runtime, Guid approvalId, AgentTool tool, string arguments,
        CancellationToken token)
    {
        var (projectId, chatId, branchId) = (runtime.State.ProjectId, runtime.State.ChatId, runtime.State.BranchId);
        try
        {
            var assessment = await autoApprover.DecideAsync(projectId, chatId, branchId, tool, arguments, token);
            if (assessment.Reason is not { Length: > 0 } reason) return;
            using var lease = await synchronization.EnterAsync(chatId, token);
            if (runtime.PendingApproval is not { } pending || pending.Id != approvalId) return;
            runtime.PendingApproval = pending with { Assessment = reason };
            await SaveAsync(runtime, await chats.GetAsync(projectId, chatId, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The card was answered first, which is the point of not waiting for the advice.
        }
        catch (Exception)
        {
            // Advice is optional: the card stands without it, as it does when the assessment fails.
        }
    }

    /// <summary>
    /// Hands the person a question from a tool and waits. Everything about the wait matches a
    /// confirmation's — the card is snapshot state, the answer arrives through the dispatcher, the
    /// run holds still — because to the person the two are the same act: the work stopped for them.
    /// </summary>
    public async Task<UserPromptResponse> AskAsync(ToolRunContext run, UserPromptRequest request,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(request);
        var defaultSubmitAt = request.SubmitDefaults ? clock.UtcNow.Add(timeout) : (DateTimeOffset?)null;
        // Editing stops default submission but leaves a bounded period to finish answering.
        if (request.SubmitDefaults) timeout += TimeSpan.FromMinutes(2);
        var prompt = new UserPrompt(ids.Create(), request.Questions,
            timeout == Timeout.InfiniteTimeSpan ? 0 : (long)timeout.TotalSeconds,
            request.Presentation, request.SubmitDefaults,
            timeout == Timeout.InfiniteTimeSpan ? null : clock.UtcNow.Add(timeout), defaultSubmitAt, request.ReplyButtons, request.BrowserControl);
        var unanswerable = new UserPromptResponse(prompt.Id, UserPromptOutcome.Interrupted, []);
        if (run.Kind == BackgroundAssistantChatKindPolicy.AssistantKind && !assistant.IsUserAvailableForReview())
            return unanswerable;
        // Nobody to ask: a background run, or one already on its way out. Answered at once rather
        // than waited out, so a subtask reports what it could not decide instead of stalling on it.
        if (!run.Interactive && (request.Presentation != "overlay" || run.ChatId == Guid.Empty
                || !run.OverlayPromptsAllowed)) return unanswerable;

        var completion = new TaskCompletionSource<UserPromptResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        Runtime runtime;
        using (await synchronization.EnterAsync(run.ChatId, cancellationToken))
        {
            if (!TryGetOwnRuntime(new RunKey(run.ProjectId, run.ChatId, run.BranchId), out runtime!)
                || runtime.Cancellation?.IsCancellationRequested != false)
                return unanswerable;
            runtime.PendingPrompt = prompt;
            runtime.Prompt = completion;
            runtime.State.Append("");
            await SaveAsync(runtime, await chats.GetAsync(run.ProjectId, run.ChatId, cancellationToken), cancellationToken);
        }

        try
        {
            return await completion.Task.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            // Walking away is not refusing. The model is told there is no answer and carries on
            // choosing for itself, which is what it would have done had it never asked.
            return new UserPromptResponse(prompt.Id, UserPromptOutcome.Expired, []);
        }
        finally
        {
            using var lease = await synchronization.EnterAsync(run.ChatId, CancellationToken.None);
            if (runtime.PendingPrompt?.Id == prompt.Id)
            {
                runtime.PendingPrompt = null;
                runtime.Prompt = null;
                runtime.State.Append("");
                await SaveAsync(runtime, await chats.GetAsync(run.ProjectId, run.ChatId, CancellationToken.None),
                    CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Delivers an answer to the question a run is waiting on. Stale answers are refused rather
    /// than applied: a card left open in a second window names a prompt that is no longer current,
    /// and answering the question that replaced it is not what that click meant.
    /// </summary>
    public async Task<bool> AnswerPromptAsync(Guid projectId, Guid chatId, Guid branchId,
        UserPromptResponse response, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(response);
        using var lease = await synchronization.EnterAsync(chatId, token);
        if (!TryGetOwnRuntime(new RunKey(projectId, chatId, branchId), out var runtime)
            || runtime.PendingPrompt?.Id != response.PromptId)
            return false;
        return runtime.Prompt?.TrySetResult(response) == true;
    }

    /// <summary>
    /// Records a call starting, progressing, or ending. Only the start and the end touch storage:
    /// a progress report changes nothing durable, so it updates the snapshot and publishes, and is
    /// throttled the same way streamed text is — a chatty server must not turn into disk traffic.
    /// </summary>
    private async Task ReportToolActivityAsync(Runtime runtime, ToolActivity? activity, CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(runtime.State.ChatId, token);
        if (activity is null)
        {
            runtime.ActiveTools.Clear();
            // The file tool has returned, so its effects can be shown while the model continues.
            runtime.WorkspaceChanges = await workspace.SnapshotAsync(WorkspaceKey(runtime), token);
            runtime.State.Append("");
            await SaveAsync(runtime, await chats.GetHeaderAsync(runtime.State.ProjectId, runtime.State.ChatId, token), token);
            return;
        }

        var started = runtime.ActiveTools.TryGetValue(activity.CallId, out var existing);
        var invocation = new ActiveToolInvocation(activity.CallId, activity.Name, activity.Arguments,
            started ? existing!.StartedAt : clock.UtcNow, activity.Progress, activity.Total, activity.Message);
        runtime.ActiveTools[activity.CallId] = invocation;

        if (!started)
        {
            runtime.LastProgressPublished = clock.UtcNow;
            runtime.State.Append("");
            await SaveAsync(runtime, await chats.GetHeaderAsync(runtime.State.ProjectId, runtime.State.ChatId, token), token);
            return;
        }

        if (clock.UtcNow - runtime.LastProgressPublished < ProgressPublishInterval) return;
        runtime.LastProgressPublished = clock.UtcNow;
        runtime.Snapshot = runtime.Snapshot with { ActiveTools = runtime.ActiveTools.Values.ToArray() };
        Publish();
    }

    private static readonly TimeSpan ProgressPublishInterval = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// Mirrors the model step in flight into the snapshot. Nothing here touches storage: a draft
    /// is either replaced by what the step becomes or discarded with it. A reset is not published
    /// on its own — the save that follows it (the preamble landing, the answer arriving) carries
    /// it, so the text changes hands in one publication.
    /// </summary>
    private async Task ReportDraftAsync(Runtime runtime, string? chunk, CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(runtime.State.ChatId, token);
        if (chunk is null)
        {
            runtime.Draft.Clear();
            runtime.DraftToolCall = null;
            return;
        }

        runtime.Draft.Append(chunk);
        if (clock.UtcNow - runtime.LastDraftPublished < ProgressPublishInterval) return;
        runtime.LastDraftPublished = clock.UtcNow;
        runtime.Snapshot = runtime.Snapshot with { DraftContent = runtime.DraftContent };
        Publish();
    }

    /// <summary>
    /// Publishes at once, unlike the prose: the start of a call is one event, and the transcript
    /// uses it to stop presenting the text before it as a possible answer.
    /// </summary>
    private async Task ReportDraftToolCallAsync(Runtime runtime, string name, CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(runtime.State.ChatId, token);
        if (runtime.DraftToolCall == name) return;
        runtime.DraftToolCall = name;
        runtime.LastDraftPublished = clock.UtcNow;
        runtime.Snapshot = runtime.Snapshot with { DraftContent = runtime.DraftContent, DraftToolCall = name };
        Publish();
    }

    private async Task ReportContextAsync(Runtime runtime, ContextUsage usage, CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(runtime.State.ChatId, token);
        runtime.Context = usage;
        runtime.Snapshot = runtime.Snapshot with { Context = usage };
        Publish();
    }

    private async Task ReportTokenUsageAsync(Runtime runtime, TokenUsageRecord record, CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(runtime.State.ChatId, token);
        if (record.TurnId is not { } turnId) return;
        runtime.TurnRecords.Add(record);
        runtime.TurnUsage = new TurnTokenUsage(turnId, runtime.State.BranchId, runtime.TurnRecords[0].At,
            usageAggregator.Total(runtime.TurnRecords),
            usageAggregator.Group(runtime.TurnRecords, item => item.Purpose.ToString()),
            usageAggregator.AnswerModels(runtime.TurnRecords));
        runtime.Snapshot = runtime.Snapshot with { TurnUsage = runtime.TurnUsage };
        Publish();
    }

    /// <summary>
    /// Records the moment a continued run starts as the chat's activity, like the failure that
    /// ended its previous attempt. A background run the sidebar does not list is left out, and a
    /// failure to mark the moment never fails the run itself.
    /// </summary>
    private async Task<ChatDetails> MarkResumedActivityAsync(Runtime runtime, ChatDetails chat, CancellationToken token)
    {
        try { return await chatMutations.MarkActivityCoreAsync(runtime.State.ProjectId, runtime.State.ChatId, token) ?? chat; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or Domain.Common.DomainException) { return chat; }
    }

    private async Task ReportTransportActivityAsync(Runtime runtime, ChatTransportWait? wait, CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(runtime.State.ChatId, token);
        runtime.Wait = wait is null ? null : new ChatRunWait(ChatRunWaitKind.RateLimit, wait.RetryAt, wait.Attempt);
        runtime.State.Append("");
        await SaveAsync(runtime, null, token);
    }

    private static WorkspaceRunKey WorkspaceKey(Runtime runtime) =>
        new(runtime.State.ProjectId, runtime.State.ChatId, runtime.State.BranchId);

    private async Task PersistToolMessageAsync(Runtime runtime, ChatCompletionMessage message, CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(runtime.State.ChatId, token);
        var chat = await chats.GetHeaderAsync(runtime.State.ProjectId, runtime.State.ChatId, token)
            ?? throw new InvalidOperationException("Chat not found.");
        var baseRevision = chat.Revision;
        var id = ids.Create();
        chat = await chatMutations.AppendMessageCoreAsync(chat.ProjectId, chat.Id,
            new AppendChatMessageRequest(id, runtime.ToolHead, message.Role, message.Content, chat.Revision,
                BranchId: runtime.State.BranchId, ToolCalls: message.ToolCalls, ToolCallId: message.ToolCallId,
                EffectUnknown: message.EffectUnknown),
            RetainedMessageIds(chat.Id), token)
            ?? throw new InvalidOperationException("Tool history conflict.");
        TrackMessage(runtime, baseRevision, chat, id);
        runtime.ToolHead = id;
        if (runtime.State.Status == RunStatus.Generating)
        {
            runtime.State.Start();
        }
        await SaveAsync(runtime, chat, token);
    }

    // The open chat takes the run's messages from its snapshots. The question and the answer are
    // carried as well as the tool steps: a message missing from the tail made the client fetch the
    // whole transcript at the start and at the end of every turn, and redraw all of it.
    // A tool's output goes without its body, as in the transcript: the page loads it when the step is
    // opened. A file read sent in full was hundreds of kilobytes for the page to parse on the thread
    // that also handles typing, for a step that is folded away.
    private static void TrackMessage(Runtime runtime, long baseRevision, ChatDetails chat, Guid messageId)
    {
        var message = chat.Messages.Single(item => item.Id == messageId);
        if (message.Role == "Tool" && message.Content.Length > 0)
            message = message with { Content = string.Empty, ContentOmitted = true };
        runtime.TrackMessage(baseRevision, chat.Revision, message, RecentMessageCapacity);
    }

    private static Guid ResumeHead(ChatDetails chat, Guid branchId, Guid userId)
    {
        var head = chat.Branches?.SingleOrDefault(branch => branch.Id == branchId)?.HeadMessageId;
        if (head is null) return userId;
        var byId = chat.Messages.ToDictionary(message => message.Id);
        var visited = new HashSet<Guid>();
        var cursor = head;
        while (cursor is { } id && visited.Add(id) && byId.TryGetValue(id, out var message))
        {
            if (id == userId) return head.Value;
            if (message.StartsTurn) break;
            cursor = message.ParentId;
        }
        return userId;
    }

    private static Guid? ResolveParent(ChatDetails chat, Guid branchId, QueuedRunMessage queued)
    {
        var branch = chat.Branches?.SingleOrDefault(item => item.Id == branchId);
        if (queued.ReplaceSourceId is { } sourceId)
        {
            if (branch is null) throw new RunDispatchException(RunFailureKind.BranchDeleted, "The target branch was deleted.");
            if (queued.ExpectedBranchRevision is { } revision && branch.Revision != revision)
                throw new RunDispatchException(RunFailureKind.BranchChanged, "The branch changed after the replacement was queued.");
            var source = chat.Messages.SingleOrDefault(message => message.Id == sourceId)
                ?? throw new RunDispatchException(RunFailureKind.ParentMissing, "The replacement source no longer exists.");
            if (!IsAncestor(chat, branch.HeadMessageId, sourceId))
                throw new RunDispatchException(RunFailureKind.BranchChanged, "The replacement source is no longer on the target branch.");
            return source.ParentId;
        }

        return queued.ParentMode switch
        {
            Domain.Runs.MessageParentMode.Root => null,
            Domain.Runs.MessageParentMode.BranchHead => ResolveBranchHead(branch),
            Domain.Runs.MessageParentMode.Explicit => ResolveExplicitParent(chat, branchId, queued),
            _ => throw new RunDispatchException(RunFailureKind.ParentMissing, "The queued parent mode is invalid.")
        };
    }

    private static Guid? ResolveBranchHead(ChatBranchView? branch)
    {
        if (branch is null) throw new RunDispatchException(RunFailureKind.BranchDeleted, "The target branch was deleted.");
        return branch.HeadMessageId;
    }

    private static Guid? ResolveExplicitParent(ChatDetails chat, Guid branchId, QueuedRunMessage queued)
    {
        var parent = queued.ParentMessageId
            ?? throw new RunDispatchException(RunFailureKind.ParentMissing, "The queued message has no explicit parent.");
        if (chat.Messages.All(message => message.Id != parent))
            throw new RunDispatchException(RunFailureKind.ParentMissing, "The queued message parent no longer exists.");
        if (queued.ParentBranchId is { } parentBranchId)
        {
            var parentBranch = chat.Branches?.SingleOrDefault(branch => branch.Id == parentBranchId)
                ?? throw new RunDispatchException(RunFailureKind.BranchDeleted, "The parent branch was deleted.");
            if (!IsAncestor(chat, parentBranch.HeadMessageId, parent))
                throw new RunDispatchException(RunFailureKind.BranchChanged, "The queued parent no longer belongs to its branch.");
            return parent;
        }
        // A queued ordinary message from an older build may still carry an explicit parent: it is
        // valid only while that parent is still the head of the branch it is delivered to.
        return ResolveOrdinaryParent(chat, branchId, parent);
    }

    /// <summary>
    /// A message that is neither a fork nor a replacement always joins the head of its branch. A
    /// queued command naming anything else was left by an older build and cannot be delivered as
    /// it stands, so it is reported as a changed branch rather than failing the domain invariant
    /// later as an unknown error.
    /// </summary>
    private static Guid? ResolveOrdinaryParent(ChatDetails chat, Guid branchId, Guid? parent)
    {
        var branch = chat.Branches?.SingleOrDefault(branch => branch.Id == branchId)
            ?? throw new RunDispatchException(RunFailureKind.BranchDeleted, "The target branch was deleted.");
        if (branch.HeadMessageId != parent)
            throw new RunDispatchException(RunFailureKind.BranchChanged, "The queued message parent is no longer the branch head.");
        return parent;
    }

    private static bool IsAncestor(ChatDetails chat, Guid? headId, Guid messageId)
    {
        var byId = chat.Messages.ToDictionary(message => message.Id);
        var visited = new HashSet<Guid>();
        var cursor = headId;
        while (cursor is { } id && visited.Add(id) && byId.TryGetValue(id, out var message))
        {
            if (id == messageId) return true;
            cursor = message.ParentId;
        }
        return false;
    }

    /// <summary>
    /// What a failed run says about itself. A message the application itself wrote — a missing
    /// branch, a refused endpoint — stands on its own. A fault from anywhere else does not: "Object
    /// reference not set to an instance of an object" names neither the fault nor its origin, so the
    /// type and the first frame of this assembly's own stack are added. Without them such a failure
    /// can only be investigated by guessing, which is how it went the last time one happened.
    /// </summary>
    private static string Describe(Exception error) => error switch
    {
        RunDispatchException or InvalidOperationException or ArgumentException or HttpRequestException
            or Domain.Common.DomainException => error.Message,
        OperationCanceledException => $"The turn was cancelled by something other than Stop ({error.Message}){Origin(error)}",
        _ => $"{error.GetType().Name}: {error.Message}{Origin(error)}",
    };

    private static string Origin(Exception error)
    {
        var frame = (error.StackTrace ?? string.Empty)
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("at AI.", StringComparison.Ordinal));
        return frame is null ? string.Empty : $" ({frame[3..]})";
    }

    private static RunFailureKind FailureKind(Exception error) => error switch
    {
        RunDispatchException dispatch => dispatch.FailureKind,
        ContextWindowExceededException => RunFailureKind.ContextWindow,
        IOException or UnauthorizedAccessException => RunFailureKind.Storage,
        _ => RunFailureKind.Transient
    };

    private static Guid ReplyId(Guid messageId) => DerivedId($"assistant:{messageId:N}");

    /// <summary>
    /// Id of the truncated answer an interrupted attempt leaves behind. Deliberately different
    /// from <see cref="ReplyId"/>: the "this command already has its reply, treat it as done"
    /// check keys on the full answer, and a partial one must never satisfy it. Deterministic, so
    /// committing the same interrupted attempt twice cannot produce two messages.
    /// </summary>
    private static Guid PartialReplyId(Guid messageId) => DerivedId($"assistant-partial:{messageId:N}");

    private static Guid DerivedId(string seed)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>
    /// Persists whatever the model had produced before the attempt was cut short, as an
    /// incomplete assistant message. Without it the text simply disappeared when a run was
    /// stopped or failed, and the user message was left in the transcript with nothing under it.
    /// Never allowed to throw: it runs from the worker's own failure path, where the error that
    /// got us here is the one worth reporting.
    /// </summary>
    private async Task CommitPartialAnswerAsync(Runtime runtime)
    {
        // Whitespace is not an answer: a message made of it is refused by the domain, so there is
        // nothing to keep and nothing to report.
        if (runtime.ActiveMessageId is not { } active) return;
        var partialContent = runtime.State.StreamingContent;
        if (string.IsNullOrWhiteSpace(partialContent)) return;
        if (_maintenance.ContainsKey(runtime.State.ChatId) || _deletingProjects.ContainsKey(runtime.State.ProjectId)) return;
        try
        {
            var chat = await chats.GetAsync(runtime.State.ProjectId, runtime.State.ChatId, CancellationToken.None);
            if (chat is null || chat.Messages.All(message => message.Id != active)) return;
            var partialId = PartialReplyId(active);
            if (chat.Messages.Any(message => message.Id == partialId))
            {
                runtime.State.ClearStreaming();
                return;
            }
            var appended = await chatMutations.AppendMessageCoreAsync(chat.ProjectId, chat.Id,
                new AppendChatMessageRequest(partialId, runtime.ToolHead ?? active, "Assistant",
                    partialContent, chat.Revision, IsIncomplete: true,
                    BranchId: runtime.State.BranchId), RetainedMessageIds(chat.Id), CancellationToken.None);
            if (appended is not null)
            {
                runtime.State.ClearStreaming();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or Domain.Common.DomainException) { }
    }

    private async Task SaveAsync(Runtime runtime, ChatDetails? chat, CancellationToken token)
    {
        await repository.SaveAsync(runtime.State, token);
        var previous = runtime.Snapshot;
        runtime.Snapshot = snapshots.Create(runtime.State, chat, runtime.ActiveMessageId, previous) with
        {
            PendingApproval = runtime.PendingApproval,
            PendingPrompt = runtime.PendingPrompt,
            ActiveTools = runtime.ActiveTools.Values.ToArray(),
            WorkspaceChanges = runtime.WorkspaceChanges,
            Wait = runtime.Wait,
            MessageDelta = runtime.MessageDelta,
            DraftContent = runtime.DraftContent,
            DraftToolCall = runtime.DraftToolCall,
            Context = runtime.Context,
            TurnUsage = runtime.TurnUsage
        };
        assistant.ObserveRun(previous, runtime.Snapshot, chat);
        if (chat is not null)
            foreach (var other in _runtimes.Values.Where(item => item.State.ChatId == chat.Id && item != runtime))
                other.Snapshot = snapshots.RefreshChat(other.Snapshot, chat);
        Publish();
    }

    public async Task DeleteProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        foreach (var chatId in _runtimes.Keys.Where(key => key.ProjectId == projectId).Select(key => key.ChatId).Distinct())
            await RemoveAsync(projectId, chatId, null, cancellationToken);
        await repository.DeleteProjectAsync(projectId, cancellationToken);
        await resources.DeleteProjectAsync(projectId, cancellationToken);
        await reviews.DeleteProjectAsync(projectId, cancellationToken);
        await memory.DeleteProjectAsync(projectId, cancellationToken);
        await skillCatalog.DeleteProjectAsync(projectId, cancellationToken);
        await projectInstructions.DeleteProjectAsync(projectId, cancellationToken);
        temporaryDirectory.DeleteProject(projectId);
    }

    public async Task<ChatDeleteResult> DeleteChatAsync(Guid projectId, Guid chatId, long revision, CancellationToken cancellationToken)
    {
        if (!_maintenance.TryAdd(chatId, 0)) throw new InvalidOperationException("Chat is being changed.");
        try
        {
            var chat = await chats.GetAsync(projectId, chatId, cancellationToken);
            if (chat is null) return new ChatDeleteResult(false, 0);
            if (chat.Revision != revision) return new ChatDeleteResult(false, chat.Revision);
            await PauseWorkersAsync(projectId, chatId, cancellationToken);
            var result = await chatMutations.DeleteAsync(projectId, chatId, revision, cancellationToken);
            if (result.IsDeleted)
            {
                await RemoveAsync(projectId, chatId, null, CancellationToken.None);
                await scheduleStore.DeleteExceptAsync(projectId, chatId, null, CancellationToken.None);
                await reviews.DeleteChatAsync(projectId, chatId, CancellationToken.None);
                temporaryDirectory.DeleteChat(projectId, chatId);
                foreach (var id in branchIds.Collect(chat).Append(chatId).Distinct())
                    await browsers.DeleteAsync(projectId, chatId, id);
            }
            return result;
        }
        finally { _maintenance.TryRemove(chatId, out _); }
    }

    public async Task<ChatBranchDeleteResult> DeleteBranchAsync(Guid projectId, Guid chatId, Guid branchId, long revision, CancellationToken cancellationToken)
    {
        if (!_maintenance.TryAdd(chatId, 0)) throw new InvalidOperationException("Chat is being changed.");
        try
        {
            var chat = await chats.GetAsync(projectId, chatId, cancellationToken);
            if (chat is null) return new ChatBranchDeleteResult(false, 0, null, null);
            if (chat.Revision != revision) return new ChatBranchDeleteResult(false, chat.Revision, null, null);
            await PauseBranchWorkerAsync(projectId, chatId, branchId, cancellationToken);
            var retainedMessages = RetainedMessageIds(chatId, excludedBranchId: branchId);
            var result = await chatMutations.DeleteBranchAsync(projectId, chatId, branchId, revision, retainedMessages, cancellationToken);
            if (!result.IsDeleted)
            {
                return result;
            }

            var latest = await chats.GetAsync(projectId, chatId, CancellationToken.None);
            var retained = branchIds.Collect(latest!);
            await browsers.DeleteAsync(projectId, chatId, branchId);
            foreach (var runtime in _runtimes.Values.Where(item => item.State.ChatId == chatId && !retained.Contains(item.State.BranchId)))
                runtime.State.Clear();
            await RemoveAsync(projectId, chatId, retained, CancellationToken.None);
            await scheduleStore.DeleteExceptAsync(projectId, chatId, retained, CancellationToken.None);
            return result;
        }
        finally { _maintenance.TryRemove(chatId, out _); }
    }

    public async Task<ProjectDeleteResult> DeleteProjectAsync(Guid projectId, long revision, CancellationToken cancellationToken)
    {
        if (!_deletingProjects.TryAdd(projectId, 0)) throw new InvalidOperationException("Project is being changed.");
        try
        {
            var project = await projects.GetAsync(projectId, cancellationToken);
            if (project is null) return ProjectDeleteResult.NotFound();
            if (project.Revision != revision) return ProjectDeleteResult.Conflict(project.Revision);
            var projectChats = await chats.ListAsync(projectId, cancellationToken);
            if (project.IdeWorkspaceRoot is not null && projectChats.Count > 0)
                return ProjectDeleteResult.WorkspaceBound(project.Revision);
            foreach (var chat in projectChats) await PauseWorkersAsync(projectId, chat.Id, cancellationToken);
            var result = await projects.DeleteAsync(projectId, revision, cancellationToken);
            if (result.IsDeleted) await DeleteProjectAsync(projectId, CancellationToken.None);
            return result;
        }
        finally { _deletingProjects.TryRemove(projectId, out _); }
    }

    private async Task PauseWorkersAsync(Guid projectId, Guid chatId, CancellationToken token)
    {
        Task[] workers;
        using (await synchronization.EnterAsync(chatId, token))
        {
            var runtimes = _runtimes.Values.Where(item => item.State.ProjectId == projectId && item.State.ChatId == chatId).ToArray();
            foreach (var runtime in runtimes)
            {
                runtime.ResumeRequested = false;
                if (runtime.Cancellation is { } cancellation)
                {
                    await cancellation.CancelAsync();
                }

                if (runtime.Worker is not null) runtime.State.Pause();
            }
            workers = runtimes.Select(runtime => runtime.Worker ?? Task.CompletedTask).ToArray();
        }
        await Task.WhenAll(workers).WaitAsync(token);
    }

    /// <summary>
    /// Cancels whatever the branch is generating and waits for its worker to unwind, so a caller
    /// about to rewrite the queue sees a settled run: truncated answer committed, no active
    /// command, no worker about to write over the change. Does nothing when the operation has
    /// already been applied, so a resubmitted request cannot stop a run a second time.
    /// </summary>
    private async Task InterruptBranchAsync(Guid projectId, Guid chatId, Guid branchId, Guid operationId, CancellationToken token)
    {
        Task worker;
        using (await synchronization.EnterAsync(chatId, token))
        {
            if (!TryGetOwnRuntime(new RunKey(projectId, chatId, branchId), out var runtime)) return;
            if (operationId != Guid.Empty && runtime.State.Operations.Contains(operationId)) return;
            runtime.ResumeRequested = false;
            if (runtime.Cancellation is { } cancellation) await cancellation.CancelAsync();
            if (runtime.Worker is not null) runtime.State.Pause();
            worker = runtime.Worker ?? Task.CompletedTask;
        }
        await worker.WaitAsync(token);
    }

    /// <summary>
    /// Waits for a branch that is being stopped to finish stopping. A branch that is not being
    /// stopped is left alone, generating or not.
    /// </summary>
    private async Task AwaitStopAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken token)
    {
        Task worker;
        using (await synchronization.EnterAsync(chatId, token))
        {
            if (!TryGetOwnRuntime(new RunKey(projectId, chatId, branchId), out var runtime)
                || runtime.Cancellation is not { IsCancellationRequested: true }
                || runtime.Worker is not { } running) return;
            worker = running;
        }
        await worker.WaitAsync(token);
    }

    private async Task InterruptMessageAsync(Guid projectId, Guid chatId, Guid branchId, Guid messageId, Guid operationId, CancellationToken token)
    {
        Task worker;
        using (await synchronization.EnterAsync(chatId, token))
        {
            if (!TryGetOwnRuntime(new RunKey(projectId, chatId, branchId), out var runtime)
                || runtime.ActiveMessageId != messageId
                || operationId != Guid.Empty && runtime.State.Operations.Contains(operationId)) return;
            runtime.ResumeRequested = false;
            if (runtime.Cancellation is { } cancellation) await cancellation.CancelAsync();
            if (runtime.Worker is not null) runtime.State.Pause();
            worker = runtime.Worker ?? Task.CompletedTask;
        }
        await worker.WaitAsync(token);
    }

    private async Task PauseBranchWorkerAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken token)
    {
        Task worker;
        using (await synchronization.EnterAsync(chatId, token))
        {
            if (!TryGetOwnRuntime(new RunKey(projectId, chatId, branchId), out var runtime)) return;
            runtime.ResumeRequested = false;
            if (runtime.Cancellation is { } cancellation) await cancellation.CancelAsync();
            if (runtime.Worker is not null) runtime.State.Pause();
            worker = runtime.Worker ?? Task.CompletedTask;
        }
        await worker.WaitAsync(token);
    }
    public Task DeleteChatAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken) => RemoveAsync(projectId, chatId, null, cancellationToken);
    public Task ReconcileChatAsync(Guid projectId, Guid chatId, IReadOnlySet<Guid> branchIds, CancellationToken cancellationToken) => RemoveAsync(projectId, chatId, branchIds, cancellationToken);

    private async Task RemoveAsync(Guid projectId, Guid chatId, IReadOnlySet<Guid>? retained, CancellationToken token)
    {
        Runtime[] removed;
        using (await synchronization.EnterAsync(chatId, token))
        {
            removed = _runtimes.Where(item => item.Key.ProjectId == projectId && item.Key.ChatId == chatId
                && (retained is null || !retained.Contains(item.Key.BranchId) && item.Value.State.Queue.Count == 0)).Select(item => item.Value).ToArray();
            foreach (var runtime in removed)
            {
                // ReSharper disable once InvertIf
                if (runtime.Cancellation is { } cancellation)
                {
                    await cancellation.CancelAsync();
                    runtime.State.Pause();
                }
            }
        }
        await Task.WhenAll(removed.Select(runtime => runtime.Worker ?? Task.CompletedTask));
        using (await synchronization.EnterAsync(chatId, token))
        {
            foreach (var runtime in removed) _runtimes.TryRemove(new RunKey(projectId, chatId, runtime.State.BranchId), out _);
            if (retained is null) await repository.DeleteChatAsync(projectId, chatId, token);
            else await repository.DeleteExceptAsync(projectId, chatId,
                _runtimes.Keys.Where(key => key.ProjectId == projectId && key.ChatId == chatId).Select(key => key.BranchId).ToHashSet(), token);
            Publish();
        }
    }

    private async Task AppendAnswerAsync(Runtime runtime, string content, CancellationToken token)
    {
        using var lease = await synchronization.EnterAsync(runtime.State.ChatId, token);
        runtime.State.Append(content);
        if (clock.UtcNow - runtime.LastPublished >= TimeSpan.FromMilliseconds(150))
        {
            runtime.LastPublished = clock.UtcNow;
            // Streaming changes only the run state. Re-reading every immutable message node merely
            // to preserve chat metadata made large chats hit storage several times per second.
            await SaveAsync(runtime, null, token);
        }
    }

    /// <summary>What a turn of a queued run reports, applied to that run's state and published.</summary>
    private sealed class RunSink(ChatRunDispatcher owner, Runtime runtime, Guid turnId) : IAgentRunSink
    {
        public Task<bool> NeedsTeamReportAsync(CancellationToken token) =>
            owner.NeedsTeamReportAsync(runtime, turnId, token);

        public Task PersistAsync(ChatCompletionMessage message, CancellationToken cancellationToken) =>
            owner.PersistToolMessageAsync(runtime, message, cancellationToken);

        public Task TextAsync(string text, CancellationToken cancellationToken) =>
            owner.AppendAnswerAsync(runtime, text, cancellationToken);

        public Task ActivityAsync(ToolActivity? activity, CancellationToken cancellationToken) =>
            owner.ReportToolActivityAsync(runtime, activity, cancellationToken);

        public Task TransportAsync(ChatTransportWait? wait, CancellationToken cancellationToken) =>
            owner.ReportTransportActivityAsync(runtime, wait, cancellationToken);

        public Task<ToolApprovalAction> ApproveAsync(AgentTool tool, string arguments, long timeoutMilliseconds,
            ToolCallPosition position, CancellationToken cancellationToken) =>
            owner.ApproveAsync(runtime, tool, arguments, timeoutMilliseconds, position, cancellationToken);

        public Task DraftAsync(string? content, CancellationToken cancellationToken) =>
            owner.ReportDraftAsync(runtime, content, cancellationToken);

        public Task ContextUsageAsync(ContextUsage usage, CancellationToken cancellationToken) =>
            owner.ReportContextAsync(runtime, usage, cancellationToken);

        public Task DraftToolCallAsync(string name, CancellationToken cancellationToken) =>
            owner.ReportDraftToolCallAsync(runtime, name, cancellationToken);

        public Task<IReadOnlyList<ChatCompletionMessage>> TakeAsidesAsync(CancellationToken cancellationToken) =>
            owner.TakeAsidesIntoTurnAsync(runtime, cancellationToken);

        public Task StalledAsync(string report, CancellationToken cancellationToken) =>
            owner.ReportToLeadAsync(runtime, "Stopped: several steps in a row produced nothing new.\n\n" + report,
                cancellationToken);

        public CancellationToken JoinSignal => runtime.JoinSignal.Token;
    }

    private sealed record Subscriber(UserId User, Channel<IReadOnlyList<ChatRunSnapshot>> Channel);

    private ChatRunSnapshot[] Snapshots(UserId user) =>
        _runtimes.Values.Where(runtime => runtime.User == user).Select(runtime => runtime.Snapshot).ToArray();

    /// <summary>
    /// The run with <paramref name="key"/> when it belongs to the current user. Run ids are unique, so
    /// another user's run is only ever reached by naming its ids; it answers as absent.
    /// </summary>
    private bool TryGetOwnRuntime(RunKey key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out Runtime runtime) =>
        _runtimes.TryGetValue(key, out runtime) && runtime.User == users.Current;

    private void Publish()
    {
        lock (_publicationLock)
        {
            // Each subscriber sees only its own user's runs; the list is built once per user.
            var byUser = new Dictionary<UserId, ChatRunSnapshot[]>();
            foreach (var subscriber in _subscribers.Values)
            {
                if (!byUser.TryGetValue(subscriber.User, out var snapshot))
                    byUser[subscriber.User] = snapshot = Snapshots(subscriber.User);
                subscriber.Channel.Writer.TryWrite(snapshot);
            }
        }
    }

    private HashSet<Guid> RetainedMessageIds(Guid chatId, Guid? committingMessageId = null, Guid? excludedBranchId = null) =>
        _runtimes.Values
            .Where(item => item.State.ChatId == chatId && item.State.BranchId != excludedBranchId)
            .SelectMany(item => item.State.Queue.SelectMany(message =>
                {
                    var committed = message.Stage == QueuedRunStage.UserCommitted || message.Id == committingMessageId;
                    return new[]
                    {
                        message.ParentMessageId,
                        committed ? message.Id : message.ReplaceSourceId
                    };
                })
                .Append(item.ToolHead))
            .OfType<Guid>().ToHashSet();

    private static ChatRunState Clone(ChatRunState state) => ChatRunState.Restore(state.ProjectId, state.ChatId, state.BranchId,
        state.Status, state.StreamingContent, state.Error, state.FailureKind, state.HasUnreadResponse, state.Revision,
        state.Queue.ToArray(), state.Operations.ToArray(), state.Interruption);

    private sealed class Runtime(ChatRunState state, UserId user, ChatRunSnapshot snapshot)
    {
        private readonly Queue<ChatMessageAppend> _recentMessages = new();
        public ChatRunState State { get; set; } = state;
        /// <summary>
        /// Whose run this is, fixed when the runtime is created: its worker and reports run for this
        /// user whichever flow happens to start them.
        /// </summary>
        public UserId User { get; } = user;
        public ChatRunSnapshot Snapshot { get; set; } = snapshot;
        public Guid? ToolHead { get; set; }
        public ToolApproval? PendingApproval { get; set; }
        public TaskCompletionSource<ToolApprovalAction>? Approval { get; set; }
        public UserPrompt? PendingPrompt { get; set; }
        public TaskCompletionSource<UserPromptResponse>? Prompt { get; set; }
        /// <summary>Live tool calls, keyed by call id. A list, so parallel calls need no contract change.</summary>
        public Dictionary<string, ActiveToolInvocation> ActiveTools { get; } = [];

        /// <summary>When the last progress-only update was published, for throttling.</summary>
        public DateTimeOffset LastProgressPublished { get; set; }

        /// <summary>The current turn's live change set; the final copy is stored on its reply.</summary>
        public WorkspaceChangeSet? WorkspaceChanges { get; set; }
        public Task? Worker { get; set; }
        public CancellationTokenSource? Cancellation { get; set; }
        /// <summary>Cancelled when a message is waiting to join the turn in flight; renewed once it has.</summary>
        public CancellationTokenSource JoinSignal { get; set; } = new();
        public Guid? ActiveMessageId { get; set; }
        public bool ResumeRequested { get; set; }
        public DateTimeOffset LastPublished { get; set; }
        public ChatRunWait? Wait { get; set; }
        /// <summary>The last measured context of this branch; kept in memory only.</summary>
        public ContextUsage? Context { get; set; }
        /// <summary>The requests of the current or last turn, as they were measured; kept in memory only.</summary>
        public List<TokenUsageRecord> TurnRecords { get; } = [];
        public TurnTokenUsage? TurnUsage { get; set; }

        /// <summary>The prose of the model step in flight; never persisted.</summary>
        public System.Text.StringBuilder Draft { get; } = new();
        public DateTimeOffset LastDraftPublished { get; set; }
        /// <summary>The tool the step in flight has started to call; cleared with the draft.</summary>
        public string? DraftToolCall { get; set; }
        public string? DraftContent => Draft.Length == 0 ? null : Draft.ToString();

        public ChatMessageDelta? MessageDelta => _recentMessages.Count == 0
            ? null
            : new ChatMessageDelta(_recentMessages.ToArray());

        public void TrackMessage(long baseRevision, long revision, ChatMessageView message, int capacity)
        {
            if (_recentMessages.TryPeek(out _) && _recentMessages.Last().Revision != baseRevision)
                _recentMessages.Clear();
            _recentMessages.Enqueue(new ChatMessageAppend(baseRevision, revision, message));
            while (_recentMessages.Count > capacity) _recentMessages.Dequeue();
        }
    }

    private readonly record struct RunKey(Guid ProjectId, Guid ChatId, Guid BranchId);
}
