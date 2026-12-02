namespace AI.Application.Runs;

using Chats;
using Contracts.Chats;
using Contracts.Runs;
using Domain.Runs;
using Resources;

/// <summary>Builds the client view of a run while its caller holds the chat's synchronization lease.</summary>
public sealed class ChatRunSnapshotProjector : IChatRunSnapshotProjector
{
    public ChatRunSnapshot Create(ChatRunState state, ChatDetails? chat, Guid? activeMessageId = null, ChatRunSnapshot? previous = null)
    {
        var branch = chat?.Branches?.SingleOrDefault(item => item.Id == state.BranchId);
        // Keep every queued command, including the active one, so the client sees its actual stage.
        var queue = state.Queue.Select(item => new QueuedChatMessage(item.Id, item.Content, item.CreatedAt,
            ParentMode(item.ParentMode), item.ParentMessageId, Stage(item.Stage),
            ResourceReferences.ToContract(item.Resources), item.IsAside, MessageSenderMapping.ToContract(item.Sender), item.JoinsTurn)).ToArray();
        return new ChatRunSnapshot(state.ProjectId, state.ChatId, state.BranchId,
            (ChatRunStatus)state.Status, state.StreamingContent, queue,
            state.HasUnreadResponse, state.Error, state.Revision, chat?.Revision ?? previous?.ChatRevision ?? 0,
            branch?.HeadMessageId ?? previous?.HeadMessageId,
            FailureCode: FailureCode(state.FailureKind), CanRetry: state.CanRetry,
            BranchRevision: branch?.Revision ?? previous?.BranchRevision ?? 0,
            RecoveryActions: RecoveryActions(state), ActiveMessageId: activeMessageId,
            Kind: chat?.Kind ?? previous?.Kind ?? "conversation",
            InteractionSurface: chat?.InteractionSurface ?? previous?.InteractionSurface ?? "chat",
            ShowInMainRuns: chat?.ShowInMainRuns ?? previous?.ShowInMainRuns ?? true,
            Interruption: state is { Status: RunStatus.Interrupted, Interruption: { RecoveredAt: { } recoveredAt } interruption }
                ? new Contracts.Runs.RunInterruption((Contracts.Runs.RunInterruptionCause)interruption.Cause, recoveredAt,
                    interruption.StoppedAt, interruption.ToolName)
                : null);
    }

    public ChatRunSnapshot RefreshChat(ChatRunSnapshot snapshot, ChatDetails chat)
    {
        var branch = chat.Branches?.SingleOrDefault(item => item.Id == snapshot.BranchId);
        return snapshot with
        {
            ChatRevision = chat.Revision,
            HeadMessageId = branch?.HeadMessageId,
            BranchRevision = branch?.Revision ?? 0
        };
    }

    private static QueuedMessageStage Stage(QueuedRunStage stage) => stage switch
    {
        QueuedRunStage.UserCommitted => QueuedMessageStage.UserCommitted,
        _ => QueuedMessageStage.Prepared
    };

    private static RunRecoveryAction[] RecoveryActions(ChatRunState state)
    {
        if (state.Status is RunStatus.Paused or RunStatus.Interrupted) return [RunRecoveryAction.Resume];
        if (state.Status != RunStatus.Failed) return [];
        var result = new List<RunRecoveryAction>();
        if (state.CanRetry) result.Add(RunRecoveryAction.Retry);
        if (state.Queue.Count > 0)
        {
            if (state.FailureKind is RunFailureKind.ParentMissing or RunFailureKind.BranchChanged)
                result.Add(RunRecoveryAction.Rebase);
            result.Add(RunRecoveryAction.Skip);
        }
        return result.ToArray();
    }

    private static RunFailureCode FailureCode(RunFailureKind kind) => kind switch
    {
        RunFailureKind.None => RunFailureCode.None,
        RunFailureKind.Transient => RunFailureCode.Transient,
        RunFailureKind.BranchChanged => RunFailureCode.BranchChanged,
        RunFailureKind.BranchDeleted => RunFailureCode.BranchDeleted,
        RunFailureKind.ParentMissing => RunFailureCode.ParentMissing,
        RunFailureKind.Storage => RunFailureCode.Storage,
        RunFailureKind.ContextWindow => RunFailureCode.ContextWindow,
        _ => RunFailureCode.Transient
    };

    private static Contracts.Runs.MessageParentMode ParentMode(Domain.Runs.MessageParentMode mode) => mode switch
    {
        Domain.Runs.MessageParentMode.Root => Contracts.Runs.MessageParentMode.Root,
        Domain.Runs.MessageParentMode.Explicit => Contracts.Runs.MessageParentMode.Explicit,
        Domain.Runs.MessageParentMode.BranchHead => Contracts.Runs.MessageParentMode.BranchHead,
        _ => Contracts.Runs.MessageParentMode.BranchHead
    };
}
