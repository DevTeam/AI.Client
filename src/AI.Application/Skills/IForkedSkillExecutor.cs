namespace AI.Application.Skills;

using AI.Application.Tools;

public interface IForkedSkillExecutor
{
    Task<SkillExecutionResult> RunSkillAsync(ToolRunContext run, string skillId, string instructions,
        CancellationToken cancellationToken);
}
