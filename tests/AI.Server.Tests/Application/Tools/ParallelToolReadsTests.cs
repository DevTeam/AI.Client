namespace AI.Application.Tests.Tools;

using System.Text.Json;
using AI.Application.Chat;
using AI.Application.Tools;
using AI.Application.Workspace;
using AI.Contracts.Chat;
using AI.Contracts.Tools;
using Moq;
using Shouldly;
using Xunit;

public sealed class ParallelToolReadsTests
{
    [Fact]
    public async Task ShouldKeepTheFirstReadTrackedWhenTheSecondIntentFails()
    {
        var token = TestContext.Current.CancellationToken;
        var run = new WorkspaceRunKey(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var schema = JsonSerializer.Deserialize<JsonElement>("{}");
        var descriptor = ToolDescriptor.Basic("read", "read", "Read", schema)
            with { Annotations = new ToolAnnotations(null, true, false, true, false) };
        var tool = new AgentTool(new ChatToolDefinition("read", "Read", schema), descriptor, Guid.NewGuid(), "read", "schema");
        var policies = new Mock<IToolPolicyResolver>();
        policies.Setup(policy => policy.ResolveAsync(run.ProjectId, run.ChatId, run.BranchId,
                tool.ServerId, tool.OriginalName, tool.SchemaHash, It.IsAny<string>(), token))
            .ReturnsAsync(new EffectiveToolPolicy("Allow", 2, "run", 30));
        var workspace = new Mock<IWorkspaceChangeTracker>();
        workspace.SetupSequence(tracker => tracker.RecordIntentAsync(run, descriptor, "{}", token))
            .Returns(Task.CompletedTask)
            .ThrowsAsync(new IOException("Could not record the second read."));
        var session = new Mock<IToolSession>();
        session.Setup(item => item.ValidateArguments(tool, "{}")).Returns("{}");
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Setup(item => item.CallAsync(tool, "{}", It.IsAny<IProgress<ToolProgress>>(), It.IsAny<CancellationToken>()))
            .Returns(async (AgentTool _, string _, IProgress<ToolProgress>? _, CancellationToken callToken) =>
            {
                readStarted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, callToken);
                throw new InvalidOperationException("The read should only end when cancelled.");
            });
        var reads = new ParallelToolReads(policies.Object, workspace.Object, new ToolResultModelProjector());
        var started = new Dictionary<int, StartedToolRead>();
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(token);

        try
        {
            await Should.ThrowAsync<IOException>(() => reads.StartAsync(
                [new ChatToolCall("first", "read", "{}"), new ChatToolCall("second", "read", "{}")],
                0, [tool], session.Object, new Dictionary<string, int>(), run, started, batch.Token, token));
            started.Keys.ShouldBe([0]);
            await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        finally
        {
            await batch.CancelAsync();
        }

        await Should.ThrowAsync<OperationCanceledException>(async () => await started[0].Result);
    }
}
