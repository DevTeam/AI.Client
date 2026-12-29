namespace AI.Contracts.Skills;

using System.Text.Json;

/// <summary>A skill available to this Host. Content is the exact SKILL.md shown to the user.</summary>
/// <param name="Kind">
/// <see cref="SkillKinds.Generic"/> runs in an isolated model call without tools and returns JSON;
/// <see cref="SkillKinds.Playbook"/> hands its instructions to the calling model, which follows them
/// with its ordinary permission-checked tools; <see cref="SkillKinds.Executor"/> is bundled code.
/// </param>
/// <param name="Aliases">Short extra commands, such as "compact", that find the skill in the slash list and in search.</param>
/// <param name="Icon">One of <see cref="SkillIcons.Names"/>, or null for <see cref="SkillIcons.Default"/>.</param>
/// <param name="Summary">
/// One line the brief catalog shows instead of the start of the description, which routing needs to
/// stay long. Null for a skill that has none, where the brief catalog cuts the description.
/// </param>
public sealed record SkillDefinition(string Id, string Name, string Description, string Source,
    string Content, bool Enabled, JsonElement ParametersSchema,
    JsonElement? ResultSchema = null, IReadOnlyList<string>? AllowedTools = null,
    Guid? ProjectId = null, long Revision = 0, string Kind = SkillKinds.Generic,
    IReadOnlyList<string>? Aliases = null, string? Icon = null, SkillTrigger? Trigger = null,
    int? ContextTurns = null, IReadOnlyList<string>? FinishOnSuccess = null, string? Summary = null,
    bool UserInvocable = true, bool DisableModelInvocation = false, string? ArgumentHint = null,
    bool Fork = false, WorkspaceSkillSource? Workspace = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? ComponentId { get; init; }

    public bool CanInvoke(bool userInitiated) => Enabled && (userInitiated ? UserInvocable : !DisableModelInvocation);
    public string InvocationId => Workspace?.StableId ?? Id;

    public bool HasReservedId() => Source == "Built-in" && Kind == SkillKinds.Executor;

    public int ScopePriority() => ScopePriority(Source);

    public static int ScopePriority(string source) => source switch { "Project" => 2, "User" => 1, _ => 0 };
}

public sealed record WorkspaceSkillSource(string Name, string Path, string ScopeDirectory, bool IsRoot,
    string? DeclaredTools = null, string? RootDirectory = null, string? StableId = null);

public sealed record WorkspaceSkillDiagnostic(string Path, string Message);

public sealed record WorkspaceSkills(IReadOnlyList<SkillDefinition> Skills, IReadOnlyList<WorkspaceSkillDiagnostic> Diagnostics,
    string? RootDirectory = null, string? UnavailableReason = null);

public sealed record SkillTrigger(string Event, string When, int IdleSeconds, bool CancelWhenInactive = false,
    int InactivityGraceSeconds = 0)
{
    public const string UserActivityChanged = "user_activity_changed";
}

public static class SkillKinds
{
    public const string Generic = "generic";
    public const string Playbook = "playbook";
    public const string Executor = "executor";
}
