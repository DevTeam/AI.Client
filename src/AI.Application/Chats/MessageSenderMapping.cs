namespace AI.Application.Chats;

using Contracts.Chats;
using Domain.Chats;

internal static class MessageSenderMapping
{
    public static MessageSender? ToContract(ChatMessageSender? sender) =>
        sender is null ? null : new MessageSender(sender.ChatId, sender.BranchId, sender.Intent, sender.ProjectId);
}
