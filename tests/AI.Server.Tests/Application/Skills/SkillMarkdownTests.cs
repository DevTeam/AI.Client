namespace AI.Application.Tests.Skills;

using System.Text.Json;
using AI.Application.Chat;
using AI.Application.Chats;
using AI.Application.Notifications;
using AI.Application.Projects;
using AI.Application.Settings;
using AI.Application.Skills;
using AI.Contracts.Skills;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shouldly;
using Xunit;

public class SkillMarkdownTests
{
    private static readonly string Playbook = string.Join('\n',
        "---",
        "name: project-describe-short",
        "kind: playbook",
        "description: Describe the project in one line; changes nothing.",
        """parameters: {"type":"object","properties":{"focus":{"type":"string"}},"additionalProperties":false}""",
        """allowed-tools: app_read""",
        "---",
        "",
        "1. Read the project with `app_read`.");

    [Fact]
    public void ShouldDefaultToGenericAndReadPlaybooks()
    {
        var generic = SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", "").Replace("allowed-tools: app_read\n", ""), "User");
        var playbook = SkillMarkdown.Parse(Playbook, "User");

        generic.Kind.ShouldBe(SkillKinds.Generic);
        playbook.Kind.ShouldBe(SkillKinds.Playbook);
        playbook.AllowedTools.ShouldBe(["app_read"]);
        SkillMarkdown.Body(playbook.Content).ShouldBe("1. Read the project with `app_read`.");
    }

    [Fact]
    public void ShouldReadAQuotedYamlDescription()
    {
        var markdown = Playbook.Replace(
            "description: Describe the project in one line; changes nothing.",
            """description: "Describe the project: use \"one line\"." """.TrimEnd());

        SkillMarkdown.Parse(markdown, "User").Description.ShouldBe("""Describe the project: use "one line".""");
    }

    [Fact]
    public void ShouldReadASummaryThatTheBriefCatalogShows()
    {
        SkillMarkdown.Parse(Playbook, "User").Summary.ShouldBeNull();
        var summary = SkillMarkdown.Parse(Playbook.Replace("description: ", "summary: Describe the project in one line.\ndescription: "), "User");
        summary.Summary.ShouldBe("Describe the project in one line.");
        var entries = new[] { SkillCatalogEntry.Of(summary) };
        SkillCatalogText.Lines(entries, SkillCatalogForm.Brief).ShouldBe(["project-describe-short: Describe the project in one line."]);
        Should.Throw<ArgumentException>(() => SkillMarkdown.Parse(
            Playbook.Replace("description: ", $"summary: {new string('s', SkillMarkdown.MaxSummaryLength + 1)}\ndescription: "), "User"));
    }

    [Fact]
    public void ShouldListTheProjectsOwnSkillsFirstAndKeepThatOrderOnAReparse()
    {
        var entries = new[]
        {
            new SkillCatalogEntry("app-guide-basics", "Walk through the application.", null, "Built-in"),
            new SkillCatalogEntry("mermaid-create", "Draw a diagram.", null, "Built-in"),
            new SkillCatalogEntry("chat-summary", "Summarize the chat.", null, "User"),
            new SkillCatalogEntry("payment-review", "Review a payment change.", null, "Project")
        };

        var layer = SkillCatalogText.Layer(entries, SkillCatalogForm.Brief);

        // A skill written for this project answers a request better than a bundled one, and a project
        // skill also hides a bundled skill with the same id, so it is what the model reads first.
        layer.ShouldContain("project's own skills come first");
        var ids = SkillCatalogText.Parse(SkillCatalogText.Layer(entries, SkillCatalogForm.Full)).Select(entry => entry.Id);
        // Within a source the order the catalog handed over stays as it is, which is by id.
        ids.ShouldBe(["payment-review", "chat-summary", "app-guide-basics", "mermaid-create"]);
        // The catalog is shortened and parsed back while it is fitted to a budget; a second pass must
        // not reorder what the first one wrote, since the parsed entries no longer know their source.
        var reparsed = SkillCatalogText.Parse(layer);
        SkillCatalogText.Lines(reparsed, SkillCatalogForm.Ids)
            .ShouldBe(["payment-review", "chat-summary", "app-guide-basics", "mermaid-create"]);
    }

    [Fact]
    public void ShouldCutABriefLineAtAClauseOrAWordRatherThanMidWord()
    {
        var clauses = new[] { new SkillCatalogEntry("a", "Fix a bug, add a test that fails, fix, rerun the tests and summarize the change.") };
        var words = new[] { new SkillCatalogEntry("b", "Find and fix the root cause of a failing test without inventing an API or a result") };

        // A clause that ends inside the allowance keeps its meaning whole; otherwise the line ends at a word.
        SkillCatalogText.Lines(clauses, SkillCatalogForm.Brief).ShouldBe(["a: Fix a bug, add a test that fails, fix..."]);
        var line = SkillCatalogText.Lines(words, SkillCatalogForm.Brief).Single();
        line.ShouldEndWith("...");
        line.Length.ShouldBeLessThanOrEqualTo(SkillCatalogText.BriefDescriptionChars + "b: ".Length + "...".Length);
        line.ShouldNotContain("resu...");
    }

    [Fact]
    public void ShouldReadAliases()
    {
        SkillMarkdown.Parse(Playbook, "User").Aliases.ShouldBe([]);
        SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", "kind: playbook\naliases: compact sq\n"), "User")
            .Aliases.ShouldBe(["compact", "sq"]);
    }

    [Fact]
    public void ShouldReadAliasesFromTheOlderJsonArrayToo()
    {
        SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", "kind: playbook\naliases: [\"compact\",\"sq\"]\n"), "User")
            .Aliases.ShouldBe(["compact", "sq"]);
        SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", "kind: playbook\naliases: compact, sq\n"), "User")
            .Aliases.ShouldBe(["compact", "sq"]);
    }

    [Fact]
    public void ShouldAllowSharpAliasesWithoutChangingIdSyntax()
    {
        SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", "kind: playbook\naliases: c# cs csharp\n"), "User")
            .Aliases.ShouldBe(["c#", "cs", "csharp"]);
        // A hash belongs to an alias, not to an id: a name that spells one is a title, and the id
        // made from it has none.
        var titled = SkillMarkdown.Parse(Playbook.Replace("name: project-describe-short", "name: C# code"), "User");
        titled.Id.ShouldBe("c-code");
        titled.Name.ShouldBe("C# code");
    }

    [Fact]
    public void ShouldAllowDigitFirstAliasesAndIds()
    {
        SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", "kind: playbook\naliases: 1c-code 1c 1c#\n"), "User")
            .Aliases.ShouldBe(["1c-code", "1c", "1c#"]);
        // The Agent Skills name rule allows a digit first, so an id such as "1c-code" is kept as it is.
        var digitFirst = SkillMarkdown.Parse(Playbook.Replace("name: project-describe-short", "name: 1c-code"), "User");
        digitFirst.Id.ShouldBe("1c-code");
        digitFirst.Name.ShouldBe("1C code");
        var titled = SkillMarkdown.Parse(Playbook.Replace("name: project-describe-short", "name: 1C code"), "User");
        titled.Id.ShouldBe("1c-code");
        titled.Name.ShouldBe("1C code");
    }

    [Fact]
    public void ShouldReadIcon()
    {
        SkillMarkdown.Parse(Playbook, "User").Icon.ShouldBeNull();
        SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", "icon: rocket\nkind: playbook\n"), "User")
            .Icon.ShouldBe("rocket");
        SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", "icon: M12 3 3 8l9 5 9-5ZM3 13l9 5 9-5\nkind: playbook\n"), "User")
            .Icon.ShouldBe("M12 3 3 8l9 5 9-5ZM3 13l9 5 9-5");
    }

    [Theory]
    [InlineData("Rocket")]
    [InlineData("rocket-ship")]
    [InlineData("🚀")]
    [InlineData("12 3 3 8Z")]
    [InlineData("M12 3\" onload=\"alert(1)")]
    [InlineData("M12 3<script>")]
    public void ShouldRejectUnknownIcons(string icon) =>
        Should.Throw<ArgumentException>(() =>
            SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", $"icon: {icon}\nkind: playbook\n"), "User"))
            .Message.ShouldContain("rocket");

    [Theory]
    [InlineData("[\"Compact\"]")]
    [InlineData("[\"compact\", \"compact\"]")]
    [InlineData("[\"-compact\"]")]
    [InlineData("[\"compact now\"]")]
    [InlineData("[\"#\"]")]
    [InlineData("[\"c##\"]")]
    [InlineData("[\"c#script\"]")]
    [InlineData("[\"1c-\"]")]
    [InlineData("[\"a--b\"]")]
    [InlineData("[\"1C\"]")]
    public void ShouldRejectInvalidAliases(string aliases) =>
        Should.Throw<ArgumentException>(() =>
            SkillMarkdown.Parse(Playbook.Replace("kind: playbook\n", $"kind: playbook\naliases: {aliases}\n"), "User"));

    [Fact]
    public void ShouldKeepAnMcpToolNameAsTheServerSpellsIt()
    {
        var skill = SkillMarkdown.Parse(Playbook.Replace("allowed-tools: app_read", "allowed-tools: 1C_EditMetadata get-file"), "User");

        skill.AllowedTools.ShouldBe(["1C_EditMetadata", "get-file"]);
    }

    [Fact]
    public void ShouldReadToolsFromEitherTheStandardLineOrTheOlderArray()
    {
        var spaced = SkillMarkdown.Parse(Playbook, "User");
        var array = SkillMarkdown.Parse(Playbook.Replace("allowed-tools: app_read", "allowed-tools: [\"app_read\",\"ask_user\"]"), "User");
        var legacy = SkillMarkdown.Parse(Playbook.Replace("allowed-tools: app_read", "tools: [\"app_read\",\"ask_user\"]"), "User");
        var both = SkillMarkdown.Parse(Playbook.Replace("allowed-tools: app_read", "allowed-tools: app_read\ntools: [\"app_read\"]"), "User");

        spaced.AllowedTools.ShouldBe(["app_read"]);
        array.AllowedTools.ShouldBe(["app_read", "ask_user"]);
        legacy.AllowedTools.ShouldBe(["app_read", "ask_user"]);
        both.AllowedTools.ShouldBe(["app_read"]);
    }

    [Fact]
    public void ShouldDropToolNamesAnotherClientUsesOnTheStandardLine() =>
        SkillMarkdown.Parse(Playbook.Replace("allowed-tools: app_read", "allowed-tools: Bash(git:*) app_read"), "User")
            .AllowedTools.ShouldBe(["app_read"]);

    [Theory]
    [InlineData("kind: playbook", "kind: script")]
    [InlineData("kind: playbook", "kind: executor")]
    [InlineData("allowed-tools: app_read", "allowed-tools: app_read\nresult: {\"type\":\"object\"}")]
    [InlineData("allowed-tools: app_read", "tools: [\"app.read\"]")]
    [InlineData("allowed-tools: app_read", "tools: [\"app read\"]")]
    public void ShouldRejectInconsistentKinds(string from, string to)
    {
        Should.Throw<ArgumentException>(() => SkillMarkdown.Parse(Playbook.Replace(from, to), "User"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("\"\"")]
    [InlineData("\"{\\\"focus\\\":\\\"tests\\\"}\"")]
    public async Task ShouldTreatMissingOrStringParametersAsTheObject(string? raw)
    {
        var projectId = Guid.CreateVersion7();
        var parameters = raw is null ? default : JsonSerializer.Deserialize<JsonElement>(raw);

        var result = await Runner(projectId).RunAsync(
            new SkillInvocation("project-describe-short", projectId, parameters), CancellationToken.None);

        result.Status.ShouldBe("Completed", result.Message);
        result.Output!.Value.GetProperty("arguments").ValueKind.ShouldBe(JsonValueKind.Object);
    }

    [Fact]
    public async Task ShouldShowTheSchemaWhenParametersDoNotMatch()
    {
        var projectId = Guid.CreateVersion7();

        var result = await Runner(projectId).RunAsync(new SkillInvocation("project-describe-short", projectId,
            JsonSerializer.SerializeToElement(new { unknown = 1 })), CancellationToken.None);

        result.Status.ShouldBe("Failed");
        result.Message.ShouldContain("\"focus\"");
    }

    [Fact]
    public async Task ShouldTakeQuotedScalarsAsTheDeclaredType()
    {
        var result = await new SkillRunner(new BuiltInSkillCatalog(), BuiltInRenameSkill()).RunAsync(new SkillInvocation(
            "chat-context-compact", Guid.CreateVersion7(),
            JsonSerializer.SerializeToElement(new { action = "compact", target_tokens = "1500" })), CancellationToken.None);

        result.Status.ShouldBe("Completed", result.Message);
        var arguments = result.Output!.Value.GetProperty("arguments");
        arguments.GetProperty("target_tokens").GetInt32().ShouldBe(1500);
        arguments.GetProperty("action").GetString().ShouldBe("compact");
    }

    [Fact]
    public async Task ShouldNameTheArgumentThatFailsTheSchema()
    {
        var result = await new SkillRunner(new BuiltInSkillCatalog(), BuiltInRenameSkill()).RunAsync(new SkillInvocation(
            "chat-context-compact", Guid.CreateVersion7(),
            JsonSerializer.SerializeToElement(new { target_tokens = "many" })), CancellationToken.None);

        result.Status.ShouldBe("Failed");
        result.Message.ShouldContain("/target_tokens");
    }

    private static ChatRenameSkill BuiltInRenameSkill() => new(new BuiltInSkillCatalog(),
        Mock.Of<IChatService>(), Mock.Of<IProjectService>(), Mock.Of<IGlobalSettingsRepository>(),
        Mock.Of<IGlobalSecretStore>(), Mock.Of<IChatCompletionClient>(), Mock.Of<IAppDataChangeSignal>(),
        NullLogger<ChatRenameSkill>.Instance);

    private static SkillRunner Runner(Guid projectId)
    {
        var catalog = new Mock<ISkillCatalog>();
        catalog.Setup(item => item.GetByIdAsync("project-describe-short", projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(SkillMarkdown.Parse(Playbook, "User"));
        return new SkillRunner(catalog.Object, new ChatRenameSkill(new BuiltInSkillCatalog(),
            Mock.Of<IChatService>(), Mock.Of<IProjectService>(), Mock.Of<IGlobalSettingsRepository>(),
            Mock.Of<IGlobalSecretStore>(), Mock.Of<IChatCompletionClient>(), Mock.Of<IAppDataChangeSignal>(),
            NullLogger<ChatRenameSkill>.Instance));
    }

    [Fact]
    public async Task ShouldHandPlaybookInstructionsAndContextToTheCaller()
    {
        var projectId = Guid.CreateVersion7();
        var chatId = Guid.CreateVersion7();
        var branchId = Guid.CreateVersion7();
        var catalog = new Mock<ISkillCatalog>();
        catalog.Setup(item => item.GetByIdAsync("project-describe-short", projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(SkillMarkdown.Parse(Playbook, "User"));
        var runner = new SkillRunner(catalog.Object, new ChatRenameSkill(new BuiltInSkillCatalog(),
            Mock.Of<IChatService>(), Mock.Of<IProjectService>(), Mock.Of<IGlobalSettingsRepository>(),
            Mock.Of<IGlobalSecretStore>(), Mock.Of<IChatCompletionClient>(), Mock.Of<IAppDataChangeSignal>(),
            NullLogger<ChatRenameSkill>.Instance));

        var result = await runner.RunAsync(new SkillInvocation("project-describe-short", projectId,
            JsonSerializer.SerializeToElement(new { focus = "tests" }), chatId, branchId), CancellationToken.None);

        result.Status.ShouldBe("Completed");
        var output = result.Output!.Value;
        output.GetProperty("kind").GetString().ShouldBe("playbook");
        output.GetProperty("instructions").GetString()!.ShouldStartWith("1. Read the project");
        output.GetProperty("arguments").GetProperty("focus").GetString().ShouldBe("tests");
        output.GetProperty("context").GetProperty("chatId").GetGuid().ShouldBe(chatId);
        output.GetProperty("context").GetProperty("branchId").GetGuid().ShouldBe(branchId);
        // Even a short body says where the whole skill is: a later turn may compact this result.
        output.GetProperty("instructions").GetString()!.ShouldContain("app_read resource=Skills");
    }

    [Fact]
    public async Task ShouldCutAPlaybookTooLongForOneResultAndSaySo()
    {
        var projectId = Guid.CreateVersion7();
        var body = string.Join("\n", Enumerable.Range(1, 2_000).Select(step => $"{step}. Do a real step."));
        var document = Playbook.Replace("1. Read the project", body, StringComparison.Ordinal);
        var catalog = new Mock<ISkillCatalog>();
        catalog.Setup(item => item.GetByIdAsync("project-describe-short", projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(SkillMarkdown.Parse(document, "User"));

        var result = await new SkillRunner(catalog.Object, BuiltInRenameSkill()).RunAsync(
            new SkillInvocation("project-describe-short", projectId, default), CancellationToken.None);

        var instructions = result.Output!.Value.GetProperty("instructions").GetString()!;
        // A tool result this long is compacted to its beginning and end in a later request, so the cut
        // is made where the model can be told about it and where the rest can be read.
        instructions.Length.ShouldBeLessThan(21_000);
        instructions.ShouldContain("cut at 20000 characters and are incomplete");
        instructions.ShouldNotContain("2000. Do a real step.");
        instructions.ShouldEndWith("returns nothing new.]");
    }
}
