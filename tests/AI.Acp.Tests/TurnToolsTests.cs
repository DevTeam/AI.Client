namespace AI.Acp.Tests;

using AI.Acp.Agent;
using AI.Acp.Protocol;
using AI.Contracts.Chat;
using AI.Contracts.Chats;
using AI.Contracts.Runs;
using AI.Contracts.Workspace;
using Shouldly;
using Xunit;

public sealed class TurnToolsTests
{
    private const string Write = "mcp_built_in__write_file";

    private static readonly string FilePath = Path.Combine(Path.GetTempPath(), "acp-tools", "note.txt");

    private static readonly string Arguments = System.Text.Json.JsonSerializer.Serialize(new { path = FilePath, content = "hi" });

    private static TurnTools NewTools() => new(new AcpComposition().Describer);

    private static ChatMessageView Assistant() =>
        new(Guid.NewGuid(), null, "Assistant", string.Empty, DateTimeOffset.UnixEpoch, ToolCalls: [new ChatToolCall("c1", Write, Arguments)]);

    private static ChatMessageView Result(bool error = false) =>
        new(Guid.NewGuid(), null, "Tool", "Created", DateTimeOffset.UnixEpoch, ToolCallId: "c1", ToolResultIsError: error);

    private static Task<string?> NoContent(ChatMessageView message) => Task.FromResult<string?>(null);

    [Fact]
    public async Task SendsEachStateOfACallOnce()
    {
        var tools = NewTools();

        var requested = await tools.ObserveMessagesAsync([Assistant()], NoContent);
        var running = tools.ObserveActive([new ActiveToolInvocation("c1", Write, Arguments, DateTimeOffset.UnixEpoch)]);
        var again = tools.ObserveActive([new ActiveToolInvocation("c1", Write, Arguments, DateTimeOffset.UnixEpoch)]);
        var done = await tools.ObserveMessagesAsync([Result()], NoContent);

        var start = requested.ShouldHaveSingleItem().ShouldBeOfType<ToolCallStart>();
        start.Status.ShouldBe(AcpToolStatus.Pending);
        start.Kind.ShouldBe(AcpToolKind.Edit);
        start.Locations.ShouldNotBeNull().ShouldHaveSingleItem().Path.ShouldBe(FilePath);
        running.ShouldHaveSingleItem().ShouldBeOfType<ToolCallProgress>().Status.ShouldBe(AcpToolStatus.InProgress);
        again.ShouldBeEmpty();
        done.ShouldHaveSingleItem().ShouldBeOfType<ToolCallProgress>().Status.ShouldBe(AcpToolStatus.Completed);
    }

    [Fact]
    public async Task SendsThePlanAToolResultSets()
    {
        var tools = NewTools();
        var plan = new AI.Contracts.Plans.ChatPlan("Plan",
        [
            new AI.Contracts.Plans.ChatPlanStep("Read", Status: AI.Contracts.Plans.ChatPlanStepStatus.Completed),
            new AI.Contracts.Plans.ChatPlanStep("Change", Status: AI.Contracts.Plans.ChatPlanStepStatus.InProgress, Note: "two files"),
            new AI.Contracts.Plans.ChatPlanStep("Test")
        ], DateTimeOffset.UnixEpoch);

        var updates = await tools.ObserveMessagesAsync([Assistant(), Result() with { Plan = plan }], NoContent);

        var entries = updates.OfType<PlanUpdate>().ShouldHaveSingleItem().Entries;
        entries.Select(entry => entry.Status).ShouldBe(["completed", "in_progress", "pending"]);
        entries[1].Content.ShouldBe("Change — two files");
    }

    [Fact]
    public async Task AnnouncesACallFirstSeenByItsResult()
    {
        var tools = NewTools();

        var updates = await tools.ObserveMessagesAsync([Result(error: true)], NoContent);

        updates.Count.ShouldBe(2);
        updates[0].ShouldBeOfType<ToolCallStart>();
        updates[1].ShouldBeOfType<ToolCallProgress>().Status.ShouldBe(AcpToolStatus.Failed);
    }

    [Fact]
    public async Task GivesAFileDiffToTheCallThatNamedTheFileOnce()
    {
        var tools = NewTools();
        await tools.ObserveMessagesAsync([Assistant(), Result()], NoContent);
        var changes = new WorkspaceChangeSet([new FileChange(FilePath, FileChangeKind.Added, 1, 0, Diff: "+hi")], 1, 0);

        var first = tools.ObserveChanges(changes);
        var second = tools.ObserveChanges(changes);

        var update = first.ShouldHaveSingleItem().ShouldBeOfType<ToolCallProgress>();
        update.ToolCallId.ShouldBe("c1");
        update.Content.ShouldNotBeNull()[^1].Content.Text.ShouldContain("+hi");
        second.ShouldBeEmpty();
    }
}
