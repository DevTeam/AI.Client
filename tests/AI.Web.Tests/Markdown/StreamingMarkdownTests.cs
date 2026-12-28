namespace AI.Web.Tests.Markdown;

using AI.Web.Markdown;
using Shouldly;
using Xunit;

public sealed class StreamingMarkdownTests
{
    private readonly SafeMarkdownRenderer _renderer = new();

    [Theory]
    [InlineData("First paragraph.\n\n", "Another **paragraph**")]
    [InlineData("First paragraph.\r\n\r\n", "Another paragraph")]
    [InlineData("```js\nlet items = [{x: 1}];\n```\n\n", "Next paragraph")]
    [InlineData("Intro\n\n", "```csharp\nvar x = 1;\n\nvar y = 2;")]
    [InlineData("Intro\n\n", "- one\n\n- two")]
    [InlineData("Intro\n\n", "| a | b |\n|---|---|\n| 1 | 2 |")]
    public void CommitsOnlyCompleteTopLevelBlocks(string prefix, string tail)
    {
        var result = _renderer.RenderStreaming(prefix + tail);

        result.Consumed.ShouldBe(prefix.Length);
        result.Completed.ShouldBe(_renderer.Render(prefix));
        result.Tail.ShouldBe(_renderer.Render(tail));
    }

    [Theory]
    [InlineData("A [link][ref].\n\nMore text\n\n[ref]: https://example.org")]
    [InlineData("One\n\nTwo\n\n```js\nconst x = 1;\n\n// test\n```\n\nDone")]
    [InlineData("Intro\n\n- first\n\n- second\n\nConclusion")]
    [InlineData("Intro\n\n> a\n>\n> b\n\nEnd")]
    public void StreamingMatchesFullRenderAtEveryCharacter(string text)
    {
        var offset = 0;
        var html = string.Empty;
        for (var end = 1; end <= text.Length; end++)
        {
            var result = _renderer.RenderStreaming(text[offset..end]);
            offset += result.Consumed;
            html += result.Completed;
            (html + result.Tail).ShouldBe(_renderer.Render(text[..end]));
        }
    }
}
