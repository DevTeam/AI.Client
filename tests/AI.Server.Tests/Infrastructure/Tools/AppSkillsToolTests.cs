namespace AI.Infrastructure.Tests.Tools;

using System.Runtime.CompilerServices;
using System.Text.Json;
using AI.Application.Chat;
using AI.Application.Chats;
using AI.Application.Projects;
using AI.Application.Settings;
using AI.Application.Skills;
using AI.Application.Tools;
using AI.Contracts.Chats;
using AI.Contracts.Projects;
using AI.Contracts.Settings;
using AI.Contracts.Tools;
using AI.FileSystem;
using AI.Infrastructure.Storage;
using AI.Infrastructure.Tests.Storage;
using AI.Infrastructure.Tools;
using AI.Server.Hosting;
using Moq;
using Shouldly;
using Xunit;

[Trait("Category", "Integration")]
public sealed class AppSkillsToolTests
{
    private const string CustomSkill = """
        ---
        name: short-summary
        description: Produce a brief summary.
        parameters: {"type":"object","properties":{},"additionalProperties":false}
        result: {"type":"string"}
        tools: []
        ---

        Return a JSON string with a short summary.
        """;

    [Fact]
    public async Task ShouldDiscoverWorkspaceSkillsByPathAndEnforceBothInvocationFlags()
    {
        var token = TestContext.Current.CancellationToken;
        var files = new MemoryFileSystem(new SystemPath());
        await using var composition = new SubtaskComposition(new ServerOptions("data", null, true), files,
            new StaticCompletion(), Mock.Of<IToolSessionFactory>());
        var project = await composition.Projects.CreateAsync(new CreateProjectRequest("Workspace", ""), token);
        var root = Path.GetFullPath("workspace-skill-test");
        var web = Path.Combine(root, "src", "Web");
        var server = Path.Combine(root, "src", "Server");
        await composition.Projects.AddDirectoryGrantAsync(project.Id, project.Revision,
            new DirectoryGrantSettings(Guid.NewGuid(), "Workspace", root, true, ["read"]), token);
        var rootDocument = """
            ---
            name: verify
            description: >-
              Verify the
              workspace.
            ---
            Follow the root procedure.
            """;
        var nestedDocument = """
            ---
            name: verify
            description: Verify the web interface.
            user-invocable: false
            ---
            Follow the web procedure with $ARGUMENTS.
            """;
        var manualDocument = """
            ---
            name: publish-report
            description: Publish a report by request.
            disable-model-invocation: true
            ---
            Follow the manual procedure.
            """;
        var nestedFile = Path.Combine(web, ".agents", "skills", "verify", "SKILL.md");
        await files.WriteTextAsync(Path.Combine(root, ".agents", "skills", "verify", "SKILL.md"), rootDocument, token);
        await files.WriteTextAsync(nestedFile, nestedDocument, token);
        await files.WriteTextAsync(Path.Combine(web, ".github", "skills", "publish-report", "SKILL.md"), manualDocument, token);
        await files.WriteTextAsync(Path.Combine(web, ".claude", "skills", "verify", "SKILL.md"), nestedDocument, token);
        var chat = await composition.Chats.CreateAsync(project.Id, new CreateChatRequest("Verify"), token);
        var run = new ToolRunContext(project.Id, chat.Id, chat.Id, true);
        const string nested = "src/Web:verify";
        const string manual = "src/Web:publish-report";
        await using var session = await composition.Sessions.OpenAsync([], run, token);

        async Task<ToolCallResult> Call(IToolSession active, string name, object arguments) =>
            await active.CallAsync(active.Tools.Single(tool => tool.OriginalName == name),
                JsonSerializer.Serialize(arguments), null, token);

        var rootMatch = await Call(session, "skill_search", new { query = "verify", targetPath = server });
        rootMatch.StructuredContent!.Value.GetProperty("skills")[0].GetProperty("id").GetString().ShouldBe("@root:verify");
        (await composition.Skills.GetByIdAsync("verify", project.Id, token))!.Description.ShouldBe("Verify the workspace.");
        var webMatch = await Call(session, "skill_search", new { query = "verify", targetPath = web });
        webMatch.StructuredContent!.Value.GetProperty("skills")[0].GetProperty("id").GetString().ShouldBe(nested);
        var diagnostic = await Call(session, "app_read", new { resource = "WorkspaceSkillDiagnostics" });
        diagnostic.StructuredContent!.Value.GetProperty("total").GetInt32().ShouldBe(1);

        (await Call(session, "run_skill", new { skillId = nested, targetPath = server })).IsError.ShouldBeTrue();
        (await Call(session, "run_skill", new { skillId = manual, targetPath = web })).IsError.ShouldBeTrue();
        var hidden = await Call(session, "app_read", new { resource = "Skills", query = manual, targetPath = web });
        hidden.StructuredContent!.Value.GetProperty("total").GetInt32().ShouldBe(0);
        var loaded = await Call(session, "run_skill", new { skillId = nested, targetPath = web, parameters = new { arguments = "the home page" } });
        loaded.IsError.ShouldBeFalse(loaded.ModelContent);
        loaded.StructuredContent!.Value.GetProperty("output").GetProperty("instructions").GetString()
            .ShouldNotBeNull().ShouldContain("Follow the web procedure with the home page.");

        var manualId = (await composition.Skills.GetByIdAsync(manual, project.Id, token))!.InvocationId;
        manualId.ShouldNotBe(manual);
        await using var manualSession = await composition.Sessions.OpenAsync([], run with { InvokedSkillId = manualId }, token);
        (await Call(manualSession, "run_skill", new { skillId = manualId })).IsError.ShouldBeFalse();
        await files.WriteTextAsync(nestedFile, nestedDocument.Replace("the web procedure", "the updated procedure", StringComparison.Ordinal), token);
        (await composition.Skills.GetByIdAsync(nested, project.Id, token))!.Content.ShouldContain("the updated procedure");

        var disabled = await Call(session, "app_instructions", new
        {
            operationId = Guid.NewGuid(), revision = 0, includeWorkspaceSkills = false
        });
        disabled.IsError.ShouldBeFalse(disabled.ModelContent);
        (await composition.Skills.GetByIdAsync(nested, project.Id, token)).ShouldBeNull();
    }

    /// <summary>
    /// In a monorepo two subtrees can hold skills of the same name. Work done in one of them must
    /// not decide which one an explicit target path answers for.
    /// </summary>
    [Fact]
    public async Task ShouldAnswerAnExplicitTargetPathOnlyFromItsOwnSubtree()
    {
        var token = TestContext.Current.CancellationToken;
        var files = new MemoryFileSystem(new SystemPath());
        await using var composition = new SubtaskComposition(new ServerOptions("data", null, true), files,
            new StaticCompletion(), Mock.Of<IToolSessionFactory>());
        var project = await composition.Projects.CreateAsync(new CreateProjectRequest("Workspace", ""), token);
        var root = Path.GetFullPath("workspace-target-path-test");
        var checkout = Path.Combine(root, "src", "Web", "Checkout");
        var api = Path.Combine(root, "src", "Api");
        await composition.Projects.AddDirectoryGrantAsync(project.Id, project.Revision,
            new DirectoryGrantSettings(Guid.NewGuid(), "Workspace", root, true, ["read"]), token);
        static string Document(string title) => $"""
            ---
            name: verify
            description: Verify the {title}.
            ---
            Follow the {title} procedure with $ARGUMENTS.
            """;
        await files.WriteTextAsync(Path.Combine(checkout, ".agents", "skills", "verify", "SKILL.md"),
            Document("checkout"), token);
        await files.WriteTextAsync(Path.Combine(api, ".agents", "skills", "verify", "SKILL.md"),
            Document("api"), token);
        var chat = await composition.Chats.CreateAsync(project.Id, new CreateChatRequest("Verify"), token);
        async Task<ToolCallResult> Call(IToolSession active, string name, object arguments) =>
            await active.CallAsync(active.Tools.Single(tool => tool.OriginalName == name),
                JsonSerializer.Serialize(arguments), null, token);

        // The deeper of the two paths, so a lookup that simply prefers the longest one picks it.
        var observed = new WorkspaceSkillPaths();
        observed.Observe("read_text_file", JsonSerializer.Serialize(new { path = Path.Combine(checkout, "AGENTS.md") }));
        await using var session = await composition.Sessions.OpenAsync([],
            new ToolRunContext(project.Id, chat.Id, chat.Id, true, ObservedSkillPaths: observed), token);

        var found = await Call(session, "skill_search", new { query = "verify", targetPath = api });
        found.IsError.ShouldBeFalse(found.ModelContent);
        found.StructuredContent!.Value.GetProperty("skills")[0].GetProperty("id").GetString().ShouldBe("src/Api:verify");
        var loaded = await Call(session, "run_skill",
            new { skillId = "src/Api:verify", targetPath = api, parameters = new { arguments = "the api" } });
        loaded.IsError.ShouldBeFalse(loaded.ModelContent);
        loaded.StructuredContent!.Value.GetProperty("output").GetProperty("instructions").GetString()
            .ShouldNotBeNull().ShouldContain("Follow the api procedure with the api.");

        // The same paths without an explicit one: the work done in Checkout decides, as before.
        var noticed = await Call(session, "skill_search", new { query = "verify" });
        noticed.StructuredContent!.Value.GetProperty("skills")[0].GetProperty("id").GetString()
            .ShouldBe("src/Web/Checkout:verify");
    }

    [Fact]
    public async Task ShouldDiscoverAndLoadCliSetupWithoutChangingProjectAccess()
    {
        await using var composition = new SubtaskComposition(new ServerOptions("data", null, true),
            new MemoryFileSystem(), Mock.Of<IChatCompletionClient>(), Mock.Of<IToolSessionFactory>());
        var project = await composition.Projects.CreateAsync(new CreateProjectRequest("CLI", ""), CancellationToken.None);
        var chat = await composition.Chats.CreateAsync(project.Id, new CreateChatRequest("CLI"), CancellationToken.None);
        await using var session = await composition.Sessions.OpenAsync([],
            new ToolRunContext(project.Id, chat.Id, chat.Id, true), TestContext.Current.CancellationToken);
        var search = session.Tools.Single(tool => tool.OriginalName == "skill_search");
        var run = session.Tools.Single(tool => tool.OriginalName == "run_skill");

        var found = await session.CallAsync(search, """{"query":"cli-setup"}""", null, TestContext.Current.CancellationToken);
        found.IsError.ShouldBeFalse();
        found.StructuredContent!.Value.GetProperty("skills")[0].GetProperty("id").GetString().ShouldBe("code-cli-configure");
        var loaded = await session.CallAsync(run,
            """{"skillId":"code-cli-configure","parameters":{"cli":"gh","error":"Access denied to configuration"}}""",
            null, TestContext.Current.CancellationToken);
        loaded.IsError.ShouldBeFalse(loaded.StructuredContent?.GetRawText());
        loaded.StructuredContent!.Value.GetProperty("status").GetString().ShouldBe("Completed");
        loaded.StructuredContent.Value.GetProperty("output").GetProperty("instructions").GetString()!.ShouldContain("AddDirectoryGrants");
        (await composition.Projects.GetAsync(project.Id, CancellationToken.None))!.DirectoryGrants.ShouldBeEmpty();
    }

    [Fact]
    public async Task ShouldDiscoverAndInvokeSkillThroughAppMcpSession()
    {
        await using var composition = new SubtaskComposition(
            new ServerOptions("data", null, true), new MemoryFileSystem(),
            Mock.Of<IChatCompletionClient>(), Mock.Of<IToolSessionFactory>());
        var projects = composition.Projects;
        var chats = composition.Chats;
        var projectId = (await projects.CreateAsync(new CreateProjectRequest("Test", ""), CancellationToken.None)).Id;
        var chatId = (await chats.CreateAsync(projectId, new CreateChatRequest("Test"), CancellationToken.None)).Id;
        var factory = composition.Sessions;
        await using var session = await factory.OpenAsync([], new ToolRunContext(projectId, chatId, chatId, true),
            TestContext.Current.CancellationToken);
        var search = session.Tools.Single(tool => tool.OriginalName == "skill_search");
        var run = session.Tools.Single(tool => tool.OriginalName == "run_skill");

        search.ModelDefinition.Name.ShouldBe("mcp_app__skill_search");
        run.ModelDefinition.Name.ShouldBe("mcp_app__run_skill");
        run.ModelDefinition.Description.ShouldContain(search.ModelDefinition.Name);
        search.ModelDefinition.Description.ShouldContain(run.ModelDefinition.Name);

        var found = await session.CallAsync(search, """{"query":"rename chat"}""", null,
            TestContext.Current.CancellationToken);
        found.IsError.ShouldBeFalse();
        found.StructuredContent!.Value.GetProperty("skills")[0].GetProperty("id").GetString().ShouldBe("chat-rename");
        found.StructuredContent.Value.GetProperty("skills")[0].GetProperty("parametersSchema").ValueKind
            .ShouldBe(JsonValueKind.Null);

        var exact = await session.CallAsync(search, """{"query":"chat-rename"}""", null,
            TestContext.Current.CancellationToken);
        exact.StructuredContent!.Value.GetProperty("skills").GetArrayLength().ShouldBe(1);
        exact.StructuredContent.Value.GetProperty("skills")[0].GetProperty("parametersSchema")
            .GetProperty("required").EnumerateArray().Select(item => item.GetString())
            .ShouldBe(["chat_id", "mode"]);

        var browse = await session.CallAsync(search, """{"limit":1}""", null,
            TestContext.Current.CancellationToken);
        browse.StructuredContent!.Value.GetProperty("skills").GetArrayLength().ShouldBe(1);
        browse.StructuredContent.Value.GetProperty("guidance").GetString()!.ShouldContain("Showing 1 of");

        var arguments = JsonSerializer.Serialize(new
        {
            skillId = "chat-rename",
            parameters = new { chat_id = "current", mode = "requested", unexpected = true }
        });
        var rejected = await session.CallAsync(run, arguments, null, TestContext.Current.CancellationToken);
        rejected.IsError.ShouldBeTrue();
        rejected.StructuredContent!.Value.GetProperty("status").GetString().ShouldBe("Failed");

        // A playbook whose parameters are all optional runs without any, and says where it runs.
        var playbook = await session.CallAsync(run, """{"skillId":"chat-summary"}""", null,
            TestContext.Current.CancellationToken);
        playbook.IsError.ShouldBeFalse();
        var output = playbook.StructuredContent!.Value.GetProperty("output");
        output.GetProperty("kind").GetString().ShouldBe("playbook");
        output.GetProperty("context").GetProperty("chatId").GetGuid().ShouldBe(chatId);
        // Every playbook of several steps keeps the plan the user watches, without each saying so.
        playbook.StructuredContent.Value.GetProperty("message").GetString()
            .ShouldNotBeNull().ShouldContain("lay those steps out with it before the first one");
    }

    [Fact]
    public async Task ShouldSuggestBroaderSearchWhenAQueryHasNoMatches()
    {
        await using var composition = new SubtaskComposition(
            new ServerOptions("data", null, true), new MemoryFileSystem(),
            Mock.Of<IChatCompletionClient>(), Mock.Of<IToolSessionFactory>());
        var projectId = (await composition.Projects
            .CreateAsync(new CreateProjectRequest("Test", ""), CancellationToken.None)).Id;
        var chatId = (await composition.Chats
            .CreateAsync(projectId, new CreateChatRequest("Test"), CancellationToken.None)).Id;
        await using var session = await composition.Sessions.OpenAsync([],
            new ToolRunContext(projectId, chatId, chatId, true), TestContext.Current.CancellationToken);
        var search = session.Tools.Single(tool => tool.OriginalName == "skill_search");

        var result = await session.CallAsync(search, """{"query":"zzxqv qqwrt"}""", null,
            TestContext.Current.CancellationToken);

        result.IsError.ShouldBeFalse();
        var content = result.StructuredContent!.Value;
        content.GetProperty("matchedQuery").GetBoolean().ShouldBeFalse();
        content.GetProperty("guidance").GetString()!.ShouldContain("No skill matched");
        content.GetProperty("skills").GetArrayLength().ShouldBe(0);
        content.GetProperty("guidance").GetString()!.ShouldContain("broader");

        // A query the English metadata cannot match is refused with how to ask instead.
        var russian = await session.CallAsync(search, """{"query":"нарисуй схему"}""", null,
            TestContext.Current.CancellationToken);
        russian.IsError.ShouldBeTrue();
        russian.StructuredContent!.Value.GetProperty("guidance").GetString()!.ShouldContain("English words");
    }

    [Fact]
    public async Task ShouldSaveFindAndRunProjectSkillThroughAppMcpSession()
    {
        await using var composition = new SubtaskComposition(new ServerOptions("data", null, true),
            new MemoryFileSystem(), new StaticCompletion(), Mock.Of<IToolSessionFactory>());
        var settings = composition.Settings;
        var connectionId = Guid.CreateVersion7();
        await settings.SaveAsync(new GlobalSettings([new ConnectionSettings(connectionId, "Test",
            "https://example.test/v1", "model", true, true, false)], [], []), CancellationToken.None);
        var projectId = (await composition.Projects
            .CreateAsync(new CreateProjectRequest("Test", ""), CancellationToken.None)).Id;
        var chatId = (await composition.Chats
            .CreateAsync(projectId, new CreateChatRequest("Test"), CancellationToken.None)).Id;
        await using var session = await composition.Sessions.OpenAsync([],
            new ToolRunContext(projectId, chatId, chatId, true), TestContext.Current.CancellationToken);
        var manage = session.Tools.Single(tool => tool.OriginalName == "app_skills");
        var search = session.Tools.Single(tool => tool.OriginalName == "skill_search");
        var run = session.Tools.Single(tool => tool.OriginalName == "run_skill");

        var saved = await session.CallAsync(manage, JsonSerializer.Serialize(new
        {
            operation = "Save", operationId = Guid.CreateVersion7(), scope = "Project",
            content = CustomSkill, revision = 0
        }), null, TestContext.Current.CancellationToken);
        saved.IsError.ShouldBeFalse(saved.StructuredContent?.GetRawText());
        saved.StructuredContent!.Value.GetProperty("applied").GetBoolean().ShouldBeTrue();

        var found = await session.CallAsync(search, """{"query":"summary"}""", null,
            TestContext.Current.CancellationToken);
        found.StructuredContent!.Value.GetProperty("skills").EnumerateArray()
            .ShouldContain(item => item.GetProperty("id").GetString() == "short-summary");

        var executed = await session.CallAsync(run,
            """{"skillId":"short-summary","parameters":{}}""", null, TestContext.Current.CancellationToken);
        executed.IsError.ShouldBeFalse();
        executed.StructuredContent!.Value.GetProperty("status").GetString().ShouldBe("Completed");
        executed.StructuredContent.Value.GetProperty("output").GetString().ShouldBe("done");
    }

    [Theory]
    [InlineData("parameters", "{\"path\":{\"type\":\"string\"}}")]
    [InlineData("result", "{\"type\":\"unknown-type\"}")]
    public async Task ShouldRejectInvalidSchemaAndAllowCorrectedSave(string field, string schema)
    {
        await using var composition = new SubtaskComposition(new ServerOptions("data", null, true),
            new MemoryFileSystem(), Mock.Of<IChatCompletionClient>(), Mock.Of<IToolSessionFactory>());
        await using var session = await composition.Sessions.OpenAsync([],
            new ToolRunContext(Guid.Empty, Guid.Empty, Guid.Empty, true), TestContext.Current.CancellationToken);
        var manage = session.Tools.Single(tool => tool.OriginalName == "app_skills");
        var operationId = Guid.CreateVersion7();
        var original = field == "parameters"
            ? "parameters: {\"type\":\"object\",\"properties\":{},\"additionalProperties\":false}"
            : "result: {\"type\":\"string\"}";
        var rejected = await session.CallAsync(manage, JsonSerializer.Serialize(new
        {
            operation = "Save", operationId, scope = "User",
            content = CustomSkill.Replace(original, $"{field}: {schema}"), revision = 0
        }), null, TestContext.Current.CancellationToken);

        rejected.IsError.ShouldBeTrue();
        var error = rejected.StructuredContent!.Value;
        error.GetProperty("applied").GetBoolean().ShouldBeFalse();
        error.GetProperty("error").GetString()!.ShouldContain($"SKILL.md {field}");
        error.GetProperty("error").GetString()!.ShouldContain("properties");
        var catalog = composition.Skills;
        (await catalog.GetByIdAsync("short-summary", null, TestContext.Current.CancellationToken)).ShouldBeNull();

        var corrected = await session.CallAsync(manage, JsonSerializer.Serialize(new
        {
            operation = "Save", operationId, scope = "User", content = CustomSkill, revision = 0
        }), null, TestContext.Current.CancellationToken);
        corrected.IsError.ShouldBeFalse();
        corrected.StructuredContent!.Value.GetProperty("applied").GetBoolean().ShouldBeTrue();
        corrected.StructuredContent.Value.GetProperty("replayed").GetBoolean().ShouldBeFalse();
        (await catalog.GetByIdAsync("short-summary", null, TestContext.Current.CancellationToken))!.Revision.ShouldBe(1);
    }

    private sealed class StaticCompletion : IChatCompletionClient
    {
        public Task<ChatCompletionResponse> CompleteAsync(ChatCompletionRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatCompletionChunk> StreamAsync(ChatCompletionRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ChatCompletionChunk("\"done\"");
        }
    }
}
