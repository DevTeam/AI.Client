namespace AI.Web.Tests;

using System.Reflection;
using AI.Contracts.Projects;
using AI.Web.Pages;
using Shouldly;
using Xunit;

/// <summary>
/// The sidebar lists a pinned project once, above the Projects heading, and never also in the list
/// under it: the two groups are read from one list of projects and split by the pin flag.
/// </summary>
public sealed class HomeProjectPinTests
{
    [Fact]
    public void APinnedProjectLeadsTheSidebarAndLeavesTheListBelowIt()
    {
        var (page, pinned, plain) = CreatePage();

        GetProjects(page, "GetPinnedProjects").ShouldBe([pinned]);
        GetProjects(page, "GetUnpinnedProjects").ShouldBe([plain]);
    }

    [Fact]
    public void NothingIsPinnedWhileNoProjectIs()
    {
        var (page, pinned, plain) = CreatePage();

        SetField(page, "_projects", new List<ProjectSummary> { pinned with { IsPinned = false }, plain });

        GetProjects(page, "GetPinnedProjects").ShouldBeEmpty();
        GetProjects(page, "GetUnpinnedProjects").Count.ShouldBe(2);
    }

    private static (Home Page, ProjectSummary Pinned, ProjectSummary Plain) CreatePage()
    {
        var now = DateTimeOffset.UtcNow;
        var pinned = new ProjectSummary(Guid.NewGuid(), "Pinned", string.Empty, now, 1, null, IsPinned: true);
        var plain = new ProjectSummary(Guid.NewGuid(), "Plain", string.Empty, now, 1);
        var page = new Home();
        SetField(page, "_projects", new List<ProjectSummary> { pinned, plain });
        return (page, pinned, plain);
    }

    private static List<ProjectSummary> GetProjects(Home page, string method) =>
        (List<ProjectSummary>)typeof(Home).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, [])!;

    private static void SetField(Home page, string field, object value) =>
        typeof(Home).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);
}
