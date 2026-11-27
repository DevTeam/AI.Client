namespace AI.Web.Tests;

using System.Reflection;
using AI.Contracts.Chats;
using AI.Contracts.Plans;
using AI.Contracts.Runs;
using AI.Web.Components;
using AI.Web.Pages;
using AI.Web.Runs;
using Shouldly;
using Xunit;

/// <summary>
/// The plan docked above the composer belongs to the turn the run is on. A finished plan of a turn
/// that already answered stays under its answer, so a newly sent message must not bring it back as
/// a duplicated card while the run starts.
/// </summary>
public sealed class HomeLivePlanTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 15, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ShouldNotDockTheFinishedPlanOfAnAnsweredTurnWhileTheNextTurnStarts()
    {
        var (page, plan) = PageWithRun(FinishedPlan(), answeredPreviousTurn: true, runOwnsLastTurn: false);

        GetLivePlan(page).ShouldBeNull($"the finished plan {plan.Title} already stands under the answer of its turn");
    }

    [Fact]
    public void ShouldDockTheFinishedPlanOfTheRunOwnUnansweredTurn()
    {
        var (page, plan) = PageWithRun(FinishedPlan(), answeredPreviousTurn: false, runOwnsLastTurn: true);

        GetLivePlan(page).ShouldBe(plan);
    }

    [Fact]
    public void ShouldDockAPlanAnEarlierTurnLeftUnfinished()
    {
        var unfinished = new ChatPlan("Continue it", [new("Step", Status: ChatPlanStepStatus.InProgress)], Start, 0,
            [new("The tests pass")]);
        var (page, plan) = PageWithRun(unfinished, answeredPreviousTurn: true, runOwnsLastTurn: false);

        GetLivePlan(page).ShouldBe(plan);
    }

    private static ChatPlan FinishedPlan() =>
        new("Committed the fix", [new("Commit", 1, ChatPlanStepStatus.Completed, 100)], Start, 0, []);

    /// <summary>
    /// A chat whose branch is a plan turn and, when <paramref name="answeredPreviousTurn"/> is set,
    /// that turn's answer, then the message of the turn the run is on. While the run starts, its own
    /// user message has not reached the transcript yet, so the branch still ends with the answer.
    /// </summary>
    private static (Home Page, ChatPlan Plan) PageWithRun(ChatPlan plan, bool answeredPreviousTurn, bool runOwnsLastTurn)
    {
        var chatId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var question = new ChatMessageView(Guid.NewGuid(), null, "User", "Commit and merge", Start);
        var planResult = new ChatMessageView(Guid.NewGuid(), question.Id, "Tool", "{}", Start.AddSeconds(1), Plan: plan);
        var messages = new List<ChatMessageView> { question, planResult };
        var answer = new ChatMessageView(Guid.NewGuid(), planResult.Id, "Assistant", "Done", Start.AddSeconds(2));
        if (answeredPreviousTurn) messages.Add(answer);
        var runTurnId = runOwnsLastTurn ? question.Id : Guid.NewGuid();
        var chat = new ChatDetails(chatId, projectId, "Chat", Start, Start, 1, null, messages,
            [new ChatBranchView(chatId, messages[^1].Id, "Main")]);

        var runState = new RunStateService();
        runState.Store(new ChatRunSnapshot(projectId, chatId, chatId, ChatRunStatus.Generating, string.Empty, [], false,
            null, 1, ActiveMessageId: runTurnId));
        var page = new Home();
        Inject(page, "Feed", new ChatFeed());
        Inject(page, "RunState", runState);
        SetField(page, "_selectedChat", chat);
        SetField(page, "_branchLeafId", messages[^1].Id);
        SetField(page, "_selectedBranchId", chatId);
        return (page, plan);
    }

    private static ChatPlan? GetLivePlan(Home page) => (ChatPlan?)typeof(Home)
        .GetMethod("GetLivePlan", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(page, []);

    private static void Inject(Home page, string property, object value) =>
        typeof(Home).GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    private static void SetField(Home page, string field, object? value) =>
        typeof(Home).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);
}
