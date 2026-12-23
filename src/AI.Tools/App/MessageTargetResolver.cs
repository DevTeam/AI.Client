namespace AI.Mcp.App;

using AI.Application.Chats;
using AI.Application.Tools;
using AI.Contracts.Chats;

public interface IMessageTargetResolver
{
    Task<(Guid Project, Guid Chat, Guid Branch)> ResolveAsync(ToolRunContext run, RunOperation operation,
        SubmitMode mode, MessageTarget target, Guid? project, Guid? chat, Guid? branch, CancellationToken token);
}

public sealed class MessageTargetResolver(IChatService chats, ITeamAssignmentPolicy assignments) : IMessageTargetResolver
{
    public async Task<(Guid Project, Guid Chat, Guid Branch)> ResolveAsync(ToolRunContext run, RunOperation operation,
        SubmitMode mode, MessageTarget target, Guid? project, Guid? chat, Guid? branch, CancellationToken token)
    {
        if (target == MessageTarget.Explicit)
        {
            if (project is null || chat is null) throw new ArgumentException("Supply projectId and chatId for an explicit target.");
            return (project.Value, chat.Value, branch ?? chat.Value);
        }
        if (target != MessageTarget.Lead || operation != RunOperation.Submit || mode is not (SubmitMode.Send or SubmitMode.Aside))
            throw new ArgumentException("Use target Lead with Submit in Send or Aside mode.");
        if (project is not null || chat is not null || branch is not null)
            throw new ArgumentException("Omit projectId, chatId and branchId with target Lead.");
        if (run.ChatId == Guid.Empty || run.BranchId == run.ChatId ||
            await chats.GetAsync(run.ProjectId, run.ChatId, token) is not { } source ||
            assignments.Lead(source, run.BranchId) is not { } lead)
            throw new ArgumentException("This branch has no team lead.");
        return (run.ProjectId, run.ChatId, lead);
    }
}
