namespace AI.Acp.Tests;

using System.Text.Json;
using AI.Acp.Agent;
using AI.Acp.JsonRpc;
using AI.FileSystem;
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
        new PromptContentBuilder(new SystemFileSystem(), new SkillCommands()).BuildAsync(_api, _project, JsonSerializer.Deserialize<JsonElement[]>(json)!, Token);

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
        var content = await BuildAsync($$"""[{"type":"resource_link","uri":"{{FileUri(fragment)}}","name":"module.bsl"}]""");

        var file = content.Resources.ShouldHaveSingleItem();
        file.Lines.ShouldBe(new ChatLineRange(start, end));
        file.IncludeContent.ShouldBeFalse();
        _api.Uploads.ShouldBeEmpty();
    }

    [Fact]
    public async Task PreservesEmbeddedContentsOfAnExistingFile()
    {
        var content = await BuildAsync($$"""[{"type":"resource","resource":{"uri":"{{FileUri()}}","text":"unsaved selection"} }]""");

        content.Resources.ShouldHaveSingleItem().Source.ShouldBe(ChatResourceSource.Upload);
        var upload = _api.Uploads.ShouldHaveSingleItem();
        upload.Name.ShouldBe("module.bsl");
        System.Text.Encoding.UTF8.GetString(upload.Data).ShouldBe("unsaved selection");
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

    [Fact]
    public async Task RunsTheSkillAPromptStartsWith()
    {
        _api.Skills.Add(Skill("review-code", "Review code", aliases: ["review"]));

        var content = await BuildAsync("""[{"type":"text","text":"/review the parser"}]""");

        content.Text.ShouldBe("the parser");
        var skill = content.Resources.ShouldHaveSingleItem();
        skill.Kind.ShouldBe(ChatResourceKind.Skill);
        skill.Path.ShouldBe("review-code");
    }

    [Fact]
    public async Task LeavesAnUnknownCommandAsText()
    {
        var content = await BuildAsync("""[{"type":"text","text":"/nothing here"}]""");

        content.Text.ShouldBe("/nothing here");
        content.Resources.ShouldBeEmpty();
    }

    [Fact]
    public async Task ListsEnabledSkillsByIdAndAlias()
    {
        _api.Skills.Add(Skill("review-code", "Review code", aliases: ["review"]));
        _api.Skills.Add(Skill("off", "Disabled", enabled: false));

        var commands = await new SkillCommands().ListAsync(_api, _project, Token);

        commands.Select(command => command.Name).ShouldBe(["review-code", "review"]);
        commands[0].Description.ShouldBe("Review code");
    }

    private static AI.Contracts.Skills.SkillDefinition Skill(string id, string description, bool enabled = true,
        IReadOnlyList<string>? aliases = null) =>
        new(id, id, description, "user", string.Empty, enabled, JsonSerializer.SerializeToElement(new { }), Aliases: aliases);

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
