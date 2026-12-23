namespace AI.Web.Tests.Components;

using AI.Web.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

/// <summary>
/// The colour row of a project's, a chat's and a branch's menu: the available accent swatches Settings
/// offers plus one entry that takes the colour off. Only a known swatch reaches the style, so a
/// stored document can never paint a colour the palette does not have.
/// </summary>
public sealed class SwatchPickerRenderingTests
{
    private static async Task<string> RenderAsync(string? color)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<SwatchPicker>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(SwatchPicker.Color)] = color }))).ToHtmlString());
    }

    public static IEnumerable<object[]> Accents =>
        AI.Contracts.Themes.AppThemeState.Accents.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(Accents))]
    public async Task ShouldMarkTheCurrentSwatchAndOfferEveryOtherOne(string color)
    {
        var html = await RenderAsync(color);
        html.ShouldContain($"Colour: {char.ToUpperInvariant(color[0]) + color[1..]}");

        foreach (var swatch in SwatchPicker.Swatches)
        {
            html.ShouldContain($"--swatch: var(--accent-swatch-{swatch})");
            html.ShouldContain($"aria-label=\"{char.ToUpperInvariant(swatch[0]) + swatch[1..]}\"");
        }

        // Exactly one swatch is pressed, and it is the colour the row wears.
        html.Split("aria-pressed=\"true\"").Length.ShouldBe(2);
        html.ShouldContain($"aria-label=\"{char.ToUpperInvariant(color[0]) + color[1..]}\" aria-pressed=\"true\"");
    }

    [Fact]
    public async Task ShouldOfferTheEntryThatTakesTheColourOff()
    {
        var withoutColour = await RenderAsync(null);
        withoutColour.ShouldContain("Colour: None");
        var withColour = await RenderAsync("blue");

        // A row without a colour has "No colour" pressed; a painted row leaves it unpressed so the
        // person can get back to the ordinary icon.
        withoutColour.ShouldContain("aria-label=\"No colour\" aria-pressed=\"true\"");
        withColour.ShouldContain("aria-label=\"No colour\" aria-pressed=\"false\"");
        withoutColour.Contains("aria-pressed=\"true\"").ShouldBeTrue();
    }
}
