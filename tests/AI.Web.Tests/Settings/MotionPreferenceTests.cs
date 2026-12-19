namespace AI.Web.Tests.Settings;

using Shouldly;
using Xunit;

/// <summary>
/// Which switch governs which motion. Settings → Appearance → Animations is the only one for motion
/// that is itself the sign that work goes on: Windows reports <c>prefers-reduced-motion</c> for
/// everyone who turns off "Show animations in Windows", so honouring it there hid those signs from
/// someone who wants them (the activity line's decode was the first case). Decorative motion — an
/// arrival, a hover lift, a panel transition — still answers the system preference as well.
/// These tests read app.css itself, so a new indicator cannot quietly fall back to the old rule.
/// </summary>
public sealed class MotionPreferenceTests
{
    private static readonly string Stylesheet = File
        .ReadAllText(Path.Combine(RepositoryRoot(), "src", "AI.Web", "wwwroot", "css", "app.css"))
        .Replace("\r\n", "\n");

    /// <summary>Motion that says something is happening, and so must not be taken by the system preference.</summary>
    private static readonly string[] WorkIndicators =
    [
        ".host-gate-waiting > span",
        ".host-gate-pulse",
        ".host-status-dot.is-offline",
        ".host-status-dot.is-starting",
        ".app-loading-track span",
        ".sidebar-skeleton-mark",
        ".sidebar-skeleton-label",
        ".messages-jump-dot",
        ".setup-step.is-current .setup-step-marker",
        ".branch-run-dot.is-running",
        ".composer-send-wrapper.context-critical .composer-send-ring",
        ".model-loading .tool-row-spinner",
        ".chat-unfinished-spin",
        ".chat-timeline-row.is-running .chat-timeline-dot",
        ".chat-schedule-state.is-running > i",
    ];

    /// <summary>Decorations: an arrival, a lift, a slide. The system preference may take these.</summary>
    private static readonly string[] Decorations =
    [
        ".chat-tip",
        ".permissions-drawer",
        ".context-ring-segment",
        ".notification-quick-popover",
        ".theme-card:hover .theme-card-preview",
        ".archive-row",
    ];

    [Fact]
    public void ShouldKeepWorkIndicatorsOutOfTheSystemPreference()
    {
        var gated = ReducedMotionRules();

        foreach (var selector in WorkIndicators)
        {
            var offenders = SelectorsMatching(gated, selector);
            offenders.ShouldBeEmpty(
                $"{selector} is the sign that work goes on, so the system preference must not stop it; "
                + "Settings → Appearance → Animations does (data-animations=\"false\" on the root). "
                + $"Found in: {string.Join(" | ", offenders)}");
        }
    }

    [Fact]
    public void ShouldStillLetTheSystemPreferenceStopDecorations()
    {
        var gated = ReducedMotionRules();

        foreach (var selector in Decorations)
        {
            SelectorsMatching(gated, selector).ShouldNotBeEmpty(
                $"{selector} is decoration, so it still answers the system's reduced-motion preference");
        }
    }

    [Fact]
    public void ShouldStopEveryAnimationWhenTheApplicationTurnsAnimationsOff()
    {
        // One rule takes every duration to zero, so no indicator needs a rule of its own for the
        // application setting; what matters is that it covers the whole page, pseudo-elements too.
        Stylesheet.ShouldContain(":root[data-animations=\"false\"] *,", Case.Sensitive,
            "app.css must stop every animation and transition when Animations is off");
        Stylesheet.ShouldContain(":root[data-animations=\"false\"] *::before", Case.Sensitive);
        Stylesheet.ShouldContain(":root[data-animations=\"false\"] *::after", Case.Sensitive);
        Stylesheet.ShouldContain("animation-duration: 0s !important", Case.Sensitive);
        Stylesheet.ShouldContain("transition-duration: 0s !important", Case.Sensitive);
    }

    [Fact]
    public void ShouldSpinEveryToolRowSpinnerTheSameWay()
    {
        // One animation, several places: a difference here is what made two spinners stop for a
        // reason the third one ignored.
        var gated = ReducedMotionRules();
        var spinners = new[] { ".tool-row-spinner", ".archive-spinner", ".chat-unfinished-spin" };

        var stopped = spinners
            .Where(selector => SelectorsMatching(gated, selector).Count > 0)
            .ToArray();

        stopped.ShouldBeEmpty(
            "a spinner is the sign that work goes on, so all of them follow the application setting; "
            + $"these did not: {string.Join(", ", stopped)}");
    }

    /// <summary>The selectors of every rule declared inside every reduced-motion block.</summary>
    private static List<string> ReducedMotionRules()
    {
        var selectors = new List<string>();
        var scope = "@media (prefers-reduced-motion: reduce)";
        var index = 0;
        while ((index = Stylesheet.IndexOf(scope, index, StringComparison.Ordinal)) >= 0)
        {
            var open = Stylesheet.IndexOf('{', index);
            var close = MatchBrace(open);
            selectors.AddRange(ParseRules(Stylesheet[(open + 1)..close]).SelectMany(rule => rule.Selectors));
            index = close + 1;
        }

        return selectors;
    }

    /// <summary>The selectors of every rule whose own header names <paramref name="scope"/>.</summary>
    private static List<Rule> RulesMatching(string scope)
    {
        var rules = new List<Rule>();
        var index = 0;
        while (index < Stylesheet.Length)
        {
            var open = Stylesheet.IndexOf('{', index);
            if (open < 0) break;
            var close = MatchBrace(open);
            var header = Stylesheet[index..open];
            var cut = Math.Max(header.LastIndexOf('}'), header.LastIndexOf(';'));
            var selectors = header[(cut + 1)..]
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(selector => selector.Length > 0)
                .ToArray();
            if (selectors.Any(selector => selector.Contains(scope, StringComparison.Ordinal)))
                rules.Add(new Rule(selectors));
            index = close + 1;
        }

        return rules;
    }

    /// <summary>The selectors that name <paramref name="selector"/> exactly, not as a prefix of another.</summary>
    private static List<string> SelectorsMatching(IReadOnlyList<string> selectors, string selector) =>
        selectors
            .Where(candidate => candidate.Equals(selector, StringComparison.Ordinal)
                || candidate.EndsWith($" {selector}", StringComparison.Ordinal)
                || candidate.StartsWith($"{selector} ", StringComparison.Ordinal))
            .ToList();

    private static int MatchBrace(int open)
    {
        var depth = 0;
        for (var i = open; i < Stylesheet.Length; i++)
        {
            if (Stylesheet[i] == '{') depth++;
            else if (Stylesheet[i] == '}' && --depth == 0) return i;
        }

        return Stylesheet.Length - 1;
    }

    private static IEnumerable<Rule> ParseRules(string body)
    {
        var index = 0;
        while (index < body.Length)
        {
            var open = body.IndexOf('{', index);
            if (open < 0) yield break;
            var header = body[index..open];
            var cut = Math.Max(header.LastIndexOf('}'), header.LastIndexOf(';'));
            var selectors = header[(cut + 1)..]
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(selector => selector.Length > 0)
                .ToArray();
            if (selectors.Length > 0) yield return new Rule(selectors);
            index = open + 1;
            // Step over this rule's own declarations, which may not contain a nested block.
            while (index < body.Length && body[index] != '{' && body[index] != '}') index++;
        }
    }

    /// <summary>One declaration block: only the selectors matter to these tests.</summary>
    private sealed record Rule(IReadOnlyList<string> Selectors);

    /// <summary>The test binary runs from tests/AI.Web.Tests/bin/…, so the repository is four levels up.</summary>
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AI.slnx")))
            directory = directory.Parent;
        directory.ShouldNotBeNull("the repository root with AI.slnx was not found above the test binary");
        return directory.FullName;
    }
}
