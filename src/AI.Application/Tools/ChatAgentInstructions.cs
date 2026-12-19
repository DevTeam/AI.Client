namespace AI.Application.Tools;

using System.Text;
using System.Text.Json;
using Chat;
using Contracts.Plans;
using Contracts.Skills;
using Plans;
using Skills;

/// <summary>Projects active skills, plans and routing decisions into the agent's model instructions.</summary>
public sealed class ChatAgentInstructions(IModelInstructionRegistry instructions, ISkillGuide skillGuide, IChatPlans plans)
    : IChatAgentInstructions
{
    public void RemoveActiveSkill(ToolRunContext run) => instructions.Remove(run, ActiveSkillKey);

    /// <summary>
    /// Names the playbook the conversation is in, before every step. Its instructions sit in an
    /// earlier tool result, and a model that meets a follow-up — an answer to the playbook's
    /// question, "also do X" — without a word about it treats the message as a fresh request and
    /// improvises, or loads the playbook again from its first step. The same reminder says when to
    /// let go: a different task picks its own skill. Re-read each step, so a playbook loaded
    /// mid-run takes over at once; a catalog that cannot be read leaves the step without it.
    /// </summary>
    public async Task UpsertActiveSkillAsync(ToolRunContext run, IReadOnlyList<ChatCompletionMessage> context,
        CancellationToken cancellationToken)
    {
        SkillDefinition? active;
        try
        {
            active = await skillGuide.ActivePlaybookAsync(run.ProjectId, context, cancellationToken);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            active = null;
        }
        if (active is null)
        {
            instructions.Remove(run, ActiveSkillKey);
            return;
        }
        instructions.Upsert(run, new ModelInstruction(ActiveSkillKey,
            $"Active skill: {active.Id} ({active.Name}), a playbook loaded earlier in this conversation; its instructions "
            + "are in that mcp_app__run_skill result. While the user's latest message continues that task (an answer to its "
            + "question, a correction, a next step or an addition), keep following those instructions from the step you "
            + "reached, including their checks and final report; do not start over. Run it again only if its instructions "
            + "are no longer in the conversation. If the message is a different task, leave this skill and pick the one "
            + "from the skill catalog that fits the new task, or none.",
            // Trailing: it appears once a playbook is loaded and goes once the task moves on, and
            // either change would otherwise cost the cached conversation after it.
            880, ModelInstructionLifetime.Run, ModelInstructionPlacement.Trailing,
            CompactContent: $"Active skill: {active.Id}. Its playbook is in the earlier run_skill result. Continue it from the reached step "
                + "for follow-ups, corrections and additions; preserve its checks and final report. Reload only if the playbook is missing. "
                + "For a different task choose a matching skill again."));
    }

    private const string ActiveSkillKey = "run.active-skill";

    /// <summary>
    /// Shows the model its unfinished plan before every step. The plan's last result can be far back
    /// in a long turn, or compacted away, or in an earlier turn; without it the model forgets to move
    /// the plan, and the bar the user watches stops while the work goes on. A finished plan needs
    /// nothing more, and a follow-up on another task is told how to let it go.
    /// </summary>
    public void UpsertPlan(ToolRunContext run)
    {
        if (plans.Current(run) is not { } plan
            || plan.Steps.All(step => step.IsFinished) && ChatPlanCriteriaSummary.Of(plan).Unverified == 0)
        {
            instructions.Remove(run, PlanKey);
            return;
        }
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        var progress = ChatPlanProgress.Of(plan, plans.Now(run).Clock);
        var text = new StringBuilder("Current plan")
            .Append(plan.Title is { } title ? $" \"{title}\"" : "")
            .Append(invariant, $", {progress.Percent}% done")
            .Append(progress.Remaining is { } left ? $", about {Took(left)} of work left" : "")
            .Append(" (mcp_app__plan_update):");
        string? over = null;
        for (var index = 0; index < plan.Steps.Count; index++)
        {
            var step = plan.Steps[index];
            var timing = progress.Steps[index];
            text.Append(invariant, $"\n{index + 1}. [{step.Status}] {step.Title} (weight {step.Weight}");
            if (step.Minutes is { } minutes) text.Append(invariant, $", estimated {minutes:0.#} min");
            if (step.Status == ChatPlanStepStatus.InProgress)
                text.Append(invariant, $", {step.Progress}%").Append(timing.Spent is { } spent ? $", {Took(spent)} so far" : "");
            text.Append(')');
            if (step.Note is { } note) text.Append(" - ").Append(note);
            if (step.Status == ChatPlanStepStatus.InProgress && timing is { IsOver: true, Spent: { } took, Expected: { } expected })
                over = $"Step {index + 1} has taken {Took(took)} against about {Took(expected)} expected. Say in a note what is "
                    + "holding it up and give it new minutes, or lay out a revised plan; if the approach itself is in doubt, "
                    + "ask the user before going on.";
        }
        if (plan.Criteria is { Count: > 0 } criteria)
        {
            text.Append("\nDone when:");
            for (var index = 0; index < criteria.Count; index++)
                text.Append(invariant, $"\n  {index + 1}. [{criteria[index].Status}] {criteria[index].Text}")
                    .Append(criteria[index].Evidence is { } evidence ? " - " + evidence : "");
        }
        text.Append("\nKeep it current as you work: mark a step InProgress when you start it, report the progress of a long "
            + "step, and mark it Completed as soon as it is done, or Skipped or Failed with a note. Several moves go in one call. "
            + "The title and notes are read by the user, so write them in the user's language."
            + "If the user's latest message is a different task, lay out a new plan for it, with its own criteria or "
            + "criteria [] for none, or skip the remaining steps. Settle each criterion with checks once you have checked "
            + "it, citing the tool call that showed it.");
        if (over is not null) text.Append('\n').Append(over);
        instructions.Upsert(run, new ModelInstruction(PlanKey, text.ToString(),
            // Trailing: the plan moves with the work, and a change here must not cost the cached conversation.
            875, ModelInstructionLifetime.Run, ModelInstructionPlacement.Trailing));
    }

    /// <summary>Whole minutes, or seconds under one: the model needs the scale, and finer would change every step.</summary>
    private static string Took(TimeSpan time) => time.TotalMinutes < 1
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(int)time.TotalSeconds}s")
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(int)Math.Round(time.TotalMinutes)} min");

    private const string PlanKey = "run.plan";

    private const string CriteriaKey = "run.plan-criteria";

    /// <summary>The criteria of the run's plan nobody has checked yet, numbered as the model refers to them.</summary>
    private string[] OpenCriteria(ToolRunContext run) => plans.Current(run)?.Criteria is { } criteria
        ? criteria.Select((criterion, index) => (criterion, index))
            .Where(item => item.criterion.Status == ChatPlanCriterionStatus.Unverified)
            .Select(item => $"{item.index + 1}. {item.criterion.Text}").ToArray()
        : [];

    public ModelInstruction? CreateCriteriaGate(ToolRunContext run)
    {
        var open = OpenCriteria(run);
        if (open.Length == 0) return null;

        return new ModelInstruction(CriteriaKey,
            "Before you answer: these criteria of the plan are still Unverified: " + string.Join("; ", open) + ". "
            + "Check each with a tool and settle it with mcp_app__plan_update checks - Met or NotMet, with the evidence and "
            + "the evidenceCall of the tool call that showed it - or mark it NotApplicable with the reason if it does not "
            + "concern this task. If one cannot be checked, leave it Unverified and say in your answer that it was not "
            + "verified and why. Then give your answer.",
            960, ModelInstructionLifetime.UntilAcknowledged);
    }

    /// <summary>
    /// Tells the model what routing decided. The hint lasts until the model's first answer; after
    /// that the active-skill reminder carries the choice.
    /// </summary>
    public void UpsertRouteHint(ToolRunContext run, SkillRoute route, bool loaded)
    {
        if (route.Skills.Count == 0) return;
        var first = route.Skills[0];
        var next = route.Skills.Count > 1
            ? $" When it is done, run {route.Skills[1].Id} for the rest of the request, unless the first skill hands "
              + "that part on to another chat."
            : "";
        var hint = route.ContinuesActive
            ? $"Skill routing: the user's latest message continues the active skill {first.Id}. Keep following its "
              + "instructions from the step you reached."
            : loaded
                ? $"Skill routing: the application loaded the skill {first.Id} for the user's latest message; its "
                  + "instructions are in the mcp_app__run_skill result just before this request. Follow them now from step 1, "
                  + "taking the values of its parameters from the user's message, and do every step, including the "
                  + "last ones. Only if the message plainly asks for something else, set the skill aside." + next
                : $"Skill routing: {string.Join("; then ", route.Skills.Select(skill => $"{skill.Id} ({skill.Description})"))} "
                  + $"fits the user's latest message. Unless the message plainly asks for something else, your first call is "
                  + $"mcp_app__run_skill with skillId {first.Id}, taking its parameters from the message. Do not ask questions or "
                  + "start the work before it: the skill says what to ask and how to do the work." + next;
        instructions.Upsert(run, new ModelInstruction(RouteKey, hint, 885, ModelInstructionLifetime.UntilAcknowledged));
    }

    private const string RouteKey = "run.skill-route";
}
