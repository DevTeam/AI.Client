namespace AI.Infrastructure.Tests.Workspace;

using AI.Application.Instructions;
using AI.FileSystem;
using AI.Infrastructure.Tests.Storage;
using AI.Infrastructure.Workspace;
using Shouldly;
using Xunit;

public sealed class WorkspaceInstructionFileReaderTests
{
    // A root of the host's own shape: the reader resolves a target path against the file system it
    // runs on, so a hard-coded C:\ root would never match it on another platform.
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "shop");
    private readonly MemoryFileSystem _files = new();
    private readonly WorkspaceInstructionFileReader _reader;

    public WorkspaceInstructionFileReaderTests() => _reader = new WorkspaceInstructionFileReader(_files, new SystemPath());

    [Fact]
    public async Task ShouldDropAnIncompleteCharacterAtTheReadLimitInsteadOfDecodingItWrong()
    {
        var limit = InstructionFile.ReadLimitBytes;
        // The last byte kept is the first byte of a two-byte character, which a plain decode would
        // turn into a replacement character in the rules the model reads.
        _files.Files[Path.Combine(Root, "AGENTS.md")] = new string('a', limit - 1) + "Ж";

        var file = (await _reader.ReadAsync([Root], TestContext.Current.CancellationToken)).Root.ShouldHaveSingleItem();

        file.Truncated.ShouldBeTrue();
        file.Text.ShouldBe(new string('a', limit - 1));
        file.Text.ShouldNotContain('\uFFFD');
    }

    [Fact]
    public async Task ShouldTrimACutFileBackToItsLastLineBreak()
    {
        var limit = InstructionFile.ReadLimitBytes;
        _files.Files[Path.Combine(Root, "AGENTS.md")] = new string('a', limit - 1000) + "\n" + new string('b', 2_000);

        var file = (await _reader.ReadAsync([Root], TestContext.Current.CancellationToken)).Root.ShouldHaveSingleItem();

        // A half-sentenced rule reads as a rule the file does not state.
        file.Text.ShouldBe(new string('a', limit - 1000));
    }

    [Fact]
    public async Task ShouldKeepACutFileWholeWhenItsLastLineBreakIsFarBack()
    {
        var limit = InstructionFile.ReadLimitBytes;
        // One long rule with no line break near the cut: trimming back to the line break would throw
        // away almost the whole file, so the text is kept as it is.
        _files.Files[Path.Combine(Root, "AGENTS.md")] = new string('a', 1_000) + "\n" + new string('b', limit - 1_000);

        var file = (await _reader.ReadAsync([Root], TestContext.Current.CancellationToken)).Root.ShouldHaveSingleItem();

        file.Truncated.ShouldBeTrue();
        file.Text.ShouldBe(new string('a', 1_000) + "\n" + new string('b', limit - 1_001));
    }

    [Fact]
    public async Task ShouldDropTheByteOrderMarkOfAFileReadWhole()
    {
        _files.Files[Path.Combine(Root, "AGENTS.md")] = "\uFEFFПравила: табуляция.";

        var file = (await _reader.ReadAsync([Root], TestContext.Current.CancellationToken)).Root.ShouldHaveSingleItem();

        // The mark is a byte-level artifact, not a character of the rules the model reads.
        file.Text.ShouldBe("Правила: табуляция.");
    }

    [Fact]
    public async Task ShouldDecodeAFileReadWholeWithoutChangingIt()
    {
        var text = "Правила: отступы — табуляция, не пробелы.\n";
        _files.Files[Path.Combine(Root, "AGENTS.md")] = text;

        var file = (await _reader.ReadAsync([Root], TestContext.Current.CancellationToken)).Root.ShouldHaveSingleItem();

        file.Truncated.ShouldBeFalse();
        file.Text.ShouldBe(text.Trim());
    }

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

        var found = await _reader.ReadAsync([Root, Path.Combine(Path.GetTempPath(), "absent")], TestContext.Current.CancellationToken);

        found.Root.ShouldBeEmpty();
        found.Nested.ShouldBeEmpty();
    }

    [Fact]
    public async Task ShouldReadTheInstructionFilesOfATargetPathFromItsRootDown()
    {
        _files.Files[Path.Combine(Root, "AGENTS.md")] = "Root rules.";
        _files.Files[Path.Combine(Root, "src", "AGENTS.md")] = "Sources rules.";
        _files.Files[Path.Combine(Root, "src", "Web", "CLAUDE.md")] = "Web rules.";
        _files.Files[Path.Combine(Root, "src", "Api", "AGENTS.md")] = "Api rules.";

        var found = await _reader.ReadAsync([Root], [Path.Combine(Root, "src", "Web")],
            TestContext.Current.CancellationToken);

        // The path's own rules apply beside the project's, outermost first; another subtree's do not.
        found.Chain.ShouldNotBeNull().Select(file => file.Text).ShouldBe(["Sources rules.", "Web rules."]);
        found.Root.Select(file => file.Text).ShouldBe(["Root rules."]);
        // A chain file is sent whole, so it is not listed again as a subtree rule.
        found.Nested.ShouldBe([Path.Combine(Root, "src", "Api", "AGENTS.md")]);
    }

    [Fact]
    public async Task ShouldDeriveTheChainOfAFileTargetAndStopAtASkippedDirectory()
    {
        _files.Files[Path.Combine(Root, "src", "AGENTS.md")] = "Sources rules.";
        _files.Files[Path.Combine(Root, "node_modules", "pkg", "AGENTS.md")] = "Not the project's.";

        var fromFile = await _reader.ReadAsync([Root], [Path.Combine(Root, "src", "Web", "index.ts")],
            TestContext.Current.CancellationToken);
        var skipped = await _reader.ReadAsync([Root], [Path.Combine(Root, "node_modules", "pkg")],
            TestContext.Current.CancellationToken);

        fromFile.Chain.ShouldNotBeNull().Select(file => file.Path).ShouldBe([Path.Combine(Root, "src", "AGENTS.md")]);
        skipped.Chain.ShouldBeEmpty();
    }
}
