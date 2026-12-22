namespace AI.Server.Tests.Hosting;

using System.Net.Http.Json;
using AI.Contracts.Projects;
using AI.Contracts.Skills;
using AI.Server.Hosting;
using Shouldly;
using Xunit;

/// <summary>
/// The two reads the Skills UI makes: the brief catalog behind the composer's slash list, and the
/// workspace skills together with their discovery issues from one walk.
/// </summary>
[Trait("Category", "Integration")]
public sealed class SkillsEndpointTests
{
    [Fact]
    public async Task ServesTheBriefCatalogAndOneWalkForWorkspaceSkillsAndTheirDiagnostics()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AppContext.BaseDirectory, "skills-http-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var skillDirectory = Path.Combine(root, ".agents", "skills", "verify");
            Directory.CreateDirectory(skillDirectory);
            await File.WriteAllTextAsync(Path.Combine(skillDirectory, "SKILL.md"), """
                ---
                name: verify
                description: Verify the workspace.
                ---

                Follow the verify procedure.
                """, token);
            var brokenDirectory = Path.Combine(root, ".agents", "skills", "broken");
            Directory.CreateDirectory(brokenDirectory);
            await File.WriteAllTextAsync(Path.Combine(brokenDirectory, "SKILL.md"), "not a skill", token);
            var nestedDirectory = Path.Combine(root, "src", "Api", ".agents", "skills", "verify");
            Directory.CreateDirectory(nestedDirectory);
            await File.WriteAllTextAsync(Path.Combine(nestedDirectory, "SKILL.md"), """
                ---
                name: verify
                description: Verify the API.
                ---

                Follow the API verify procedure.
                """, token);

            await using var server = await ServerHost.StartAsync(
                new ServerOptions(Path.Combine(root, "data"), "http://127.0.0.1:0", false, StopOnProcessSignals: false), token);
            using var http = new HttpClient { BaseAddress = server.Address };
            using var created = await http.PostAsJsonAsync("api/projects", new CreateProjectRequest("Skills", ""), token);
            created.EnsureSuccessStatusCode();
            var project = (await created.Content.ReadFromJsonAsync<ProjectDetails>(token))!;
            var other = Path.Combine(root, "other");
            var ignored = Path.Combine(other, ".agents", "skills", "verify");
            Directory.CreateDirectory(ignored);
            File.Copy(Path.Combine(skillDirectory, "SKILL.md"), Path.Combine(ignored, "SKILL.md"));
            var grants = new[]
            {
                new DirectoryGrantSettings(Guid.NewGuid(), "Workspace", root, true, ["read"]),
                new DirectoryGrantSettings(Guid.NewGuid(), "Other", other, true, ["read"])
            };
            using var granted = await http.PutAsJsonAsync($"api/projects/{project.Id}/security",
                new UpdateProjectSecurityRequest(project.Revision, grants, [], []), token);
            granted.EnsureSuccessStatusCode();

            // One walk answers with the skill and with the file it could not read.
            var discovered = await http.GetFromJsonAsync<WorkspaceSkills>(
                $"api/projects/{project.Id}/workspace-skills", token);
            discovered!.Skills.Select(skill => skill.Id).ShouldBe(["@root:verify", "src/Api:verify"]);
            discovered.Skills[0].Content.ShouldContain("Follow the verify procedure.");
            discovered.Diagnostics.ShouldContain(diagnostic => diagnostic.Path.Contains("broken", StringComparison.Ordinal));

            // The slash list and the counts only need names and descriptions, so the documents stay out.
            var brief = await http.GetFromJsonAsync<IReadOnlyList<SkillDefinition>>(
                $"api/skills?projectId={project.Id}&brief=true", token);
            brief!.ShouldContain(skill => skill.Id == "@root:verify" && skill.Content.Length == 0);
            brief!.ShouldContain(skill => skill.Id == "src/Api:verify" && skill.Content.Length == 0);
            var roots = await http.GetFromJsonAsync<IReadOnlyList<SkillDefinition>>(
                $"api/skills?projectId={project.Id}&brief=true&rootsOnly=true", token);
            roots!.ShouldContain(skill => skill.Id == "code-tests-run" && skill.Content.Length == 0);
            roots!.Where(skill => skill.Source == "Workspace").Select(skill => skill.Id).ShouldBe(["@root:verify"]);

            // Without the flag the document is still there, which is what the editor reads.
            var whole = await http.GetFromJsonAsync<IReadOnlyList<SkillDefinition>>(
                $"api/skills?projectId={project.Id}", token);
            whole!.Single(skill => skill.Id == "@root:verify").Content.ShouldContain("Follow the verify procedure.");

            var builtIn = whole!.Single(skill => skill.Id == "code-tests-run");
            // The name is the id, so a project skill replaces a bundled one of the same id by keeping
            // that name; what it changes is the description a request is matched against.
            using var customized = await http.PostAsJsonAsync("api/skills",
                new SkillWriteRequest("Project", project.Id, builtIn.Content.Replace("Run focused and final test suites",
                    "Run the project's focused and final test suites", StringComparison.Ordinal)), token);
            customized.EnsureSuccessStatusCode();

            brief = await http.GetFromJsonAsync<IReadOnlyList<SkillDefinition>>($"api/skills?projectId={project.Id}&brief=true", token);
            brief!.Single(skill => skill.Id == builtIn.Id).Description.ShouldStartWith("Run the project's");
            var active = await http.GetFromJsonAsync<SkillDefinition>($"api/skills/resolve?projectId={project.Id}&id={builtIn.Id}", token);
            active!.Description.ShouldStartWith("Run the project's");

            using var removed = await http.DeleteAsync($"api/skills/{builtIn.Id}?scope=Project&projectId={project.Id}&revision={active.Revision}", token);
            removed.EnsureSuccessStatusCode();
            active = await http.GetFromJsonAsync<SkillDefinition>($"api/skills/resolve?projectId={project.Id}&id={builtIn.Id}", token);
            active!.Source.ShouldBe(builtIn.Source);
            active.Description.ShouldBe(builtIn.Description);

            discovered.RootDirectory.ShouldBe(root);
            var stored = await http.GetFromJsonAsync<SkillDefinition[]>($"api/skills?projectId={project.Id}&storedOnly=true", token);
            stored!.ShouldNotContain(skill => skill.Workspace != null);
            var instructions = $"api/projects/{project.Id}/instructions";
            var disabled = new AI.Contracts.Instructions.UpdateProjectInstructionsRequest("", true, 0,
                DisabledWorkspaceSkills: [discovered.Skills[0].InvocationId]);
            using var updated = await http.PutAsJsonAsync(instructions, disabled, token);
            updated.EnsureSuccessStatusCode();
            var after = await http.GetFromJsonAsync<WorkspaceSkills>($"api/projects/{project.Id}/workspace-skills", token);
            after!.Skills[0].CanInvoke(true).ShouldBeFalse();
            after.Skills[0].CanInvoke(false).ShouldBeFalse();
            after.Skills[1].Enabled.ShouldBeTrue();
            using var restored = await http.PutAsJsonAsync(instructions, disabled with { Revision = 1, DisabledWorkspaceSkills = [] }, token);
            restored.EnsureSuccessStatusCode();
            after = await http.GetFromJsonAsync<WorkspaceSkills>($"api/projects/{project.Id}/workspace-skills", token);
            after!.Skills[0].Enabled.ShouldBeTrue();
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
