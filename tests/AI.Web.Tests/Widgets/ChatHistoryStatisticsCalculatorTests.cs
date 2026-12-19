namespace AI.Web.Tests.Widgets;

using AI.Contracts.Chats;
using AI.Web.Widgets;
using Shouldly;
using Xunit;

public class ChatHistoryStatisticsCalculatorTests
{
    private readonly ChatHistoryStatisticsCalculator _calculator = new();
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ShouldListOnlyTheSummariesTheBranchPassesThrough()
    {
        var first = User();
        var answer = Assistant(first);
        var second = User(answer);
        // A summary of a message on another branch is not part of what this branch reads.
        var here = Checkpoint(answer.Id, HistoryCheckpointOrigin.Manual, 2, 400, 100);
        var elsewhere = Checkpoint(Guid.NewGuid(), HistoryCheckpointOrigin.Model, 5, 900, 50);

        var stats = _calculator.Calculate([first, answer, second], [elsewhere, here], ChatWidgetScope.Chat);

        stats.Entries.ShouldHaveSingleItem().Checkpoint.Id.ShouldBe(here.Id);
        stats.Active!.Checkpoint.Id.ShouldBe(here.Id);
        stats.CoveredMessages.ShouldBe(2);
    }

    [Fact]
    public void ShouldTakeTheDeepestSummaryAsTheOneTheModelReadsFrom()
    {
        var first = User();
        var firstAnswer = Assistant(first);
        var second = User(firstAnswer);
        var secondAnswer = Assistant(second);
        var shallow = Checkpoint(first.Id, HistoryCheckpointOrigin.Manual, 1, 100, 50);
        var deep = Checkpoint(firstAnswer.Id, HistoryCheckpointOrigin.Automatic, 3, 500, 100);

        var stats = _calculator.Calculate([first, firstAnswer, second, secondAnswer], [deep, shallow], ChatWidgetScope.Chat);

        stats.Entries.Select(entry => entry.Checkpoint.Id).ShouldBe([shallow.Id, deep.Id]);
        stats.Entries.Select(entry => entry.IsActive).ShouldBe([false, true]);
        stats.Active!.Checkpoint.Id.ShouldBe(deep.Id);
    }

    [Fact]
    public void ShouldSayWhenNoSummaryCoversThisBranch()
    {
        var stats = _calculator.Calculate([User(), Assistant()], [], ChatWidgetScope.Chat);

        stats.HasEntries.ShouldBeFalse();
        stats.Active.ShouldBeNull();
        stats.Compression.ShouldBeNull();
    }

    [Fact]
    public void ShouldCountWhereEachSummaryCameFrom()
    {
        var first = User();
        var answer = Assistant(first);
        var third = User(answer);
        IReadOnlyList<HistoryCheckpoint> checkpoints =
        [
            Checkpoint(first.Id, HistoryCheckpointOrigin.Manual, 1, 100, 40),
            Checkpoint(answer.Id, HistoryCheckpointOrigin.Model, 2, 200, 40),
            Checkpoint(third.Id, HistoryCheckpointOrigin.Automatic, 4, 300, 40)
        ];

        var stats = _calculator.Calculate([first, answer, third], checkpoints, ChatWidgetScope.Chat);

        (stats.Manual, stats.ByModel, stats.Automatic).ShouldBe((1, 1, 1));
        stats.SourceCharacters.ShouldBe(600);
        stats.SummaryCharacters.ShouldBe(120);
        stats.Compression.ShouldBe(5d);
    }

    [Fact]
    public void ShouldKeepOnlyTheLastTurnsSummariesButStillKnowTheActiveOne()
    {
        var first = User();
        var answer = Assistant(first);
        var second = User(answer);
        var secondAnswer = Assistant(second);
        IReadOnlyList<HistoryCheckpoint> checkpoints =
        [
            Checkpoint(first.Id, HistoryCheckpointOrigin.Manual, 1, 100, 50),
            Checkpoint(second.Id, HistoryCheckpointOrigin.Model, 3, 200, 50)
        ];

        var stats = _calculator.Calculate([first, answer, second, secondAnswer], checkpoints, ChatWidgetScope.LastTurn);

        stats.Entries.ShouldHaveSingleItem().Checkpoint.Origin.ShouldBe(HistoryCheckpointOrigin.Model);
        // The summary of the earlier turn still shapes what the model reads, so the scope narrows the
        // list without pretending the history starts from nothing.
        stats.Active!.Checkpoint.Origin.ShouldBe(HistoryCheckpointOrigin.Model);
        stats.Turns.ShouldBe(2);
    }

    [Fact]
    public void ShouldSurviveASummaryOfAnEmptyDocument()
    {
        var first = User();

        var stats = _calculator.Calculate([first], [Checkpoint(first.Id, HistoryCheckpointOrigin.Manual, 1, 100, 0)], ChatWidgetScope.Chat);

        var entry = stats.Entries.ShouldHaveSingleItem();
        entry.Compression.ShouldBeNull();
        stats.Compression.ShouldBeNull();
    }

    private static ChatMessageView User(Guid? parent = null) => Message("User", parent);

    private static ChatMessageView User(ChatMessageView parent) => Message("User", parent.Id);

    private static ChatMessageView Assistant() => Message("Assistant", null);

    private static ChatMessageView Assistant(ChatMessageView parent) => Message("Assistant", parent.Id);

    private static ChatMessageView Message(string role, Guid? parent) =>
        new(Guid.NewGuid(), parent, role, "text", T0.AddMinutes(1));

    private static HistoryCheckpoint Checkpoint(Guid upTo, HistoryCheckpointOrigin origin, int covered, long source,
        int summaryLength) =>
        new(Guid.NewGuid(), upTo, new string('s', summaryLength), covered, source, "gpt-x", T0, origin);
}
