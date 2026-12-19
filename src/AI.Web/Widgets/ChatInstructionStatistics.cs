namespace AI.Web.Widgets;

using AI.Contracts.Instructions;

/// <summary>One piece of text inside a layer of the standing prompt.</summary>
/// <param name="Name">
/// What the piece is: a section the application writes, or the full path of an instruction file.
/// </param>
/// <param name="IsInstructionFile">True when the piece is an <c>AGENTS.md</c> or <c>CLAUDE.md</c> found in a granted directory.</param>
/// <param name="Included">False when the piece was found but left out, for example by the budget.</param>
public sealed record ChatInstructionSource(string Name, long Tokens, bool Included, bool IsInstructionFile);

/// <summary>One layer of the standing part of the system prompt, as the next run will send it.</summary>
/// <param name="Key">Stable identity, such as <c>app.base</c>, <c>project.instructions</c> or <c>memory.index</c>.</param>
/// <param name="Sources">The pieces the layer is built from, in the order it sends them.</param>
/// <param name="OverBudget">True when the layer costs more than its share; the rules themselves are never cut for that.</param>
/// <param name="IsRules">True for the layer the person's own rules are in, which is the one a rule edit changes.</param>
public sealed record ChatInstructionLayer(
    string Key,
    string Title,
    long Tokens,
    long BudgetTokens,
    bool Truncated,
    IReadOnlyList<ChatInstructionSource> Sources,
    bool OverBudget,
    bool IsRules)
{
    public IReadOnlyList<ChatInstructionSource> Files => Sources.Where(source => source.IsInstructionFile).ToArray();

    public int Excluded => Sources.Count(source => !source.Included);
}

/// <summary>
/// What the next request of this project's chats starts with, before any conversation: the base
/// prompt, the person's rules with the instruction files found in the granted directories, the
/// memory index and the skill catalog. The figures are the application's own token estimates, not
/// provider billing, and the preview is built for the project rather than for one branch.
/// </summary>
/// <param name="Layers">The layers the preview carries, in the order they are sent.</param>
/// <param name="Profile">The context profile that decided the budgets; null when none applied.</param>
public sealed record ChatInstructionStatistics(
    IReadOnlyList<ChatInstructionLayer> Layers,
    long TotalTokens,
    long ContextWindowTokens,
    long InstructionBudgetTokens,
    long ToolBudgetTokens,
    string? Profile)
{
    public static ChatInstructionStatistics Empty { get; } = new([], 0, 0, 0, 0, null);

    public bool HasData => Layers.Count > 0;

    /// <summary>The layer the person's own rules and the instruction files live in.</summary>
    public ChatInstructionLayer? Rules => Layers.FirstOrDefault(layer => layer.IsRules);

    /// <summary>Instruction files the project's directories hold, found for the next run.</summary>
    public IReadOnlyList<ChatInstructionSource> Files => Rules?.Files ?? [];

    public int IncludedFiles => Files.Count(file => file.Included);

    public int ExcludedFiles => Files.Count(file => !file.Included);

    /// <summary>Layers that cost more than their share of the window.</summary>
    public int OverBudget => Layers.Count(layer => layer.OverBudget);

    /// <summary>Share of the context window the standing prompt takes; null without a known window.</summary>
    public double? WindowShare => ContextWindowTokens > 0 ? TotalTokens / (double)ContextWindowTokens : null;
}

/// <summary>Builds the instruction figures from the Host's preview of the standing prompt.</summary>
public interface IChatInstructionStatisticsCalculator
{
    /// <param name="preview">The Host's preview for the project; null when it could not be read.</param>
    ChatInstructionStatistics Calculate(ModelContextPreview? preview);
}

public sealed class ChatInstructionStatisticsCalculator : IChatInstructionStatisticsCalculator
{
    /// <summary>The key <c>StandingInstructions</c> gives the layer the person's rules are in.</summary>
    private const string RulesKey = "project.instructions";

    public ChatInstructionStatistics Calculate(ModelContextPreview? preview)
    {
        if (preview is null) return ChatInstructionStatistics.Empty;
        var layers = preview.Layers.Select(layer => new ChatInstructionLayer(layer.Key, layer.Title, layer.Tokens,
            layer.BudgetTokens, layer.Truncated,
            layer.Sources.Select(source => new ChatInstructionSource(source.Name, source.Tokens, source.Included,
                IsInstructionFile(source.Name))).ToArray(),
            layer.BudgetTokens > 0 && layer.Tokens > layer.BudgetTokens,
            layer.Key == RulesKey)).ToArray();
        return new ChatInstructionStatistics(layers, preview.TotalTokens, preview.ContextWindowTokens,
            preview.InstructionBudgetTokens, preview.ToolBudgetTokens, preview.Profile);
    }

    /// <summary>
    /// An instruction file is named by its path in the preview, while the sections the application
    /// writes are named in words. A path is what a file is, so the name has to end as one.
    /// </summary>
    private static bool IsInstructionFile(string name) =>
        name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
        && (name.Contains('/') || name.Contains('\\'));
}
