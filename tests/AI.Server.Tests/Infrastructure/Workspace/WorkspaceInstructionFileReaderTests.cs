namespace AI.Infrastructure.Tests.Workspace;

using AI.FileSystem;
using AI.Infrastructure.Tests.Storage;
using AI.Infrastructure.Workspace;
using Shouldly;
using Xunit;

public sealed class WorkspaceInstructionFileReaderTests
{
    private const string Root = @"C:\data\shop";
    private readonly MemoryFileSystem _files = new();
    private readonly WorkspaceInstructionFileReader _reader;

    public WorkspaceInstructionFileReaderTests() => _reader = new WorkspaceInstructionFileReader(_files, new SystemPath());

    [Fact]
    public async Task ShouldReadARootFileWholeIncludingWhatItPointsAt()
    {
        _files.Files[Path.Combine(Root, "AGENTS.md")] = "Read .ai/MAP.md before changing code.";
        _files.Files[Path.Combine(Root, "CLAUDE.md")] = "Parity note.";

        var found = await _reader.ReadAsync([Root], TestContext.Current.CancellationToken);

        found.Root.Select(file => file.Text).ShouldBe(["Read .ai/MAP.md before changing code.", "Parity note."]);
        found.Root.ShouldAllBe(file => !file.Truncated);
        // The pointer is not resolved by the reader: the model follows it with its own file tools.
        found.Root.Select(file => file.Path).ShouldBe([Path.Combine(Root, "AGENTS.md"), Path.Combine(Root, "CLAUDE.md")]);
        found.Nested.ShouldBeEmpty();
    }

    [Fact]
    public async Task ShouldListNestedFilesByPathAndSkipBuildAndDependencyDirectories()
    {
        _files.Files[Path.Combine(Root, "AGENTS.md")] = "Root rules.";
        _files.Files[Path.Combine(Root, "src", "AGENTS.md")] = "Subtree rules.";
        _files.Files[Path.Combine(Root, "src", "Web", "CLAUDE.md")] = "Deeper rules.";
        _files.Files[Path.Combine(Root, "node_modules", "pkg", "AGENTS.md")] = "Not the project's.";
        _files.Files[Path.Combine(Root, "bin", "AGENTS.md")] = "Not the project's either.";
        _files.Files[Path.Combine(Root, "src", "readme.md")] = "Not an instruction file.";

        var found = await _reader.ReadAsync([Root], TestContext.Current.CancellationToken);

        found.Root.Select(file => file.Text).ShouldBe(["Root rules."]);
        found.Nested.ShouldBe([Path.Combine(Root, "src", "AGENTS.md"), Path.Combine(Root, "src", "Web", "CLAUDE.md")]);
        found.TruncatedNested.ShouldBeFalse();
    }

    [Fact]
    public async Task ShouldNotListTheSameFileTwiceWhenRootsOverlap()
    {
        _files.Files[Path.Combine(Root, "src", "AGENTS.md")] = "Subtree rules.";

        var found = await _reader.ReadAsync([Root, Path.Combine(Root, "src")], TestContext.Current.CancellationToken);

        // The nearer root reads its own file whole, and the walk of the wider root does not list it again.
        found.Root.Select(file => file.Path).ShouldBe([Path.Combine(Root, "src", "AGENTS.md")]);
        found.Root.Select(file => file.Text).ShouldBe(["Subtree rules."]);
        found.Nested.ShouldBeEmpty();
    }

    [Fact]
    public async Task ShouldStopListingNestedFilesAtTheDepthLimit()
    {
        _files.Files[Path.Combine(Root, "AGENTS.md")] = "Root rules.";
        _files.Files[Path.Combine(Root, "a", "b", "c", "d", "AGENTS.md")] = "Still a subtree of the project.";
        _files.Files[Path.Combine(Root, "a", "b", "c", "d", "e", "AGENTS.md")] = "Too deep to be a project rule.";

        var found = await _reader.ReadAsync([Root], TestContext.Current.CancellationToken);

        found.Nested.ShouldBe([Path.Combine(Root, "a", "b", "c", "d", "AGENTS.md")]);
    }

    [Fact]
    public async Task ShouldReportWhenMoreNestedFilesExistThanItLists()
    {
        _files.Files[Path.Combine(Root, "AGENTS.md")] = "Root rules.";
        for (var index = 0; index < 45; index++)
            _files.Files[Path.Combine(Root, $"package{index:00}", "AGENTS.md")] = $"Rules {index}.";

        var found = await _reader.ReadAsync([Root], TestContext.Current.CancellationToken);

        found.Nested.Count.ShouldBe(40);
        found.TruncatedNested.ShouldBeTrue();
        found.Root.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ShouldIgnoreAnEmptyFileAndAnAbsentRoot()
    {
        _files.Files[Path.Combine(Root, "AGENTS.md")] = "   ";

        var found = await _reader.ReadAsync([Root, @"C:\data\absent"], TestContext.Current.CancellationToken);

        found.Root.ShouldBeEmpty();
        found.Nested.ShouldBeEmpty();
    }
}
