namespace AI.Acp.Tests;

using System.Text.Json;
using AI.Acp.Agent;
using AI.Acp.JsonRpc;
using AI.Contracts.FileSystem;
using AI.Contracts.Resources;
using Shouldly;
using Xunit;

[Trait("Category", "Integration")]
public sealed class PromptContentBuilderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ai-acp-prompt-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHostApi _api = new();
    private readonly Guid _project;

    public PromptContentBuilderTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "module.bsl"), "one\ntwo\nthree\n");
        _project = _api.Add("Workspace", _root);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string FileUri(string fragment = "") => new Uri(Path.Combine(_root, "module.bsl")).AbsoluteUri + fragment;

    private Task<PromptContent> BuildAsync(string json) =>
        new PromptContentBuilder(new SystemFileSystem()).BuildAsync(_api, _project, JsonSerializer.Deserialize<JsonElement[]>(json)!, Token);

    [Fact]
    public async Task JoinsTextBlocks()
    {
        var content = await BuildAsync("""[{"type":"text","text":"One"},{"type":"text","text":"Two"}]""");

        content.Text.ShouldBe("One\n\nTwo");
        content.Resources.ShouldBeEmpty();
    }

    [Fact]
    public async Task LinksAWholeFileForTheHostToCapture()
    {
        var content = await BuildAsync($$"""[{"type":"text","text":"Explain"},{"type":"resource_link","uri":"{{FileUri()}}","name":"module.bsl"}]""");

        content.Text.ShouldBe("Explain");
        var file = content.Resources.ShouldHaveSingleItem();
        file.Kind.ShouldBe(ChatResourceKind.File);
        file.Path.ShouldBe(Path.Combine(_root, "module.bsl"));
        file.IncludeContent.ShouldBeTrue();
        file.Lines.ShouldBeNull();
    }

    [Theory]
    [InlineData("#L2", 2, 2)]
    [InlineData("#L2-3", 2, 3)]
    [InlineData("#L2-L3", 2, 3)]
    public async Task TakesALineRangeFromTheFragment(string fragment, int start, int end)
    {
        var content = await BuildAsync("""[{"type":"resource","resource":{"uri":""" + "\"" + FileUri(fragment) + "\"" + ""","text":"two"}}]""");

        var file = content.Resources.ShouldHaveSingleItem();
        file.Lines.ShouldBe(new ChatLineRange(start, end));
        file.IncludeContent.ShouldBeFalse();
        _api.Uploads.ShouldBeEmpty();
    }

    [Fact]
    public async Task LinksADirectory()
    {
        var content = await BuildAsync($$"""[{"type":"resource_link","uri":"{{new Uri(_root).AbsoluteUri}}","name":"root"}]""");

        content.Resources.ShouldHaveSingleItem().Kind.ShouldBe(ChatResourceKind.Directory);
    }

    [Fact]
    public async Task UploadsEmbeddedTextWithoutAFileAndImages()
    {
        var content = await BuildAsync("""
            [{"type":"resource","resource":{"uri":"untitled:Untitled-1","mimeType":"text/plain","text":"draft"}},
             {"type":"image","mimeType":"image/png","data":"iVBORw0KGgo="}]
            """);

        content.Resources.Count.ShouldBe(2);
        _api.Uploads.Select(upload => upload.Name).ShouldBe(["Untitled-1.txt", "image.png"]);
        System.Text.Encoding.UTF8.GetString(_api.Uploads[0].Data).ShouldBe("draft");
        content.Resources[1].Kind.ShouldBe(ChatResourceKind.Image);
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""[{"type":"audio","data":"AA==","mimeType":"audio/wav"}]""")]
    [InlineData("""[{"type":"resource_link","uri":"https://example.com/x","name":"x"}]""")]
    [InlineData("""[{"type":"image","data":"not base64!","mimeType":"image/png"}]""")]
    public async Task RefusesWhatItCannotSend(string json)
    {
        (await Should.ThrowAsync<JsonRpcException>(() => BuildAsync(json))).Code.ShouldBe(JsonRpcException.InvalidParams);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
