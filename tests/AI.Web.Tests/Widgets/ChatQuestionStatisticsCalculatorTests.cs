namespace AI.Web.Tests.Widgets;

using AI.Contracts.Chat;
using AI.Contracts.Chats;
using AI.Contracts.Tools;
using AI.Web.Widgets;
using Shouldly;
using Xunit;

public class ChatQuestionStatisticsCalculatorTests
{
    private const string AskUser = "mcp_app__ask_user";
    private readonly ChatQuestionStatisticsCalculator _calculator = new();
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ShouldPairEachQuestionWithTheAnswerItGot()
    {
        var asking = Asking(("Scope", "Which widgets?", "History"), ("Order", "Which first?", "History"));
        var result = Reply(asking, "answered",
            new AskUserAnswerItem("Scope", "Which widgets?", "History, Reviews", false),
            new AskUserAnswerItem("Order", "Which first?", "History", false));

        var stats = _calculator.Calculate([User(), asking, result], ChatWidgetScope.Chat, isRunning: false);

        stats.Calls.ShouldBe(1);
        stats.Entries.Select(entry => (entry.Label, entry.Question, entry.Answer, entry.Outcome)).ShouldBe(
        [
            ("Scope", "Which widgets?", "History, Reviews", ChatQuestionOutcome.Answered),
            ("Order", "Which first?", "History", ChatQuestionOutcome.Answered)
        ]);
        stats.Answered.ShouldBe(2);
        stats.Turns.ShouldBe(1);
    }

    [Fact]
    public void ShouldMarkAnAnswerTheDefaultStoodInForAsAssumed()
    {
        var asking = Asking(("Scope", "Which widgets?", "History"));
        var result = Reply(asking, "answered", new AskUserAnswerItem("Scope", "Which widgets?", "History", false, Assumed: true));

        var stats = _calculator.Calculate([User(), asking, result], ChatWidgetScope.Chat, isRunning: false);

        stats.Entries.ShouldHaveSingleItem().Outcome.ShouldBe(ChatQuestionOutcome.Assumed);
        stats.Answered.ShouldBe(0);
        stats.Assumed.ShouldBe(1);
        stats.Unresolved.ShouldBe(0);
    }

    [Theory]
    [InlineData("dismissed", ChatQuestionOutcome.Dismissed)]
    [InlineData("declined", ChatQuestionOutcome.Declined)]
    [InlineData("expired", ChatQuestionOutcome.Expired)]
    public void ShouldReadAnOutcomeThatDecidedNothing(string outcome, ChatQuestionOutcome expected)
    {
        var asking = Asking(("Scope", "Which widgets?", "History"));

        var stats = _calculator.Calculate([User(), asking, Reply(asking, outcome, new AskUserAnswerItem("Scope", "Which widgets?", string.Empty, false))],
            ChatWidgetScope.Chat, isRunning: false);

        stats.Entries.ShouldHaveSingleItem().Outcome.ShouldBe(expected);
        stats.Unresolved.ShouldBe(1);
    }

    [Fact]
    public void ShouldCallACardOfTheLiveTurnWaiting()
    {
        var asking = Asking(("Scope", "Which widgets?", "History"));

        var live = _calculator.Calculate([User(), asking], ChatWidgetScope.Chat, isRunning: true);
        var stopped = _calculator.Calculate([User(), asking], ChatWidgetScope.Chat, isRunning: false);

        live.Entries.ShouldHaveSingleItem().Outcome.ShouldBe(ChatQuestionOutcome.Pending);
        stopped.Entries.ShouldHaveSingleItem().Outcome.ShouldBe(ChatQuestionOutcome.Unrecorded);
    }

    [Fact]
    public void ShouldCountOnlyTheLastTurnWhenAsked()
    {
        var first = Asking(("A", "First?", "yes"));
        var answer = Assistant();
        var turn2 = User();
        var second = Asking(("B", "Second?", "no"));

        var stats = _calculator.Calculate(
            [User(), first, Reply(first, "answered", new AskUserAnswerItem("A", "First?", "yes", false)), answer, turn2, second],
            ChatWidgetScope.LastTurn, isRunning: false);

        stats.Entries.ShouldHaveSingleItem().Label.ShouldBe("B");
        stats.Calls.ShouldBe(1);
        stats.TurnsWithQuestions.ShouldBe(1);
    }

    [Fact]
    public void ShouldRememberThatAnAnswerWasAskedToBeKept()
    {
        var asking = Asking(("Style", "Which style?", "tabs"));

        var stats = _calculator.Calculate([User(), asking,
            Reply(asking, "answered", new AskUserAnswerItem("Style", "Which style?", "tabs", false, Remember: true))],
            ChatWidgetScope.Chat, isRunning: false);

        stats.Remembered.ShouldBe(1);
        stats.Entries.ShouldHaveSingleItem().Remember.ShouldBeTrue();
    }

    [Fact]
    public void ShouldIgnoreToolsThatAreNotTheQuestionTool()
    {
        var asking = new ChatMessageView(Guid.NewGuid(), null, "Assistant", "text", T0,
            ToolCalls: [new ChatToolCall("other", "mcp_built_in__read_text_file", "{}")]);

        var stats = _calculator.Calculate([User(), asking], ChatWidgetScope.Chat, isRunning: false);

        stats.HasEntries.ShouldBeFalse();
        stats.Calls.ShouldBe(0);
    }

    [Fact]
    public void ShouldPointAtTheStoredReplyBecauseTheAskingMessageHasNoBlockOfItsOwn()
    {
        var asking = Asking(("Scope", "Which widgets?", "History"));
        var result = Reply(asking, "answered", new AskUserAnswerItem("Scope", "Which widgets?", "History", false));

        var stats = _calculator.Calculate([User(), asking, result], ChatWidgetScope.Chat, isRunning: false);

        var entry = stats.Entries.ShouldHaveSingleItem();
        entry.AnswerMessageId.ShouldBe(result.Id);
        entry.TargetMessageId.ShouldBe(result.Id);
    }

    [Fact]
    public void ShouldFallBackToTheAskingMessageWhenNothingWasStored()
    {
        var asking = Asking(("Scope", "Which widgets?", "History"));

        var stats = _calculator.Calculate([User(), asking], ChatWidgetScope.Chat, isRunning: true);

        var entry = stats.Entries.ShouldHaveSingleItem();
        entry.AnswerMessageId.ShouldBeNull();
        entry.TargetMessageId.ShouldBe(asking.Id);
    }

    private static ChatMessageView User() => Message("User", null);

    private static ChatMessageView Assistant() => Message("Assistant", null);

    private static ChatMessageView Asking(params (string Label, string Question, string Answer)[] questions) =>
        new(Guid.NewGuid(), null, "Assistant", "text", T0, ToolCalls:
        [
            new ChatToolCall("call-1", AskUser,
                $$"""{"questions":[{{string.Join(",", questions.Select(q => $$"""{"id":"{{q.Label}}","label":"{{q.Label}}","text":"{{q.Question}}"}"""))}}]}""")
        ]);

    private static ChatMessageView Reply(ChatMessageView asking, string outcome, params AskUserAnswerItem[] answers) =>
        new(Guid.NewGuid(), asking.Id, "Tool", "{}", T0, ToolCallId: "call-1", UserAnswer: new AskUserAnswer(outcome, answers));

    private static ChatMessageView Message(string role, Guid? parent) =>
        new(Guid.NewGuid(), parent, role, "text", T0);
}
