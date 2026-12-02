namespace AI.Application.Tools;

using Chat;
using Skills;

public interface IChatAgentInstructions
{
    Task UpsertActiveSkillAsync(ToolRunContext run, IReadOnlyList<ChatCompletionMessage> context, CancellationToken cancellationToken);

    void RemoveActiveSkill(ToolRunContext run);

    void UpsertPlan(ToolRunContext run);

    ModelInstruction? CreateCriteriaGate(ToolRunContext run);

    void UpsertRouteHint(ToolRunContext run, SkillRoute route, bool loaded);
}
