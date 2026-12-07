namespace AI.Application.Skills;

using System.Text.Json;
using AI.Application.Tools;

/// <summary>The project is the trusted execution scope; parameters select a target within it.</summary>
public sealed record SkillInvocation(string SkillId, Guid ProjectId, JsonElement Parameters, Guid? CurrentChatId = null,
    Guid? CurrentBranchId = null, Guid? BranchTitleId = null, bool UserInitiated = false,
    IReadOnlyList<string>? TargetPaths = null, ToolRunContext? RunContext = null)
{
    public static SkillInvocation AutomaticTitle(Guid projectId, Guid chatId, Guid? branchId = null) =>
        new("chat-rename", projectId, JsonSerializer.SerializeToElement(new { chat_id = chatId, mode = "automatic" }),
            chatId, branchId, branchId);
}
