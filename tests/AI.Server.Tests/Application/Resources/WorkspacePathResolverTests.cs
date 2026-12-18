namespace AI.Application.Tests.Resources;

using AI.Application.Projects;
using AI.Application.Resources;
using AI.FileSystem;
using AI.Contracts.Projects;
using AI.Contracts.Resources;
using AI.Infrastructure.Storage;
using AI.Infrastructure.Tools;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shouldly;
using Xunit;

[Trait("Category", "Integration")]
public sealed class WorkspacePathResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ai-client-resolve-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        // The target is generated below the explicitly chosen temporary test root.
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task ShouldResolveWrittenPathsAgainstReadableRootsOnly()
    {
        var token = TestContext.Current.CancellationToken;
        var first = Path.Combine(_root, "first");
        var second = Path.Combine(_root, "second");
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(Path.Combine(first, "docs"));
        Directory.CreateDirectory(Path.Combine(first, "src"));
        await File.WriteAllTextAsync(Path.Combine(first, "src", "Program.cs"), "other project", token);
        Directory.CreateDirectory(Path.Combine(second, "src"));
        Directory.CreateDirectory(outside);
        var program = Path.Combine(second, "src", "Program.cs");
        await File.WriteAllTextAsync(program, "class Program {}", token);
        var secret = Path.Combine(outside, "secret.txt");
        await File.WriteAllTextAsync(secret, "not granted", token);
        var projectId = Guid.CreateVersion7();
        var project = new ProjectDetails(projectId, "Project", "", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1,
        [
            new DirectoryGrantSettings(Guid.CreateVersion7(), "First", first, true, ["read"]),
            new DirectoryGrantSettings(Guid.CreateVersion7(), "Second", second, true, ["read", "write", "edit", "delete"])
        ], [], [], PrimaryDirectory: second);
        var projects = new Mock<IProjectService>();
        projects.Setup(item => item.GetAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(project);
        var files = new SystemFileSystem();
        var paths = new SystemPath();
        var resolver = new WorkspacePathResolver(projects.Object, new PhysicalDirectoryBrowser(files, paths),
            new ProjectPathAccess(files, paths, new ChatTemporaryDirectory(NullLogger<ChatTemporaryDirectory>.Instance, files, paths)));

        var result = await resolver.ResolveAsync(projectId,
            ["src/Program.cs:12", "./src", program, "docs", secret, "missing.cs", "../outside/secret.txt",
                "src/Program.cs:12-18", "src/Program.cs#L12-L18", "src/Program.cs:12:7"], token);

        result.Select(item => item.Kind).ShouldBe(
            [ChatResourceKind.File, ChatResourceKind.Directory, ChatResourceKind.File, ChatResourceKind.Directory,
                ChatResourceKind.File, null, null, ChatResourceKind.File, ChatResourceKind.File, ChatResourceKind.File]);
        result.Select(item => item.Access).ShouldBe([PathAccess.ReadWrite, PathAccess.ReadWrite, PathAccess.ReadWrite,
            PathAccess.Read, PathAccess.None, PathAccess.None, PathAccess.None,
            PathAccess.ReadWrite, PathAccess.ReadWrite, PathAccess.ReadWrite]);
        result[0].Input.ShouldBe("src/Program.cs:12");
        result[0].Path.ShouldBe(program, StringCompareShould.IgnoreCase);
        // The primary root wins for duplicate files, then resolution falls back to other readable roots; "docs" only exists under the first.
        result[3].Path.ShouldBe(Path.Combine(first, "docs"), StringCompareShould.IgnoreCase);
        // An absolute path outside every grant is reported as there but unreadable, so access can be
        // granted; a relative one that climbs out of the roots names nothing.
        result[4].Path.ShouldBe(secret, StringCompareShould.IgnoreCase);
        result[6].Path.ShouldBeNull();
        foreach (var item in result.Skip(7)) item.Path.ShouldBe(program, StringCompareShould.IgnoreCase);
    }

    [Fact]
    public async Task ShouldOpenTheProjectChatScratchSpaceWithoutAStoredGrant()
    {
        var token = TestContext.Current.CancellationToken;
        var files = new SystemFileSystem();
        var paths = new SystemPath();
        var temporary = new ChatTemporaryDirectory(NullLogger<ChatTemporaryDirectory>.Instance, files, paths);
        var projectId = Guid.CreateVersion7();
        var otherId = Guid.CreateVersion7();
        try
        {
            var own = Path.Combine(temporary.GetOrCreate(projectId, Guid.CreateVersion7()), "test.md");
            var foreign = Path.Combine(temporary.GetOrCreate(otherId, Guid.CreateVersion7()), "test.md");
            await File.WriteAllTextAsync(own, "# Own", token);
            await File.WriteAllTextAsync(foreign, "# Foreign", token);
            var project = new ProjectDetails(projectId, "Project", "", DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch, 1, [], [], []);
            var projects = new Mock<IProjectService>();
            projects.Setup(item => item.GetAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(project);
            var resolver = new WorkspacePathResolver(projects.Object, new PhysicalDirectoryBrowser(files, paths),
                new ProjectPathAccess(files, paths, temporary));

            var result = await resolver.ResolveAsync(projectId, [own, foreign], token);

            // Every chat of the project shares its scratch space; another project's stays closed.
            result.Select(item => item.Access).ShouldBe([PathAccess.ReadWrite, PathAccess.None]);
            result.Select(item => item.Temporary).ShouldBe([true, false]);
            // The preview names a scratch file by its place inside the chat's directory.
            var access = new ProjectPathAccess(files, paths, temporary);
            access.ChatFilesPath(project, result[0].Path!).ShouldBe("test.md");
            access.ChatFilesPath(project, Path.GetDirectoryName(result[0].Path!)!).ShouldBe(string.Empty);
            access.ChatFilesPath(project, foreign).ShouldBeNull();
        }
        finally
        {
            temporary.DeleteProject(projectId);
            temporary.DeleteProject(otherId);
        }
    }
}
