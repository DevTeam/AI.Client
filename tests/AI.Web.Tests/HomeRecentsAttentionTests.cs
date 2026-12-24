namespace AI.Web.Tests;

using System.Reflection;
using AI.Contracts.Chats;
using AI.Contracts.Projects;
using AI.Contracts.Runs;
using AI.Web.Pages;
using AI.Web.Runs;
using Shouldly;
using Xunit;

/// <summary>
/// Recents says where work is waiting that the visible rows do not show: a chat below the fold with
/// a run generating, waiting for the person or holding an unread reply puts a count on "Show more",
/// and a folded section puts one on its heading. The count is exact for the step "Show more" adds,
/// because the Host is asked for one step beyond the list on screen.
/// </summary>
public sealed class HomeRecentsAttentionTests
{
    [Fact]
    public void AChatBelowTheFoldWithARunIsCounted()
    {
        var (page, chats) = CreatePage(setting: 2);
        Store(page, chats[2].Id, ChatRunStatus.Generating);
        Store(page, chats[3].Id, ChatRunStatus.Completed, unread: true);
        Store(page, chats[0].Id, ChatRunStatus.Generating);

        Count(page, chats, visibleCount: 2).ShouldBe(2);
    }

    [Fact]
    public void AVisibleChatAndAFinishedOneAreNotCounted()
    {
        var (page, chats) = CreatePage(setting: 2);
        Store(page, chats[0].Id, ChatRunStatus.Generating);
        Store(page, chats[2].Id, ChatRunStatus.Completed, unread: false);
        Store(page, chats[3].Id, ChatRunStatus.Failed, unread: false);

        Count(page, chats, visibleCount: 2).ShouldBe(0);
    }

    [Fact]
    public void WithTheSectionFoldedEveryRowIsHidden()
    {
        var (page, chats) = CreatePage(setting: 2);
        Store(page, chats[0].Id, ChatRunStatus.Generating);

        Count(page, chats, visibleCount: 0).ShouldBe(1);
    }

    [Theory]
    [InlineData(3, 0, "Show 3 more recent chats")]
    [InlineData(3, 1, "Show 3 more recent chats, 1 hidden chat needs attention")]
    [InlineData(3, 2, "Show 3 more recent chats, 2 hidden chats need attention")]
    public void ShowMoreNamesTheHiddenWorkInItsFullLabel(int step, int attention, string expected) =>
        InvokeStatic("GetShowMoreRecentChatsLabel", step, attention).ShouldBe(expected);

    [Theory]
    [InlineData(false, 0, "Hide recent chats")]
    [InlineData(false, 2, "Hide recent chats")]
    [InlineData(true, 0, "Show recent chats")]
    [InlineData(true, 1, "Show recent chats, 1 hidden chat needs attention")]
    [InlineData(true, 2, "Show recent chats, 2 hidden chats need attention")]
    public void TheHeadingSaysWhenUnfoldingRevealsWork(bool folded, int attention, string expected) =>
        InvokeStatic("GetRecentsToggleTitle", folded, attention).ShouldBe(expected);

    private static (Home Page, List<ChatSummary> Chats) CreatePage(int setting)
    {
        var page = new Home();
        var now = DateTimeOffset.UtcNow;
        var openProject = new ProjectSummary(Guid.NewGuid(), "Open", string.Empty, now, 1);
        var otherProject = new ProjectSummary(Guid.NewGuid(), "Other", string.Empty, now, 1);
        var chats = Enumerable.Range(0, 6)
            .Select(index => new ChatSummary(Guid.NewGuid(), otherProject.Id, $"Chat {index}", now.AddMinutes(-index),
                1, now.AddMinutes(-index), Kind: "conversation"))
            .ToList();
        Inject(page, "StatusPresentation", new RunStatusPresentation());
        Inject(page, "RunState", new RunStateService());
        SetField(page, "_selectedProject", openProject);
        SetField(page, "_projects", new List<ProjectSummary> { openProject, otherProject });
        SetField(page, "_recentChats", chats);
        SetField(page, "_recentChatCount", setting);
        return (page, chats);
    }

    private static void Store(Home page, Guid chatId, ChatRunStatus status, bool unread = false)
    {
        var runs = (RunStateService)typeof(Home).GetProperty("RunState", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        var projectId = ((List<ChatSummary>)GetField(page, "_recentChats")).First(chat => chat.Id == chatId).ProjectId;
        runs.Store(new ChatRunSnapshot(projectId, chatId, chatId, status, string.Empty, [], unread, null, 1));
    }

    private static int Count(Home page, List<ChatSummary> chats, int visibleCount) =>
        (int)Invoke(page, "CountHiddenRecentChatsNeedingAttention", chats, visibleCount)!;

    private static object GetField(Home page, string field) =>
        typeof(Home).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static void Inject(Home page, string property, object value) =>
        typeof(Home).GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    private static void SetField(Home page, string field, object value) =>
        typeof(Home).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    private static object? Invoke(Home page, string method, params object[] arguments) =>
        typeof(Home).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, arguments);

    private static object? InvokeStatic(string method, params object[] arguments) =>
        typeof(Home).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, arguments);
}
