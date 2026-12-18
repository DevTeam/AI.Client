namespace AI.Web.Tests;

using System.Reflection;
using System.Text.Json;
using AI.Contracts.Memory;
using AI.Contracts.Projects;
using AI.Contracts.Skills;
using AI.Web.Memory;
using AI.Web.Pages;
using AI.Web.Skills;
using AI.Web.State;
using Moq;
using Shouldly;
using Xunit;

/// <summary>
/// The project menu is a menu, not a report: its two badges are Host reads (the skill one walks
/// the workspace), so a press that waited for them sat there for as long as the reads took before
/// the menu appeared at all. The menu opens on the press itself and the badges fill in afterwards.
/// </summary>
public sealed class HomeProjectMenuTests
{
    [Fact]
    public void TheMenuOpensOnThePressInsteadOfWaitingForItsCounts()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<MemoryEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (page, project) = CreatePage(pending.Task);

        var opening = ToggleProjectMenuAsync(page, project);

        opening.IsCompleted.ShouldBeTrue("the press must not wait for the Host's memory and skill counts");
        IsProjectMenuOpen(page).ShouldBeTrue("the menu is open before its counts arrive");
    }

    [Fact]
    public async Task TheCountsArriveAfterTheMenuIsAlreadyOpen()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<MemoryEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (page, project) = CreatePage(pending.Task);
        _ = ToggleProjectMenuAsync(page, project);

        pending.SetResult([Memory(project.Id)]);

        for (var attempt = 0; attempt < 200 && ProjectMemoryCount(page) == 0; attempt++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        ProjectMemoryCount(page).ShouldBe(1, "the badge is drawn once the read finishes");
    }

    private static (Home Page, ProjectSummary Project) CreatePage(Task<IReadOnlyList<MemoryEntry>> memory)
    {
        var project = new ProjectSummary(Guid.NewGuid(), "Menu", string.Empty, DateTimeOffset.UtcNow, 1);
        var memoryApi = new Mock<IMemoryApi>();
        memoryApi.Setup(api => api.ListAsync(project.Id, It.IsAny<CancellationToken>())).Returns(memory);
        var skillApi = new Mock<ISkillApi>();
        skillApi.Setup(api => api.ListBriefAsync(project.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<SkillDefinition>)[Skill()]);
        var tips = new Mock<IChatTipsState>();
        tips.Setup(state => state.MarkUsedAsync(It.IsAny<string>())).Returns(Task.CompletedTask);

        var page = new Home();
        SetField(page, "_selectedProject", project);
        Inject(page, "MemoryApi", memoryApi.Object);
        Inject(page, "SkillApi", skillApi.Object);
        Inject(page, "ChatTips", tips.Object);
        return (page, project);
    }

    private static MemoryEntry Memory(Guid projectId)
    {
        var now = DateTimeOffset.UtcNow;
        return new MemoryEntry(Guid.NewGuid(), MemoryScope.Project, projectId, MemoryKind.Fact, "Fact", "Body",
            [], false, true, MemoryAuthor.User, null, now, now, 1);
    }

    private static SkillDefinition Skill() => new("project-skill:test", "test", "A project skill", "Project",
        string.Empty, true, JsonSerializer.SerializeToElement(new { type = "object" }));

    private static Task ToggleProjectMenuAsync(Home page, ProjectSummary project) =>
        (Task)Method("ToggleProjectMenuAsync").Invoke(page, [project])!;

    private static bool IsProjectMenuOpen(Home page) => (bool)Field("_isProjectMenuOpen").GetValue(page)!;

    private static int ProjectMemoryCount(Home page) => (int)Field("_projectMemoryCount").GetValue(page)!;

    private static MethodInfo Method(string name) =>
        typeof(Home).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static FieldInfo Field(string name) =>
        typeof(Home).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static void SetField(Home page, string field, object? value) => Field(field).SetValue(page, value);

    private static void Inject(Home page, string property, object value) =>
        typeof(Home).GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);
}
