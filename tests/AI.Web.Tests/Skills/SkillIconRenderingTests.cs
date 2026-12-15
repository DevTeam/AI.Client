namespace AI.Web.Tests.Skills;

using AI.Contracts.Skills;
using AI.Web.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

public sealed class SkillIconRenderingTests
{
    [Theory]
    [InlineData("metadata:\n  kind: 'playbook'\n  icon: 'shield'")]
    [InlineData("metadata: { kind: 'playbook', icon: 'shield' }")]
    public void ShouldReplaceAndRemoveAnIconInMetadata(string metadata)
    {
        var lines = $"---\nname: demo\n{metadata}\n---\nicon: example in the body".Split('\n').ToList();
        SkillFrontmatterMetadata.Set(lines, lines.IndexOf("---", 1), "icon", "'M1,2 L3,4'");
        SkillFrontmatterMetadata.Read(lines, lines.IndexOf("---", 1))["icon"].ShouldBe("M1,2 L3,4");

        SkillFrontmatterMetadata.Set(lines, lines.IndexOf("---", 1), "icon", null);
        var fields = SkillFrontmatterMetadata.Read(lines, lines.IndexOf("---", 1));
        fields.ContainsKey("icon").ShouldBeFalse();
        fields["kind"].ShouldBe("playbook");
        lines[^1].ShouldBe("icon: example in the body");
    }

    [Fact]
    public async Task ShouldRenderEveryNamedSkillIconInsteadOfTheUnknownIconFallback()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            async Task<string> RenderAsync(string name)
            {
                var component = await renderer.RenderComponentAsync<AppIcon>(ParameterView.FromDictionary(
                    new Dictionary<string, object?> { [nameof(AppIcon.Name)] = name }));
                return component.ToHtmlString();
            }

            var fallback = await RenderAsync("unknown-skill-icon");
            foreach (var name in SkillIcons.Names)
                (await RenderAsync(name)).ShouldNotBe(fallback, name);
        });
    }
}
