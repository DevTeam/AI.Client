namespace AI.Application.Runs;

using System.Runtime.CompilerServices;
using Chats;
using Contracts.Chats;
using Domain.Runs;
using Projects;

/// <summary>Restores persisted run state after startup, including the chat history its queue still needs.</summary>
public sealed class ChatRunRecovery(IChatRunRepository repository, IChatMutations chatMutations,
    IChatSynchronization synchronization, IClock clock) : IChatRunRecovery
{
    public async IAsyncEnumerable<(ChatRunState State, ChatDetails Chat)> RecoverAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var states = await repository.ListAsync(cancellationToken);
        // One moment for the whole start: the client groups the runs this start took back by it.
        var recoveredAt = clock.UtcNow;
        foreach (var group in states.GroupBy(state => (state.ProjectId, state.ChatId)))
        {
            var (projectId, chatId) = group.Key;
            using var lease = await synchronization.EnterAsync(chatId, cancellationToken);
            // All queues for this chat must contribute anchors before abandoned messages are
            // pruned. This also avoids loading and projecting the same large chat a second time.
            var chat = await chatMutations.LoadForRunRecoveryAsync(projectId, chatId,
                RetainedMessageIdsForRecovery(group), cancellationToken);
            if (chat is null) continue;
            foreach (var state in group)
            {
                var revision = state.Revision;
                state.RecoverAfterRestart(recoveredAt, UnansweredToolName(chat, state.BranchId));
                if (state.Revision != revision) await repository.SaveAsync(state, cancellationToken);
                yield return (state, chat);
            }
        }
    }

    /// <summary>
    /// The tool call the branch's last turn started and never got a result for, by its model-facing
    /// name: what a restart left with an unknown outcome. Walks back from the branch head to the
    /// message that opened the turn.
    /// </summary>
    private static string? UnansweredToolName(ChatDetails chat, Guid branchId)
    {
        if (chat.Branches?.SingleOrDefault(branch => branch.Id == branchId)?.HeadMessageId is not { } head) return null;
        var byId = chat.Messages.ToDictionary(message => message.Id);
        var answered = new HashSet<string>(StringComparer.Ordinal);
        for (var id = (Guid?)head; id is { } current && byId.TryGetValue(current, out var message); id = message.ParentId)
        {
            if (message.ToolCallId is { } callId) answered.Add(callId);
            if (message.ToolCalls?.LastOrDefault(call => !answered.Contains(call.Id)) is { } unanswered) return unanswered.Name;
            if (message.StartsTurn) break;
        }
        return null;
    }

    private static HashSet<Guid> RetainedMessageIdsForRecovery(IEnumerable<ChatRunState> states) =>
        states.SelectMany(state => state.Queue.SelectMany(message => new Guid?[]
            {
                message.ParentMessageId,
                message.Stage == QueuedRunStage.UserCommitted ? message.Id : message.ReplaceSourceId
            }))
            .OfType<Guid>().ToHashSet();
}
