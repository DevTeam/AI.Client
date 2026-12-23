namespace AI.Contracts.Chats;

public interface ITeamAssignmentPolicy
{
    List<ChatMessageView> Chain(Dictionary<Guid, ChatMessageView> byId, Guid? head);
    Guid? Lead(ChatDetails chat, Guid branchId);
    ChatMessageView? Latest(ChatDetails chat, ChatBranchView branch, IReadOnlyList<ChatMessageView> history);
}

public sealed class TeamAssignmentPolicy : ITeamAssignmentPolicy
{
    public Guid? Lead(ChatDetails chat, Guid branchId)
    {
        var member = chat.Branches?.SingleOrDefault(item => item.Id == branchId);
        if (member?.ParentBranchId is not { } parent || parent == branchId) return null;
        var root = chat.Messages.FirstOrDefault(item => item.Id == member.RootMessageId);
        return member.Member is not null || root?.Sender is { Intent.Length: > 0 } sender && From(chat, sender, parent)
            ? parent : null;
    }

    public ChatMessageView? Latest(ChatDetails chat, ChatBranchView branch, IReadOnlyList<ChatMessageView> history)
    {
        if (branch.ParentBranchId is not { } lead) return null;
        return history.SkipWhile(item => item.Id != branch.RootMessageId).LastOrDefault(item =>
            item.Delivery != MessageDelivery.Aside && item.Sender is { } sender && From(chat, sender, lead)
            && (item.Id == branch.RootMessageId || sender.Intent is "decision" or "question" or "answer"));
    }

    private static bool From(ChatDetails chat, MessageSender sender, Guid branchId) =>
        sender.ChatId == chat.Id && sender.BranchId == branchId && (sender.ProjectId ?? chat.ProjectId) == chat.ProjectId;

    public List<ChatMessageView> Chain(Dictionary<Guid, ChatMessageView> byId, Guid? head)
    {
        var chain = new List<ChatMessageView>();
        var visited = new HashSet<Guid>();
        for (var cursor = head; cursor is { } id && visited.Add(id) && byId.TryGetValue(id, out var message);
             cursor = message.ParentId)
            chain.Add(message);
        chain.Reverse();
        return chain;
    }
}
