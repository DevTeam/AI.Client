namespace AI.Web.Tests.Widgets;

using AI.Contracts.Instructions;
using AI.Web.Widgets;
using Shouldly;
using Xunit;

public class ChatInstructionStatisticsCalculatorTests
{
    private readonly ChatInstructionStatisticsCalculator _calculator = new();

    [Fact]
    public void ShouldFindTheInstructionFilesInsideTheRulesLayer()
    {
        var preview = Preview(
            Layer("app.base", "App prompt", 900, 1200),
            Layer("project.instructions", "Project instructions", 2400, 2000,
                new ModelContextSource("Project instructions", 400, true),
                new ModelContextSource(@"C:\Projects\Demo\AGENTS.md", 1500, true),
                new ModelContextSource(@"C:\Projects\Demo\docs\CLAUDE.md", 500, false)));

        var stats = _calculator.Calculate(preview);

        stats.Files.Select(file => (file.Name, file.Included)).ShouldBe(
            [(@"C:\Projects\Demo\AGENTS.md", true), (@"C:\Projects\Demo\docs\CLAUDE.md", false)]);
        (stats.IncludedFiles, stats.ExcludedFiles).ShouldBe((1, 1));
        stats.Rules!.OverBudget.ShouldBeTrue();
        stats.OverBudget.ShouldBe(1);
        stats.TotalTokens.ShouldBe(3300);
        stats.WindowShare.ShouldBe(3300d / 100_000);
    }

    [Fact]
    public void ShouldNotMistakeASectionTheApplicationWritesForAFile()
    {
        var preview = Preview(Layer("memory.index", "Memory", 300, 1000,
            new ModelContextSource("User memory (3)", 0, true),
            new ModelContextSource("Project memory (2)", 0, true)));

        var stats = _calculator.Calculate(preview);

        stats.Files.ShouldBeEmpty();
        stats.ExcludedFiles.ShouldBe(0);
    }

    [Fact]
    public void ShouldKeepALayerThatWasReducedApartFromOneOverItsBudget()
    {
        var preview = Preview(Layer("skills.catalog", "Skills", 800, 1000, truncated: true));

        var stats = _calculator.Calculate(preview);

        var layer = stats.Layers.ShouldHaveSingleItem();
        layer.Truncated.ShouldBeTrue();
        layer.OverBudget.ShouldBeFalse();
        stats.OverBudget.ShouldBe(0);
    }

    [Fact]
    public void ShouldReportNothingWithoutAPreview()
    {
        var stats = _calculator.Calculate(null);

        stats.HasData.ShouldBeFalse();
        stats.Files.ShouldBeEmpty();
        stats.WindowShare.ShouldBeNull();
        stats.Rules.ShouldBeNull();
    }

    [Fact]
    public void ShouldSurviveAPreviewWithoutAContextWindow()
    {
        var preview = new ModelContextPreview([Layer("app.base", "App prompt", 900, 1200)], 900);

        _calculator.Calculate(preview).WindowShare.ShouldBeNull();
    }

    private static ModelContextPreview Preview(params ModelContextLayer[] layers) =>
        new(layers, layers.Sum(layer => layer.Tokens), ContextWindowTokens: 100_000,
            InstructionBudgetTokens: 8000, ToolBudgetTokens: 4000, Profile: "standard");

    private static ModelContextLayer Layer(string key, string title, long tokens, long budget,
        params ModelContextSource[] sources) =>
        Layer(key, title, tokens, budget, false, sources);

    private static ModelContextLayer Layer(string key, string title, long tokens, long budget, bool truncated,
        params ModelContextSource[] sources) =>
        new(key, title, sources, "content", tokens, budget, truncated);
}
