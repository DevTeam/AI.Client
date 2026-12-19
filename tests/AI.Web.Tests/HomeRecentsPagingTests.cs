namespace AI.Web.Tests;

using System.Reflection;
using AI.Contracts.Chats;
using AI.Contracts.Projects;
using AI.Web.Pages;
using Shouldly;
using Xunit;

/// <summary>
/// Recents and Upcoming page by the number set in Settings: "Show more" adds exactly one step each
/// time and keeps going until the last chat is on screen, "Show less" takes exactly one step back and
/// stops at the setting. A long history is walked through rather than opened all at once, and no
/// ceiling stops the button without saying so.
/// </summary>
public sealed class HomeRecentsPagingTests
{
    [Fact]
    public void ShowMoreAddsOneStepAtATimeUntilTheLastChatIsOnScreen()
    {
        var (page, chats) = CreatePage(chatCount: 10, setting: 3);

        Visible(page, chats).Count.ShouldBe(3);
        NextStep(page, chats).ShouldBe(3);
        CanShowMore(page, chats).ShouldBeTrue();

        MorePages(page, 1);
        Visible(page, chats).Count.ShouldBe(6);
        CanShowMore(page, chats).ShouldBeTrue();

        MorePages(page, 2);
        Visible(page, chats).Count.ShouldBe(9);
        // Three are listed and ten exist: the step that is left is one chat, not three.
        NextStep(page, chats).ShouldBe(1);

        MorePages(page, 3);
        Visible(page, chats).Count.ShouldBe(10);
        // Nothing is left, so the button is gone and the list ends here.
        CanShowMore(page, chats).ShouldBeFalse();
    }

    [Fact]
    public void ShowLessTakesOneStepBackAndStopsAtTheSetting()
    {
        var (page, chats) = CreatePage(chatCount: 20, setting: 2);
        MorePages(page, 2);
        Visible(page, chats).Count.ShouldBe(6);
        CanShowFewer(page).ShouldBeTrue();

        MorePages(page, PagesBack(2));
        Visible(page, chats).Count.ShouldBe(4);
        CanShowFewer(page).ShouldBeTrue();

        MorePages(page, PagesBack(1));
        Visible(page, chats).Count.ShouldBe(2);
        // At the setting: the button is gone, and one more step back changes nothing.
        CanShowFewer(page).ShouldBeFalse();
        PagesBack(0).ShouldBe(0);
    }

    [Fact]
    public void ThePagesAreNotCappedAbove()
    {
        // A small setting and a long list: the pages still reach every chat, one step at a time.
        var (page, chats) = CreatePage(chatCount: 60, setting: 1);

        for (var pages = 0; pages < 59; pages++)
        {
            CanShowMore(page, chats).ShouldBeTrue();
            MorePages(page, pages + 1);
        }

        Visible(page, chats).Count.ShouldBe(60);
        CanShowMore(page, chats).ShouldBeFalse();
    }

    [Fact]
    public void UpcomingPagesByItsOwnStepAndRemembersItSeparately()
    {
        var page = new Home();
        SetField(page, "_soonChatCount", 2);

        VisibleSoon(page).Count.ShouldBe(0);
        SetField(page, "_soonChatPages", 2);
        VisibleSoon(page).Count.ShouldBe(0);
        // The Recents step is untouched by the Upcoming one.
        GetField(page, "_recentChatPages").ShouldBe(0);
    }

    [Theory]
    [InlineData(0, false, 0)]
    [InlineData(0, true, 1)]
    [InlineData(4, false, 4)]
    // A newer entry counts the steps itself; the old flag is only read when it has nothing to say.
    [InlineData(4, true, 4)]
    public void AnEntryWrittenBeforePagingSteppedReadsAsOneStep(int pages, bool opened, int expected) =>
        InvokeStatic("PagesFrom", pages, opened).ShouldBe(expected);

    private static void MorePages(Home page, int pages) => SetField(page, "_recentChatPages", pages);

    private static int PagesBack(int pages) => (int)InvokeStatic("PagesBack", pages)!;

    private static List<ChatSummary> Visible(Home page, List<ChatSummary> chats) =>
        (List<ChatSummary>)Invoke(page, "GetVisibleRecentChats", chats)!;

    private static bool CanShowMore(Home page, List<ChatSummary> chats) =>
        (bool)Invoke(page, "CanShowMoreRecentChats", chats)!;

    private static int NextStep(Home page, List<ChatSummary> chats) =>
        (int)Invoke(page, "GetNextRecentChatStep", chats)!;

    private static bool CanShowFewer(Home page) => (int)GetField(page, "_recentChatPages") > 0;

    private static List<AI.Contracts.Schedules.ScheduledChatSummary> VisibleSoon(Home page) =>
        (List<AI.Contracts.Schedules.ScheduledChatSummary>)Invoke(page, "GetVisibleSoonChats")!;

    private static (Home Page, List<ChatSummary> Chats) CreatePage(int chatCount, int setting)
    {
        var page = new Home();
        var now = DateTimeOffset.UtcNow;
        var openProject = new ProjectSummary(Guid.NewGuid(), "Open", string.Empty, now, 1);
        var otherProject = new ProjectSummary(Guid.NewGuid(), "Other", string.Empty, now, 1);
        SetField(page, "_selectedProject", openProject);
        SetField(page, "_projects", new List<ProjectSummary> { openProject, otherProject });
        // The chats of another project: those Recents takes from the Host's own list.
        var chats = Enumerable.Range(0, chatCount)
            .Select(index => new ChatSummary(Guid.NewGuid(), otherProject.Id, $"Chat {index}", now.AddMinutes(-index),
                1, now.AddMinutes(-index), Kind: "conversation"))
            .ToList();
        SetField(page, "_recentChats", chats);
        SetField(page, "_recentChatCount", setting);
        return (page, chats);
    }

    private static object GetField(Home page, string field) =>
        typeof(Home).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static void SetField(Home page, string field, object value) =>
        typeof(Home).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    private static object? Invoke(Home page, string method, params object[] arguments) =>
        typeof(Home).GetMethod(method, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(page, arguments);

    private static object? InvokeStatic(string method, params object[] arguments) =>
        typeof(Home).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, arguments);
}
