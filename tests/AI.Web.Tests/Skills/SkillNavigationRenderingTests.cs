namespace AI.Web.Tests.Skills;

using System.Text.Json;
using AI.Contracts.Skills;
using AI.Web.Components;
using AI.Web.Notifications;
using AI.Web.Settings;
using AI.Web.Skills;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Moq;
using Shouldly;
using Xunit;

public sealed class SkillNavigationRenderingTests
{
    [Theory]
    [InlineData("Built-in", false)]
    [InlineData("User", false)]
    [InlineData("Project", true)]
    [InlineData("Workspace", true)]
    public async Task ShouldOpenLinkedDocumentAfterCatalogLoads(string source, bool projectScope)
    {
        Guid? projectId = projectScope ? Guid.NewGuid() : null;
        var schema = JsonSerializer.SerializeToElement(new { type = "object" });
        SkillDefinition Skill(string id, string text) => new(id, id, text, source,
            $"---\nname: {id}\nmetadata:\n  icon: 'shield'\n---\n{text}", true, schema, ProjectId: projectId);
        var api = new Mock<ISkillApi>();
        api.Setup(item => item.DiscoverWorkspaceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSkills([], [], "workspace-root"));
        SkillDefinition[] stored = source == "Workspace" ? [] : [Skill("first", "FIRST_DOCUMENT"), Skill("linked", "LINKED_DOCUMENT")];
        api.Setup(item => item.ListAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(stored);
        api.Setup(item => item.ListStoredAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(stored);
        if (source == "Workspace")
        {
            var linked = Skill("linked", "LINKED_DOCUMENT") with
            {
                Workspace = new("linked", "workspace-root/.agents/skills/linked/SKILL.md", "workspace-root", true)
            };
            api.Setup(item => item.DiscoverWorkspaceAsync(projectId!.Value, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new WorkspaceSkills([linked], [], "workspace-root"));
        }
        api.Setup(item => item.ListRunsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var notifications = new Mock<INotificationService>();
        await using var services = new ServiceCollection()
            .AddSingleton(api.Object).AddSingleton(notifications.Object)
            .AddSingleton<ISettingsListFilter, SettingsListFilter>()
            .AddSingleton<ISkillTransferCodec, SkillTransferCodec>()
            .AddSingleton<ISkillImportPlanner, SkillImportPlanner>()
            .AddSingleton(Mock.Of<IJSRuntime>()).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<SkillEditor>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    [nameof(SkillEditor.ProjectId)] = projectId,
                    [nameof(SkillEditor.SkillToEdit)] = "linked",
                    [nameof(SkillEditor.SkillSource)] = source,
                    [nameof(SkillEditor.LinkSelection)] = 1
                }));
            var html = component.ToHtmlString();
            if (source == "Workspace")
            {
                html.ShouldContain("Workspace (1)");
                html.ShouldContain("workspace-root/.agents/skills/linked/SKILL.md");
                html.ShouldContain("Enabled in this project");
            }
            html.ShouldContain("LINKED_DOCUMENT</textarea>");
            html.ShouldNotContain("FIRST_DOCUMENT</textarea>");
            html.ShouldContain("M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10Z");
        });
        notifications.Verify(item => item.ShowError(It.IsAny<string>()), Times.Never);
        api.Verify(item => item.SaveAsync(It.IsAny<SkillWriteRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(SkillKinds.Playbook, true)]
    [InlineData(SkillKinds.Executor, false)]
    public async Task ShouldShowCustomizeForEligibleBuiltInsInTheProjectDrawer(string kind, bool customizable)
    {
        var projectId = Guid.NewGuid();
        var builtIn = new SkillDefinition("sample", "Sample", "Example", "Built-in",
            "---\nid: sample\nname: Sample\n---\nBody", true, JsonSerializer.SerializeToElement(new { }), Kind: kind);
        var api = new Mock<ISkillApi>();
        api.Setup(item => item.DiscoverWorkspaceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSkills([], [], "workspace-root"));
        api.Setup(item => item.ListStoredAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync([builtIn]);
        api.Setup(item => item.ListRunsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        await using var services = new ServiceCollection()
            .AddSingleton(api.Object).AddSingleton(Mock.Of<INotificationService>())
            .AddSingleton<ISettingsListFilter, SettingsListFilter>()
            .AddSingleton<ISkillTransferCodec, SkillTransferCodec>()
            .AddSingleton<ISkillImportPlanner, SkillImportPlanner>()
            .AddSingleton(Mock.Of<IJSRuntime>()).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<SkillEditor>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(SkillEditor.ProjectId)] = projectId }));
            var html = component.ToHtmlString();
            html.ShouldContain("Body</textarea>");
            html.Contains(">Customize</button>", StringComparison.Ordinal).ShouldBe(customizable);
        });
    }
}
