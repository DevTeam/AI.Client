namespace AI.Infrastructure.Tests.Tools;

using System.Text.Json;
using AI.FileSystem;
using AI.Application.Schemas;
using AI.Application.Skills;
using AI.Application.Tools;
using AI.Contracts.Tools;
using AI.Contracts.Settings;
using AI.Infrastructure.Tools;
using Moq;
using Shouldly;
using Xunit;

public sealed class DefaultToolSessionFactoryTests
{
    [Fact]
    public async Task AssistReusesAnExclusiveSessionUntilGrantsChange()
    {
        var users = new Mock<AI.Application.Users.IUserContext>();
        users.SetupGet(context => context.Current).Returns(AI.Domain.Users.UserId.Local);
        await using var pool = new AssistSessionPool(users.Object);
        var run = new ToolRunContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true);
        var starts = 0;
        var alive = new TaskCompletionSource();
        Task<AssistConnection> Start()
        {
            starts++;
            return Task.FromResult(new AssistConnection(Mock.Of<IToolSession>(), alive.Task));
        }

        await (await pool.RentAsync(run, "edit", Start, CancellationToken.None)).DisposeAsync();
        await (await pool.RentAsync(run, "edit", Start, CancellationToken.None)).DisposeAsync();
        starts.ShouldBe(1);
        await (await pool.RentAsync(run, "read", Start, CancellationToken.None)).DisposeAsync();
        starts.ShouldBe(2);
        await pool.InvalidateAsync(run);
        await (await pool.RentAsync(run, "read", Start, CancellationToken.None)).DisposeAsync();
        starts.ShouldBe(3);
        alive.SetResult();
        await (await pool.RentAsync(run, "read", Start, CancellationToken.None)).DisposeAsync();
        starts.ShouldBe(4);
    }

    [Fact]
    public async Task AssistUsesOnlyRecursiveReadGrants()
    {
        var factory = new AssistToolSessionFactory(new ToolResultModelProjector(), new JsonSchemaCache(), new LocalToolEnvironment(), new SystemFileSystem(), Mock.Of<IAssistSessionPool>(), new AI.FileSystem.SystemPath(), ComponentFixture.Create());
        var root = AppContext.BaseDirectory;
        await using var empty = await factory.OpenAsync([new(root, false, ["read"]), new(root, true, ["edit"])],
            ToolRunContext.None, CancellationToken.None);
        empty.Tools.ShouldBeEmpty();
        await using var session = await factory.OpenAsync([new(root, true, ["read"])], ToolRunContext.None, CancellationToken.None);
        session.Tools.ShouldContain(tool => tool.OriginalName == "find_symbol" && tool.ServerId == McpComponents.Assist.Id);
        session.Tools.ShouldNotContain(tool => tool.OriginalName == "apply_change");
        session.Tools.Single(tool => tool.OriginalName == "session_load").Descriptor.Annotations!.ReadOnlyHint.ShouldBe(false);
        var list = session.Tools.Single(tool => tool.OriginalName == "sessions_list");
        var result = await session.CallAsync(list, "{}", null, CancellationToken.None);
        result.IsError.ShouldBeFalse();
        JsonElement.Parse(result.ModelContent).GetProperty("status").GetString().ShouldBe("ok");
        var status = session.Tools.Single(tool => tool.OriginalName == "session_status");
        var failure = await session.CallAsync(status, """{"session":"not-a-served-root"}""", null, CancellationToken.None);
        failure.IsError.ShouldBeTrue();
        var model = JsonElement.Parse(failure.ModelContent);
        model.GetProperty("status").GetString().ShouldBe("error");
        JsonElement.DeepEquals(model, failure.StructuredContent!.Value).ShouldBeTrue();
        JsonElement.DeepEquals(model, JsonElement.Parse(failure.Content.Single().Text!)).ShouldBeTrue();
    }

    [Fact]
    public async Task AssistSkipsMissingRootsAndDeniedParentsWithoutGrantingEdit()
    {
        var files = new Mock<IFileSystem>();
        var allowed = AppContext.BaseDirectory;
        var denied = Path.GetFullPath("blocked");
        var nested = Path.Combine(denied, "child");
        var missing = Path.GetFullPath("missing");
        files.Setup(fs => fs.DirectoryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, CancellationToken _) => path == allowed || path == nested || path == denied);
        files.Setup(fs => fs.ListFilesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<string>());
        files.Setup(fs => fs.ListFilesAsync(denied, "*.slnx", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException());
        var factory = new AssistToolSessionFactory(new ToolResultModelProjector(), new JsonSchemaCache(),
            new LocalToolEnvironment(), files.Object, Mock.Of<IAssistSessionPool>(), new AI.FileSystem.SystemPath(), ComponentFixture.Create());
        ToolDirectoryGrant[] unavailable = [new(nested, true, ["read", "edit"]), new(missing, true, ["read"])];
        await using var empty = await factory.OpenAsync(unavailable, ToolRunContext.None, CancellationToken.None);
        empty.Tools.ShouldBeEmpty();
        await using var session = await factory.OpenAsync([.. unavailable, new(allowed, true, ["read"])],
            ToolRunContext.None, CancellationToken.None);
        session.Tools.ShouldContain(tool => tool.OriginalName == "find_symbol");
        session.Tools.ShouldNotContain(tool => tool.OriginalName == "apply_change");
    }

    [Fact]
    public async Task AssistAppliesAndUndoesOnlyEditablePlans()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var writable = directory.CreateSubdirectory("editable").FullName;
            var other = directory.CreateSubdirectory("other").FullName;
            var target = Path.Combine(writable, "A.cs");
            var denied = Path.Combine(other, "A.cs");
            const string source = "class A {}";
            File.WriteAllText(target, source);
            File.WriteAllText(denied, source);
            var files = new Mock<IFileSystem>();
            files.Setup(fs => fs.DirectoryExistsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            files.Setup(fs => fs.GetAttributesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string path, CancellationToken _) => Task.FromResult(File.GetAttributes(path)));
            var factory = new AssistToolSessionFactory(new ToolResultModelProjector(), new JsonSchemaCache(),
                new LocalToolEnvironment(), files.Object, Mock.Of<IAssistSessionPool>(), new AI.FileSystem.SystemPath(), ComponentFixture.Create());
            await using var session = await factory.OpenAsync([new(writable, true, ["read", "edit"]),
                new(other, true, ["read", "write"]), new(other, false, ["read", "edit"])],
                ToolRunContext.None, CancellationToken.None);
            var catalog = (await ComponentFixture.AssistAsync()).ShouldNotBeNull().Skills;
            var covered = new HashSet<string>();
            foreach (var id in new[] { "code-map", "code-impact", "code-diagnose", "code-change" })
            {
                var tools = catalog.Single(item => item.Id == id).ShouldNotBeNull().AllowedTools.ShouldNotBeNull();
                tools.Contains("apply_change").ShouldBe(id == "code-change");
                covered.UnionWith(tools.Except(["tool_search", "read_text_file", "grep_files", "search_files", "ask_user"]));
            }
            var declared = session.Tools.Select(tool => tool.OriginalName).ToHashSet();
            if (!declared.Contains("validate_change"))
                covered.ExceptWith(["validate_change", "find_unused_symbols", "extract_method_preview",
                    "move_type_preview", "change_signature_preview", "organize_usings_preview"]);
            covered.Order().ShouldBe(declared.Order());

            Task<ToolCallResult> Call(string name, object args) => session.CallAsync(
                session.Tools.Single(tool => tool.OriginalName == name), JsonSerializer.Serialize(args), null, CancellationToken.None);
            async Task<string> Preview(string sessionId)
            {
                var result = await Call("add_using_preview", new { session = sessionId, file = "A.cs", @namespace = "System" });
                result.IsError.ShouldBeFalse(result.ModelContent);
                return result.StructuredContent!.Value.GetProperty("planId").GetString()!;
            }

            var unknown = await Call("apply_change", new { session = "editable", planId = "missing" });
            unknown.StructuredContent!.Value.GetProperty("code").GetString().ShouldBe("plan_unknown");
            JsonElement.Parse(unknown.ModelContent).GetProperty("status").GetString().ShouldBe("refused");
            JsonElement.DeepEquals(unknown.StructuredContent.Value, JsonElement.Parse(unknown.Content.Single().Text!)).ShouldBeTrue();
            var blocked = await Preview("other");
            (await Call("apply_change", new { session = "other", planId = blocked })).IsError.ShouldBeTrue();
            File.ReadAllText(denied).ShouldBe(source);
            var plan = await Preview("editable");
            var applied = await Call("apply_change", new { session = "editable", planId = plan });
            applied.IsError.ShouldBeFalse(applied.ModelContent);
            File.ReadAllText(target).ShouldContain("using System;");
            var reused = await Call("apply_change", new { session = "editable", planId = plan });
            reused.StructuredContent!.Value.GetProperty("code").GetString().ShouldBe("plan_applied");
            var undo = applied.StructuredContent!.Value.GetProperty("undoPlanId").GetString();
            (await Call("apply_change", new { session = "editable", planId = undo })).IsError.ShouldBeFalse();
            File.ReadAllText(target).ShouldBe(source);

            var replaced = await Preview("editable");
            files.Setup(fs => fs.GetAttributesAsync(target, It.IsAny<CancellationToken>()))
                .ReturnsAsync(FileAttributes.ReparsePoint);
            (await Call("apply_change", new { session = "editable", planId = replaced })).IsError.ShouldBeTrue();
            File.ReadAllText(target).ShouldBe(source);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData("process_run", "workingDirectory")]
    [InlineData("process_run_sandboxed", "workingDirectory")]
    [InlineData("cs_run", "workingDirectory")]
    [InlineData("search_files", "path")]
    public async Task DefaultsAreAppliedBeforeValidationAndExplicitPathsWin(string name, string key)
    {
        var root = Path.GetFullPath("project");
        var descriptor = new ModelContextProtocol.Protocol.Tool
        {
            Name = name,
            InputSchema = JsonSerializer.SerializeToElement(new { type = "object", required = new[] { key } })
        };
        await using var session = new McpToolSession((_, _) => throw new InvalidOperationException(),
            () => ValueTask.CompletedTask, [descriptor], DefaultMcpServer.Id, ToolRef.BuiltInPrefix,
            true, Mock.Of<IToolResultModelProjector>(), new JsonSchemaCache()) { PrimaryDirectory = root };
        string? Resolve(string json) => JsonElement.Parse(session.ValidateArguments(session.Tools.Single(), json))
            .GetProperty(key).GetString();

        Resolve("{}").ShouldBe(root);
        Resolve(JsonSerializer.Serialize(new Dictionary<string, string> { [key] = "src" })).ShouldBe(Path.Combine(root, "src"));
        var other = Path.GetFullPath("other");
        Resolve(JsonSerializer.Serialize(new Dictionary<string, string> { [key] = other })).ShouldBe(other);
    }

    /// <summary>
    /// Commands and scripts always run in the sandbox, which opens exactly these grants, so the grants
    /// are all the server is told: there is no switch to pass any more.
    /// </summary>
    [Fact]
    public void ShouldHandTheServerTheProjectGrantsAndTheChatTemporaryDirectory()
    {
        var temporary = new Mock<IChatTemporaryDirectory>();
        temporary.Setup(item => item.GetOrCreate(It.IsAny<Guid>(), It.IsAny<Guid>())).Returns(@"C:\temp\chat");
        var factory = new DefaultToolSessionFactory(Mock.Of<IToolResultModelProjector>(), new JsonSchemaCache(),
            temporary.Object, new LocalToolEnvironment());
        var run = ToolRunContext.None with { ProjectId = Guid.NewGuid(), ChatId = Guid.NewGuid() };

        var environment = factory.CreateEnvironment([new ToolDirectoryGrant(@"C:\work", true, ["read"])], run);

        var grants = JsonElement.Parse(environment[DefaultToolSessionFactory.DirectoryGrantsVariable]!)
            .EnumerateArray().Select(grant => (Root: grant.GetProperty("root").GetString(), Purpose: grant.GetProperty("purpose").GetString()))
            .ToArray();
        grants.ShouldBe([(@"C:\work", "project"), (@"C:\temp\chat", "chatTemporary")]);
        environment.Keys.ShouldNotContain(key => key.Contains("SANDBOX", StringComparison.Ordinal));
    }
}
