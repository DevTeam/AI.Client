namespace AI.Application.Runs;

using Contracts.Chats;
using Contracts.Runs;
using Domain.Runs;

public interface IChatRunSnapshotProjector
{
    ChatRunSnapshot Create(ChatRunState state, ChatDetails? chat, Guid? activeMessageId = null, ChatRunSnapshot? previous = null);

    ChatRunSnapshot RefreshChat(ChatRunSnapshot snapshot, ChatDetails chat);
}
