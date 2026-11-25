namespace AI.Acp.Tests;

using AI.Acp.Agent;
using AI.Contracts.Projects;
using Shouldly;
using Xunit;

public sealed class WorkspaceProjectsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FindsTheProjectThatGrantsTheDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "acp-workspace");
        var api = new FakeHostApi();
        var other = api.Add("Other", Path.Combine(Path.GetTempPath(), "elsewhere"));
        var match = api.Add("Workspace", root + Path.DirectorySeparatorChar);

        var found = await new WorkspaceProjects().FindOrCreateAsync(api, root, Token);

        found.ShouldBe(match);
        found.ShouldNotBe(other);
        api.Created.ShouldBeEmpty();
    }

    [Fact]
    public async Task CreatesAReadWriteProjectForANewDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "acp-new-workspace");
        var api = new FakeHostApi();

        var id = await new WorkspaceProjects().FindOrCreateAsync(api, root, Token);

        var project = api.Projects[id];
        project.Name.ShouldBe("acp-new-workspace");
        var grant = project.DirectoryGrants.ShouldHaveSingleItem();
        grant.CanonicalRoot.ShouldBe(root);
        grant.Recursive.ShouldBeTrue();
        grant.ToolNames.ShouldBe(["read", "write", "edit", "delete"]);
    }
}
