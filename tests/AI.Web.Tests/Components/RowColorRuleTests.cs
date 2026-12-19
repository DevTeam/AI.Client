namespace AI.Web.Tests.Components;

using System.Globalization;
using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

/// <summary>
/// The colour a person gives a project, a chat or a branch has to be visible on the sidebar, not
/// merely present: a swatch painted raw measures 3.0–4.0:1 on the sidebar, which reads as a
/// disabled control rather than as a colour. These tests read app.css and its own tokens, rebuild
/// every theme's palette and measure the rules the way a browser would, so a tuned percentage
/// cannot quietly drift back below the ratio the palette promises.
/// </summary>
public sealed class RowColorRuleTests
{
    /// <summary>WCAG AA for non-text graphics: below it a mark reads as disabled rather than as a colour.</summary>
    private const double MinimumContrast = 4.5;

    private static readonly string Stylesheet = File
        .ReadAllText(Path.Combine(RepositoryRoot(), "src", "AI.Web", "wwwroot", "css", "app.css"))
        .Replace("\r\n", "\n");

    /// <summary>Every theme, as the blocks that decide its palette, from the base to the last override.</summary>
    public static TheoryData<string, string[]> Themes => new()
    {
        { "dark", [":root,\n:root[data-theme=\"dark\"] {"] },
        { "darkblue", [":root,\n:root[data-theme=\"dark\"] {", ":root[data-theme=\"darkblue\"] {"] },
        { "gray", [":root,\n:root[data-theme=\"dark\"] {", ":root[data-theme=\"gray\"] {"] },
        { "light", [":root[data-theme-family=\"light\"] {"] },
        { "lightgray", [":root[data-theme-family=\"light\"] {", ":root[data-theme=\"lightgray\"] {"] },
    };

    [Theory]
    [MemberData(nameof(Themes))]
    public void AColouredIconShouldStayReadableOnEveryTheme(string theme, string[] blocks)
    {
        var palette = Palette(blocks);
        var percentage = Percentage(
            @".run-status-icon\[style\*=""--row-color""\] > \.app-icon \{\s*color: color-mix\(in srgb, var\(--row-color\) (\d+)%, var\(--color-text-strong\)\);",
            "the chat and branch icon rule");

        foreach (var (name, swatch) in Swatches())
        {
            var icon = Mix(swatch, percentage, palette["--color-text-strong"]);
            Contrast(icon, palette["--color-bg-sunken"]).ShouldBeGreaterThanOrEqualTo(MinimumContrast,
                $"{theme}: a {name} icon on the sidebar measures {Contrast(icon, palette["--color-bg-sunken"]):0.00}:1; "
                + "the swatch is not lifted towards --color-text-strong enough to read as a colour");
        }
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void AColouredProjectTileShouldKeepItsLetterReadable(string theme, string[] blocks)
    {
        var palette = Palette(blocks);
        var atRest = Percentage(
            @"\.project-monogram\[style\*=""--row-color""\] \{\s*background: color-mix\(in srgb, var\(--row-color\) (\d+)%, var\(--color-fill-strong\)\);",
            "the project tile rule");
        var selected = Percentage(
            @"\.project-nav-row\.selected \.project-monogram\[style\*=""--row-color""\] \{\s*background: color-mix\(in srgb, var\(--row-color\) (\d+)%, var\(--color-fill-strong\)\);",
            "the open project's tile rule");

        // The open project's tile is the strongest tint, so it is the one the letter has least room on.
        selected.ShouldBeGreaterThan(atRest,
            "the open project's tile must wear more of the swatch than a row at rest, or the colour is lost on the row that is being read");

        foreach (var (name, swatch) in Swatches())
        {
            var tile = Mix(swatch, selected, palette["--color-fill-strong"]);
            var letter = Contrast(palette["--color-text-strong"], tile);
            letter.ShouldBeGreaterThanOrEqualTo(MinimumContrast,
                $"{theme}: the letter on a {name} tile measures {letter:0.00}:1; the tile holds too much of the swatch");
        }
    }

    /// <summary>The percentage a rule mixes a row colour in with, read from the stylesheet itself.</summary>
    private static double Percentage(string pattern, string description)
    {
        var match = Regex.Match(Stylesheet, pattern);
        match.Success.ShouldBeTrue($"{description} of app.css was not found, so its tint cannot be checked");
        return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 100;
    }

    /// <summary>The merged palette of one theme: every plain-hex token its blocks declare, later ones winning.</summary>
    private static Dictionary<string, (double R, double G, double B)> Palette(IEnumerable<string> blocks)
    {
        var palette = new Dictionary<string, (double, double, double)>(StringComparer.Ordinal);
        foreach (var header in blocks)
        {
            // A header can open more than one block — the light family announces its color-scheme in
            // one of its own before the palette follows — so every block with that header counts.
            var found = 0;
            for (var start = Stylesheet.IndexOf(header, StringComparison.Ordinal); start >= 0;
                 start = Stylesheet.IndexOf(header, start + header.Length, StringComparison.Ordinal))
            {
                found++;
                // The block ends at its closing brace in the first column, so a value cannot cut it short.
                var end = Stylesheet.IndexOf("\n}", start, StringComparison.Ordinal);
                end.ShouldBeGreaterThan(start, $"the theme block '{header.Trim()}' of app.css is not closed");
                foreach (Match token in Regex.Matches(Stylesheet[start..end], @"(--color-[\w-]+): (#[0-9a-fA-F]{6});"))
                    palette[token.Groups[1].Value] = Hex(token.Groups[2].Value);
            }

            found.ShouldBeGreaterThan(0, $"the theme block '{header.Trim()}' of app.css was not found");
        }

        foreach (var required in new[] { "--color-bg-sunken", "--color-fill-strong", "--color-text-strong" })
            palette.ShouldContainKey(required, $"the theme does not declare {required}, so the row rules cannot be measured");
        return palette;
    }

    /// <summary>The accent swatches, which are the values a row colour can hold.</summary>
    private static (string Name, (double R, double G, double B) Color)[] Swatches() =>
        Regex.Matches(Stylesheet, @"--accent-swatch-(\w+): (#[0-9a-fA-F]{6});")
            .Select(match => (match.Groups[1].Value, Hex(match.Groups[2].Value)))
            .ToArray();

    private static (double R, double G, double B) Hex(string value) => (
        Convert.ToInt32(value[1..3], 16),
        Convert.ToInt32(value[3..5], 16),
        Convert.ToInt32(value[5..7], 16));

    /// <summary>A color-mix() in srgb: the same weighted average the browser takes.</summary>
    private static (double R, double G, double B) Mix(
        (double R, double G, double B) first, double share, (double R, double G, double B) second) => (
        first.R * share + second.R * (1 - share),
        first.G * share + second.G * (1 - share),
        first.B * share + second.B * (1 - share));

    private static double Contrast((double R, double G, double B) first, (double R, double G, double B) second)
    {
        var lighter = Math.Max(Luminance(first), Luminance(second));
        var darker = Math.Min(Luminance(first), Luminance(second));
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double Luminance((double R, double G, double B) color)
    {
        static double Channel(double value)
        {
            var scaled = value / 255;
            return scaled <= 0.03928 ? scaled / 12.92 : Math.Pow((scaled + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }

    /// <summary>The test binary runs from tests/AI.Web.Tests/bin/…, so the repository is found by its solution file.</summary>
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AI.slnx")))
            directory = directory.Parent;
        directory.ShouldNotBeNull("the repository root with AI.slnx was not found above the test binary");
        return directory.FullName;
    }
}
