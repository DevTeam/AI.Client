namespace AI.Acp.Tests;

using System.Text.Json;
using AI.Acp.Agent;
using AI.Acp.JsonRpc;
using Shouldly;
using Xunit;

public sealed class PromptTextBuilderTests
{
    private static JsonElement[] Blocks(string json) => JsonSerializer.Deserialize<JsonElement[]>(json)!;

    [Fact]
    public void JoinsTextBlocks()
    {
        new PromptTextBuilder().Build(Blocks("""[{"type":"text","text":"One"},{"type":"text","text":"Two"}]"""))
            .ShouldBe("One\n\nTwo");
    }

    [Fact]
    public void NamesLinkedFilesByTheirLocalPath()
    {
        var path = Path.Combine(Path.GetTempPath(), "module.bsl");
        var uri = new Uri(path).AbsoluteUri;

        var text = new PromptTextBuilder().Build(Blocks(
            $$"""[{"type":"text","text":"Explain"},{"type":"resource_link","uri":"{{uri}}","name":"module.bsl"}]"""));

        text.ShouldBe($"Explain\n\nReferenced files:\n- {path}");
    }

    [Theory]
    [InlineData("""[{"type":"image","data":"AA==","mimeType":"image/png"}]""", JsonRpcException.InvalidParams)]
    [InlineData("""[]""", JsonRpcException.InvalidParams)]
    [InlineData("""[{"type":"resource_link","name":"x"}]""", JsonRpcException.InvalidParams)]
    public void RefusesWhatItCannotSend(string json, int code)
    {
        Should.Throw<JsonRpcException>(() => new PromptTextBuilder().Build(Blocks(json))).Code.ShouldBe(code);
    }
}
