namespace AI.Infrastructure.Tests.Tools;

using AI.Application.Tools;
using AI.Application.Workspace;
using AI.Application.Chats;
using AI.Application.Chat;
using AI.Application.Resources;
using AI.Contracts.Chats;
using AI.Contracts.Workspace;
using AI.Application.Runs;
using AI.Application.Notifications;
using AI.Contracts.Runs;
using Moq;
using AI.Application.Schemas;
using AI.Application.Users;
using AI.Domain.Users;
using AI.Contracts.Tools;
using AI.Infrastructure.Tools;
using AI.Mcp.App;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Shouldly;
using System.Text.Json;
using Xunit;

[Trait("Category", "Integration")]
public sealed class McpToolSessionTests
{
    [Fact]
    public async Task LeadShouldResolveTheImmediateParentWithoutChangingExplicitAddresses()
    {
        var project = Guid.NewGuid();
        var chat = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var member = Guid.NewGuid();
        var token = TestContext.Current.CancellationToken;
        var chats = new Mock<IChatService>();
        chats.Setup(item => item.GetAsync(project, chat, It.IsAny<CancellationToken>())).ReturnsAsync(
            new ChatDetails(chat, project, "Nested", default, default, 1, null, [],
                [new ChatBranchView(chat, null, "Main"), new ChatBranchView(parent, null, "Lead", chat),
                 new ChatBranchView(member, member, "Bo", parent, member, Member: new TeamMember("Bo", "Tests"))]));
        var dispatcher = new Mock<IChatRunDispatcher>();
        dispatcher.Setup(item => item.SubmitFromRunAsync(It.IsAny<Guid>(), It.IsAny<Guid>(),
                It.IsAny<SubmitChatMessageRequest>(), It.IsAny<AI.Domain.Chats.ChatMessageSender>(), It.IsAny<CancellationToken>()))
            .Returns((Guid p, Guid c, SubmitChatMessageRequest request, AI.Domain.Chats.ChatMessageSender sender, CancellationToken _) =>
                Task.FromResult(new ChatRunSnapshot(p, c, request.BranchId!.Value, ChatRunStatus.Generating, "", [], false, null, 1)));
        var users = new AmbientUserContext();
        using var scope = users.Enter(UserId.Local);
        var reply = new AppToolReply();
        var writes = new AppWrites(new AppOperationLog(), Mock.Of<IAppDataChangeSignal>(), reply);
        var factory = Factory(new AppRunsTool(() => dispatcher.Object, writes, reply,
            new MessageTargetResolver(chats.Object, new TeamAssignmentPolicy())), reply, users);
        await using var session = await factory.OpenAsync([], new ToolRunContext(project, chat, member, true), token);
        var tool = session.Tools.Single();
        async Task<ToolCallResult> Send(object args) =>
            await session.CallAsync(tool, JsonSerializer.Serialize(args), null, token);
        var relative = new { operation = "Submit", target = "Lead", intent = "Done", content = "Verified", operationId = Guid.NewGuid() };
        (await Send(relative)).StructuredContent!.Value.GetProperty("branchId").GetGuid().ShouldBe(parent);
        (await Send(relative)).StructuredContent!.Value.GetProperty("replayed").GetBoolean().ShouldBeTrue();
        (await Send(new { operation = "Submit", target = "Lead", branchId = member, content = "Ambiguous" })).IsError.ShouldBeTrue();
        foreach (var address in new[] { (project, chat, member), (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()) })
        {
            var sent = await Send(new { operation = "Submit", intent = "Done", content = "Verified",
                projectId = address.Item1, chatId = address.Item2, branchId = address.Item3 });
            sent.StructuredContent!.Value.GetProperty("branchId").GetGuid().ShouldBe(address.Item3);
            sent.StructuredContent.Value.GetProperty("chatId").GetGuid().ShouldBe(address.Item2);
        }
        dispatcher.Invocations.Count.ShouldBe(3);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ShouldPreserveToolErrorsAndReportMalformedSuccessfulResults(bool isError, bool structured)
    {
        var reply = new AppToolReply();
        var response = new CallToolResult
        {
            IsError = isError,
            Content = [new TextContentBlock { Text = "Invalid document: path belongs inside properties." }],
            StructuredContent = structured ? JsonSerializer.SerializeToElement(new { unexpected = true }) : null
        };
        var users = new AmbientUserContext();
        using var scope = users.Enter(UserId.Local);
        var factory = Factory(new ProbeTool(response), reply, users);
        await using var session = await factory.OpenAsync([],
            new ToolRunContext(Guid.Empty, Guid.Empty, Guid.Empty, true), TestContext.Current.CancellationToken);
        var tool = session.Tools.Single();

        var result = await session.CallAsync(tool, "{}", null, TestContext.Current.CancellationToken);

        result.IsError.ShouldBeTrue();
        result.ModelContent.ShouldContain("path belongs inside properties");
        if (isError)
            result.StructuredContent.HasValue.ShouldBe(structured);
        else
        {
            // A malformed success is reported to the model rather than ending the turn.
            result.ModelContent.ShouldContain("does not match its declared output schema");
            result.ModelContent.ShouldContain(structured ? "the result:" : "no structured content");
            result.StructuredContent.ShouldBeNull();
        }
    }

    [Fact]
    public async Task ShouldReturnRemoteProtocolErrorsAsToolErrors()
    {
        var reply = new AppToolReply();
        var users = new AmbientUserContext();
        using var scope = users.Enter(UserId.Local);
        var factory = Factory(new RejectingTool(), reply, users);
        await using var session = await factory.OpenAsync([],
            new ToolRunContext(Guid.Empty, Guid.Empty, Guid.Empty, true), TestContext.Current.CancellationToken);

        var result = await session.CallAsync(session.Tools.Single(), "{}", null, TestContext.Current.CancellationToken);

        result.IsError.ShouldBeTrue();
        result.ModelContent.ShouldContain("Job not found: AI/code-ai/nik/IDEAI-606");
    }

    [Fact]
    public async Task ToolCallsActForTheUserWhoOpenedTheSession()
    {
        var token = TestContext.Current.CancellationToken;
        var users = new AmbientUserContext();
        var other = new UserId(Guid.Parse("019f0000-0000-7000-8000-000000000001"));
        var factory = Factory(new WhoAmITool(users), new AppToolReply(), users);
        IToolSession session;
        using (users.Enter(other))
            session = await factory.OpenAsync([], new ToolRunContext(Guid.Empty, Guid.Empty, Guid.Empty, true), token);
        await using var opened = session;

        // Called from another user's flow: the session still acts for the one who opened it.
        using var scope = users.Enter(UserId.Local);
        var result = await session.CallAsync(session.Tools.Single(), "{}", null, token);

        result.IsError.ShouldBeFalse();
        result.ModelContent.ShouldContain(other.ToString());
    }

    [Theory]
    [InlineData("SendQueuedNow")]
    [InlineData("Discard")]
    [InlineData("ClearAll")]
    public async Task InterruptingQueueOperationsPreviewBeforeDispatchAndReplayOnce(string operation)
    {
        var projectId = Guid.CreateVersion7();
        var chatId = Guid.CreateVersion7();
        var messageId = Guid.CreateVersion7();
        var operationId = Guid.CreateVersion7();
        var snapshot = new ChatRunSnapshot(projectId, chatId, chatId, ChatRunStatus.Paused, "",
            [new QueuedChatMessage(messageId, "Waiting", DateTimeOffset.UtcNow)], false, null, 1);
        var dispatcher = new Mock<IChatRunDispatcher>(MockBehavior.Strict);
        dispatcher.Setup(item => item.GetSnapshotAsync(It.IsAny<CancellationToken>())).ReturnsAsync([snapshot]);
        var applied = 0;
        if (operation == "SendQueuedNow")
            dispatcher.Setup(item => item.SendQueuedNowAsync(projectId, chatId, chatId, messageId, It.IsAny<CancellationToken>(), operationId))
                .Callback(() => applied++).ReturnsAsync(snapshot);
        else if (operation == "Discard")
            dispatcher.Setup(item => item.DiscardAsync(projectId, chatId, chatId, It.IsAny<CancellationToken>(), operationId))
                .Callback(() => applied++).ReturnsAsync(snapshot);
        else
            dispatcher.Setup(item => item.ClearAllAsync(projectId, chatId, chatId, It.IsAny<CancellationToken>(), operationId))
                .Callback(() => applied++).ReturnsAsync(snapshot);
        var users = new AmbientUserContext();
        using var scope = users.Enter(UserId.Local);
        var reply = new AppToolReply();
        var writes = new AppWrites(new AppOperationLog(), Mock.Of<IAppDataChangeSignal>(), reply);
        var factory = Factory(new AppRunsTool(() => dispatcher.Object, writes, reply,
            new MessageTargetResolver(Mock.Of<IChatService>(), new TeamAssignmentPolicy())), reply, users);
        var token = TestContext.Current.CancellationToken;
        await using var session = await factory.OpenAsync([], ToolRunContext.None, token);
        var tool = session.Tools.Single();
        await using var own = await factory.OpenAsync([], new ToolRunContext(projectId, chatId, chatId, true), token);
        foreach (var dryRun in new[] { true, false })
        {
            var command = JsonSerializer.Serialize(new { operation, projectId, chatId, operationId, messageId, dryRun });
            var rejected = await own.CallAsync(own.Tools.Single(), command, null, token);
            rejected.IsError.ShouldBeTrue();
            rejected.StructuredContent!.Value.GetProperty("error").GetString()!.ShouldContain("cannot interrupt itself");
        }
        var preview = await session.CallAsync(tool, JsonSerializer.Serialize(new { operation, projectId, chatId, operationId, messageId }), null, token);
        preview.StructuredContent!.Value.GetProperty("dryRun").GetBoolean().ShouldBeTrue();
        applied.ShouldBe(0);
        var args = JsonSerializer.Serialize(new { operation, projectId, chatId, operationId, messageId, dryRun = false });
        (await session.CallAsync(tool, args, null, token)).IsError.ShouldBeFalse();
        (await session.CallAsync(tool, args, null, token)).StructuredContent!.Value.GetProperty("replayed").GetBoolean().ShouldBeTrue();
        applied.ShouldBe(1);
    }

    [Fact]
    public async Task UndoPreviewsTheSelectedFileAndHonoursTheActiveRunGuard()
    {
        var projectId = Guid.CreateVersion7();
        var chatId = Guid.CreateVersion7();
        var message = Guid.CreateVersion7();
        var id = Guid.CreateVersion7();
        var operationId = Guid.CreateVersion7();
        var token = TestContext.Current.CancellationToken;
        var chats = new Mock<IChatService>(MockBehavior.Strict);
        chats.Setup(item => item.GetReviewSourceAsync(projectId, chatId, message, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatMessageView(message, null, "Assistant", "Done", DateTimeOffset.UtcNow,
                WorkspaceChanges: new WorkspaceChangeSet([], 1, 0, id)));
        var guard = new Mock<IWorkspaceUndoGuard>(MockBehavior.Strict);
        guard.SetupSequence(item => item.IsProjectWritingAsync(projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true).ReturnsAsync(false);
        var undo = new Mock<IWorkspaceUndoService>(MockBehavior.Strict);
        var status = new WorkspaceUndoStatus(id, [new("a", WorkspaceUndoFileState.Ready), new("b", WorkspaceUndoFileState.Ready)]);
        undo.Setup(item => item.StatusAsync(projectId, chatId, id, It.IsAny<CancellationToken>())).ReturnsAsync(status);
        undo.Setup(item => item.UndoAsync(projectId, chatId, id, "a", It.IsAny<CancellationToken>()))
            .ReturnsAsync(status with { AppliedCount = 1 });
        var users = new AmbientUserContext();
        using var scope = users.Enter(UserId.Local);
        var reply = new AppToolReply();
        var writes = new AppWrites(new AppOperationLog(), Mock.Of<IAppDataChangeSignal>(), reply);
        var factory = Factory(new AppResourcesTool(Mock.Of<IResourceService>(), Mock.Of<IReviewService>(),
            Mock.Of<IHistoryCheckpointService>(), chats.Object, () => guard.Object, undo.Object, writes, reply), reply, users);
        await using var session = await factory.OpenAsync([], ToolRunContext.None, token);
        var tool = session.Tools.Single();
        var args = new { operation = "UndoWorkspace", projectId, chatId, operationId, sourceMessageId = message, path = "a", dryRun = true };
        var preview = await session.CallAsync(tool, JsonSerializer.Serialize(args), null, token);
        preview.StructuredContent!.Value.GetProperty("current").GetProperty("files").GetArrayLength().ShouldBe(1);
        var apply = JsonSerializer.Serialize(args with { dryRun = false });
        (await session.CallAsync(tool, apply, null, token)).IsError.ShouldBeTrue();
        (await session.CallAsync(tool, apply, null, token)).IsError.ShouldBeFalse();
        undo.Verify(item => item.UndoAsync(projectId, chatId, id, "a", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CompletedProbeDoesNotNotifyDataChangeSubscribers()
    {
        var changes = new Mock<IAppDataChangeSignal>();
        var writes = new AppWrites(new AppOperationLog(), changes.Object, new AppToolReply());
        await writes.RunAsync("TestImageInput", Guid.NewGuid(),
            builder => Task.FromResult(builder.Completed("Tested.", JsonSerializer.SerializeToElement(new { supported = true }))));
        changes.Verify(signal => signal.Notify(), Times.Never);
    }

    private static AppToolSessionFactory Factory(IAppTool tool, AppToolReply reply, AmbientUserContext users) =>
        new(new AppMcpServerHost([tool], reply), new ToolResultModelProjector(), new JsonSchemaCache(), users, users);

    private sealed class WhoAmITool(IUserContext users) : IAppTool
    {
        public McpServerTool Create(ToolRunContext run, IAppToolReply reply) =>
            McpServerTool.Create(Execute, new McpServerToolCreateOptions { SerializerOptions = reply.Json });

        [McpServerTool(Name = "who_am_i")]
        private string Execute() => users.Current.ToString();
    }

    private sealed class RejectingTool : IAppTool
    {
        public McpServerTool Create(ToolRunContext run, IAppToolReply reply) =>
            McpServerTool.Create(Execute, new McpServerToolCreateOptions { SerializerOptions = reply.Json });

        [McpServerTool(Name = "reject")]
        private string Execute() =>
            throw new ModelContextProtocol.McpProtocolException(
                "Job not found: AI/code-ai/nik/IDEAI-606", ModelContextProtocol.McpErrorCode.InvalidParams);
    }

    private sealed class ProbeTool(CallToolResult result) : IAppTool
    {
        public McpServerTool Create(ToolRunContext run, IAppToolReply reply) =>
            McpServerTool.Create(Execute, new McpServerToolCreateOptions { SerializerOptions = reply.Json });

        [McpServerTool(Name = "probe", UseStructuredContent = true, OutputSchemaType = typeof(ProbeResult))]
        private CallToolResult Execute() => result;
    }

    private sealed record ProbeResult(string Value);
}
