namespace AI.Infrastructure.Tests.Tools;

using System.Text.Json;
using AI.Application.Schemas;
using AI.Application.Tools;
using AI.Contracts.Tools;
using AI.Contracts.Settings;
using AI.Infrastructure.Tools;
using Moq;
using Shouldly;
using Xunit;

public sealed class DefaultToolSessionFactoryTests
{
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
