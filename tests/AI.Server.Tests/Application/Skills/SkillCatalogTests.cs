namespace AI.Application.Tests.Skills;

using System.Text.Json;
using AI.Application.Projects;
using AI.Application.Skills;
using AI.Contracts.Projects;
using AI.Contracts.Skills;
using AI.Infrastructure.Storage;
using AI.Infrastructure.Tests.Storage;
using AI.Server.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shouldly;
using Xunit;

public sealed class SkillCatalogTests
{
    [Fact]
    public async Task ComponentPlaybooksFollowLiveGlobalAndProjectPolicies()
    {
        var assist = AI.Contracts.Settings.McpComponents.Assist;
        if ((await ComponentFixture.AssistAsync())?.Manifest == null) return;
        var projectId = Guid.NewGuid();
        var project = Project(projectId);
        var projects = new Mock<IProjectService>();
        projects.Setup(service => service.GetAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(() => project);
        var server = assist.Settings;
        var settings = new Mock<AI.Application.Settings.IGlobalSettingsRepository>();
        settings.Setup(repo => repo.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new AI.Contracts.Settings.GlobalSettings([], [server], []));
        using var catalog = new SkillCatalog(new BuiltInSkillCatalog(),
            Mock.Of<IUserStorageLocation>(item => item.RootDirectory == "component-test"),
            new MemoryFileSystem(), projects.Object, NullLogger<SkillCatalog>.Instance, settings: settings.Object, components: ComponentFixture.Create());
        var token = CancellationToken.None;
        var skill = (await catalog.GetByIdAsync("code-map", projectId, token)).ShouldNotBeNull();
        skill.ComponentId.ShouldBe(assist.Id);
        SkillIcons.IsPath(skill.Icon!).ShouldBeTrue();
        server = server with { Enabled = false };
        (await catalog.GetByIdAsync(skill.Id, projectId, token)).ShouldBeNull();
        server = server with { Enabled = true, Policy = "Deny" };
        (await catalog.GetByIdAsync(skill.Id, projectId, token)).ShouldBeNull();
        server = assist.Settings;
        project = project with { McpServers = [new(assist.Id, assist.Name, "Stdio", false)] };
        (await catalog.ListAsync(projectId, token)).ShouldNotContain(s => s.ComponentId == assist.Id);
        (await catalog.GetByIdAsync("code-review", projectId, token)).ShouldNotBeNull();
        project = Project(projectId);
        (await catalog.GetByIdAsync(skill.Id, projectId, token)).ShouldNotBeNull();
    }

    private const string Document = """
        ---
        name: explain-project
        description: Summarize the current project.
        parameters: {"type":"object","properties":{},"additionalProperties":false}
        result: {"type":"object","properties":{"summary":{"type":"string"}},"required":["summary"]}
        tools: []
        ---

        Return a summary as JSON.
        """;

    [Fact]
    public async Task ShouldPersistUserAndProjectSkillsWithRevisionChecks()
    {
        var projectId = Guid.CreateVersion7();
        var otherProjectId = Guid.CreateVersion7();
        var projects = new Mock<IProjectService>();
        projects.Setup(service => service.GetAsync(projectId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Project(projectId));
        using var catalog = new SkillCatalog(new BuiltInSkillCatalog(),
            Mock.Of<IUserStorageLocation>(location => location.RootDirectory == "skills-test"),
            new MemoryFileSystem(), projects.Object, NullLogger<SkillCatalog>.Instance);

        var user = await catalog.SaveAsync(new SkillWriteRequest("User", null, Document), CancellationToken.None);
        user.Status.ShouldBe("Saved");
        user.Skill!.Revision.ShouldBe(1);
        var project = await catalog.SaveAsync(new SkillWriteRequest("Project", projectId,
            Document.Replace("the current project", "the current workspace", StringComparison.Ordinal)), CancellationToken.None);
        project.Status.ShouldBe("Saved");
        project.Skill!.Revision.ShouldBe(1);
        (await catalog.GetByIdAsync("explain-project", projectId, CancellationToken.None))!.Source.ShouldBe("Project");
        (await catalog.GetByIdAsync("explain-project", otherProjectId, CancellationToken.None))!.Source.ShouldBe("User");

        var conflict = await catalog.SaveAsync(new SkillWriteRequest("User", null, Document), CancellationToken.None);
        conflict.Status.ShouldBe("Conflict");
        var updated = await catalog.SaveAsync(new SkillWriteRequest("User", null, Document, 1, false), CancellationToken.None);
        updated.Status.ShouldBe("Saved");
        updated.Skill!.Revision.ShouldBe(2);
        updated.Skill.Enabled.ShouldBeFalse();
        var deleted = await catalog.DeleteAsync("explain-project", "Project", projectId, 1, CancellationToken.None);
        deleted.Status.ShouldBe("Deleted");
        (await catalog.GetByIdAsync("explain-project", projectId, CancellationToken.None))!.Source.ShouldBe("User");
    }

    [Theory]
    [InlineData("...")]
    [InlineData("chat-rename")]
    public async Task ShouldRejectANameThatMakesNoIdOrAReservedOne(string name)
    {
        using var catalog = new SkillCatalog(new BuiltInSkillCatalog(),
            Mock.Of<IUserStorageLocation>(location => location.RootDirectory == "skills-test"),
            new MemoryFileSystem(), Mock.Of<IProjectService>(), NullLogger<SkillCatalog>.Instance);
        var content = Document.Replace("name: explain-project", $"name: {name}", StringComparison.Ordinal);

        var result = await catalog.SaveAsync(new SkillWriteRequest("User", null, content), CancellationToken.None);

        result.Status.ShouldBe("Rejected");
    }

    [Fact]
    public async Task ShouldUseAndRemoveCustomizationsInScopeOrder()
    {
        var projectId = Guid.CreateVersion7();
        var projects = new Mock<IProjectService>();
        projects.Setup(service => service.GetAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(Project(projectId));
        using var catalog = new SkillCatalog(new BuiltInSkillCatalog(),
            Mock.Of<IUserStorageLocation>(location => location.RootDirectory == "skills-test"), new MemoryFileSystem(),
            projects.Object, NullLogger<SkillCatalog>.Instance);
        const string id = "code-tests-run";
        var original = catalog.GetById(id)!;
        // Aliases stay a top-level field; the rest of the Host's own keys live in `metadata` now.
        var user = original.Content.Replace("metadata:", "aliases: test-suite\nmetadata:", StringComparison.Ordinal);
        var project = user.Replace("test-suite", "project-suite", StringComparison.Ordinal);
        var token = TestContext.Current.CancellationToken;

        (await catalog.SaveAsync(new("User", null, user), token)).Status.ShouldBe("Saved");
        (await catalog.SaveAsync(new("Project", projectId, project, Enabled: false), token)).Status.ShouldBe("Saved");
        (await catalog.GetByIdAsync(id, null, token))!.Source.ShouldBe("User");
        var effective = (await catalog.GetByIdAsync(id, projectId, token))!;
        effective.Source.ShouldBe("Project");
        effective.CanInvoke(userInitiated: true).ShouldBeFalse();
        (await new SkillGuide(catalog).EffectiveAsync(projectId, token)).ShouldNotContain(skill => skill.Id == id);
        (await catalog.GetByIdAsync("test-suite", projectId, token)).ShouldBeNull();
        (await catalog.GetByIdAsync("project-suite", projectId, token)).ShouldBe(effective);

        var runner = new SkillRunner(catalog, Mock.Of<ISkillExecutor>(executor => executor.SkillId == "chat-rename"));
        var invocation = new SkillInvocation(id, projectId, JsonSerializer.SerializeToElement(new { }), UserInitiated: true);
        (await runner.RunAsync(invocation, token)).Status.ShouldBe("Failed");

        var manual = project.Replace("metadata:", "disable-model-invocation: true\nmetadata:", StringComparison.Ordinal)
            + "\nUse PROJECT_TEST_SUITE.\n";
        (await catalog.SaveAsync(new("Project", projectId, manual, Revision: 1), token)).Status.ShouldBe("Saved");
        (await runner.RunAsync(invocation with { UserInitiated = false }, token)).Status.ShouldBe("Failed");
        (await runner.RunAsync(invocation, token)).Output!.Value.GetProperty("instructions").GetString()!.ShouldContain("PROJECT_TEST_SUITE");

        (await catalog.DeleteAsync(id, "Project", projectId, 2, token)).Status.ShouldBe("Deleted");
        (await catalog.GetByIdAsync("test-suite", projectId, token))!.Source.ShouldBe("User");
        (await catalog.DeleteAsync(id, "User", null, 1, token)).Status.ShouldBe("Deleted");
        (await catalog.GetByIdAsync(id, projectId, token)).ShouldBeSameAs(original);
    }

    [Fact]
    public async Task ShouldIgnoreFilesThatUseReservedIds()
    {
        var files = new MemoryFileSystem();
        using var catalog = new SkillCatalog(new BuiltInSkillCatalog(),
            Mock.Of<IUserStorageLocation>(location => location.RootDirectory == "skills-test"), files,
            Mock.Of<IProjectService>(), NullLogger<SkillCatalog>.Instance);
        var token = TestContext.Current.CancellationToken;
        const string id = "chat-rename";
        await files.WriteTextAsync(Path.Combine("skills-test", "skills", "user", id, "SKILL.md"),
            Document.Replace("name: explain-project", $"name: {id}", StringComparison.Ordinal), token);

        (await catalog.ListAsync(null, token)).Single(skill => skill.Id == id).Kind.ShouldBe(SkillKinds.Executor);
        (await catalog.GetByIdAsync(id, null, token))!.Source.ShouldBe("Built-in");
    }

    [Fact]
    public async Task ShouldSkipAnInvalidFileAndKeepTheOtherSkills()
    {
        var files = new MemoryFileSystem();
        using var catalog = new SkillCatalog(new BuiltInSkillCatalog(),
            Mock.Of<IUserStorageLocation>(location => location.RootDirectory == "skills-test"),
            files, Mock.Of<IProjectService>(), NullLogger<SkillCatalog>.Instance);
        (await catalog.SaveAsync(new SkillWriteRequest("User", null, Document), CancellationToken.None)).Status.ShouldBe("Saved");
        var broken = Document.Replace("name: explain-project", "name: broken-aliases", StringComparison.Ordinal)
            .Replace("tools: []", "tools: []\naliases: [\"Bad Alias\"]", StringComparison.Ordinal);
        await files.WriteTextAsync(Path.Combine("skills-test", "skills", "user", "broken-aliases", "SKILL.md"), broken,
            CancellationToken.None);

        var skills = await catalog.ListAsync(null, CancellationToken.None);

        skills.ShouldContain(skill => skill.Id == "explain-project");
        skills.ShouldNotContain(skill => skill.Id == "broken-aliases");
    }

    [Fact]
    public async Task ShouldParseASkillOnceUntilItsFileChanges()
    {
        var files = new MemoryFileSystem();
        using var catalog = new SkillCatalog(new BuiltInSkillCatalog(),
            Mock.Of<IUserStorageLocation>(location => location.RootDirectory == "skills-test"),
            files, Mock.Of<IProjectService>(), NullLogger<SkillCatalog>.Instance);
        (await catalog.SaveAsync(new SkillWriteRequest("User", null, Document), CancellationToken.None)).Status.ShouldBe("Saved");
        var path = Path.Combine("skills-test", "skills", "user", "explain-project", "SKILL.md");

        await catalog.ListAsync(null, CancellationToken.None);
        await catalog.GetByIdAsync("explain-project", null, CancellationToken.None);

        // The catalog is listed on every run and every guide is read through it; the same version of
        // a file is parsed and validated once.
        files.ReadPaths.Count(item => item == path).ShouldBe(1);

        await files.WriteTextAsync(path, Document.Replace("the current project", "the current workspace", StringComparison.Ordinal)
            + "\n", CancellationToken.None);
        var renamed = await catalog.GetByIdAsync("explain-project", null, CancellationToken.None);

        renamed!.Description.ShouldBe("Summarize the current workspace.");
        files.ReadPaths.Count(item => item == path).ShouldBe(2);
    }

    [Fact]
    public async Task ShouldNotReadABrokenSkillFileOnEveryList()
    {
        var files = new MemoryFileSystem();
        using var catalog = new SkillCatalog(new BuiltInSkillCatalog(),
            Mock.Of<IUserStorageLocation>(location => location.RootDirectory == "skills-test"),
            files, Mock.Of<IProjectService>(), NullLogger<SkillCatalog>.Instance);
        var path = Path.Combine("skills-test", "skills", "user", "broken-aliases", "SKILL.md");
        await files.WriteTextAsync(path, Document.Replace("name: explain-project", "name: broken-aliases", StringComparison.Ordinal)
            .Replace("tools: []", "tools: []\naliases: [\"Bad Alias\"]", StringComparison.Ordinal), CancellationToken.None);

        await catalog.ListAsync(null, CancellationToken.None);
        await catalog.ListAsync(null, CancellationToken.None);

        files.ReadPaths.Count(item => item == path).ShouldBe(1);
    }

    private static ProjectDetails Project(Guid id) => new(id, "Test", "", DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow, 1, [], [], []);
}
