namespace AI.Mcp.BuiltIn.Tests;

using AI.Mcp.BuiltIn.Web;
using Shouldly;
using Xunit;

public sealed class HtmlExtractionTests
{
    [Fact]
    public void PreserveAdjacentCellsAndUnquotedLinks()
    {
        var text = new HtmlText().ToMarkdown("""<table><tr><th>A</th><td><a href=/doc>B</a></td></tr></table>""");
        text.ShouldBe("A | [B](/doc)");
    }
}
