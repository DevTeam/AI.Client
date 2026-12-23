namespace AI.Application.Runs;

using Contracts.Chats;
using Contracts.Runs;

public interface ITeamCompletionPolicy
{
    bool NeedsReport(ChatDetails chat, Guid branchId, Guid turnId, ChatRunSnapshot? leadRun);
}

public sealed class TeamCompletionPolicy(ITeamAssignmentPolicy assignments) : ITeamCompletionPolicy
{
    public bool NeedsReport(ChatDetails chat, Guid branchId, Guid turnId, ChatRunSnapshot? leadRun)
    {
        var branch = chat.Branches?.SingleOrDefault(item => item.Id == branchId);
        if (branch?.Member is null || branch.ParentBranchId is not { } leadId) return false;
        var byId = chat.Messages.ToDictionary(item => item.Id);
        var history = assignments.Chain(byId, branch.HeadMessageId);
        var assignment = assignments.Latest(chat, branch, history);
        if (assignment is null || !history.SkipWhile(item => item.Id != turnId).Contains(assignment)) return false;

        bool Report(MessageSender? sender, DateTimeOffset at) =>
            sender is { Intent: "done" or "question" or "blocker" } && sender.ChatId == chat.Id
            && (sender.ProjectId ?? chat.ProjectId) == chat.ProjectId && sender.BranchId == branchId
            && at >= assignment.CreatedAt;

        // A Send can already have woken the lead while its message is still queued.
        if (leadRun?.BranchId == leadId && leadRun.Queue.Any(item => !item.IsAside && Report(item.Sender, item.CreatedAt)))
            return false;
        var head = chat.Branches!.SingleOrDefault(item => item.Id == leadId)?.HeadMessageId;
        return !assignments.Chain(byId, head).Any(item => item.Delivery != MessageDelivery.Aside
            && Report(item.Sender, item.CreatedAt));
    }
}
