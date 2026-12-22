namespace AI.Contracts.Instructions;

/// <summary>
/// Behavior rules the person wrote for one project. They reach the model in full on every run,
/// together with instruction files such as AGENTS.md found in the project's directory grants.
/// </summary>
public sealed record ProjectInstructions(
    Guid ProjectId,
    string Text,
    bool IncludeWorkspaceFiles,
    long Revision,
    DateTimeOffset? UpdatedAt,
    bool IncludeWorkspaceSkills = true, IReadOnlyList<string>? DisabledWorkspaceSkills = null);

public sealed record UpdateProjectInstructionsRequest(string Text, bool IncludeWorkspaceFiles, long Revision,
    bool? IncludeWorkspaceSkills = null, IReadOnlyList<string>? DisabledWorkspaceSkills = null);

/// <summary>The standing part of the system prompt, layer by layer, as the next run will send it.</summary>
public sealed record ModelContextPreview(IReadOnlyList<ModelContextLayer> Layers, long TotalTokens,
    long ContextWindowTokens = 0, long InstructionBudgetTokens = 0, long ToolBudgetTokens = 0, string? Profile = null);

/// <param name="Key">Stable layer identity: app.base, project.instructions or memory.index.</param>
/// <param name="Sources">Where the text came from, such as the project's own instructions or a file path.</param>
/// <param name="Truncated">True when an optional projection was reduced or an instruction file exceeded its read limit.</param>
/// <param name="CompactContent">
/// A shortened form of the same layer, used by the adaptive policy when the full one does not fit its
/// budget: for the base prompt that is the boundaries and rendering rules without the tool guidance.
/// </param>
public sealed record ModelContextLayer(
    string Key,
    string Title,
    IReadOnlyList<ModelContextSource> Sources,
    string Content,
    long Tokens,
    long BudgetTokens,
    bool Truncated,
    string? CompactContent = null);

/// <param name="Name">A display label, or the full path of an instruction file.</param>
/// <param name="Included">False when the source was found but left out, for example by the budget.</param>
public sealed record ModelContextSource(string Name, long Tokens, bool Included);
