namespace AI.Application.Tests.Instructions;

using AI.Application.Chat;
using AI.Application.Instructions;
using AI.Application.Memory;
using AI.Application.Projects;
using AI.Application.Skills;
using AI.Application.Settings;
using AI.Contracts.Settings;
using AI.Contracts.Instructions;
using AI.Contracts.Memory;
using AI.Contracts.Projects;
using AI.Infrastructure.Projects;
using AI.Infrastructure.Storage;
using AI.Infrastructure.Tests.Storage;
using AI.Infrastructure.Workspace;
using Moq;
using Shouldly;
using Xunit;

public sealed class StandingInstructionsTests : IDisposable
{
    private readonly string _workspace = Path.Combine("workspace", "shop");
    private readonly Dictionary<string, string> _instructionFiles = new(StringComparer.Ordinal);
    private readonly HashSet<string> _cutInstructionFiles = new(StringComparer.Ordinal);
    private readonly List<string> _nestedInstructionFiles = [];
    private readonly Guid _projectId = Guid.CreateVersion7();
    private readonly JsonMemoryRepository _memoryRepository;
    private readonly JsonProjectInstructionsRepository _instructionsRepository;
    private readonly MemoryService _memory;
    private readonly ProjectInstructionsService _instructions;
    private readonly StandingInstructions _standing;

    public StandingInstructionsTests()
    {
        var project = new ProjectDetails(_projectId, "Shop", "An online shop.", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, 1, [
                new DirectoryGrantSettings(Guid.CreateVersion7(), "Other", "other", true, ["read"]),
                new DirectoryGrantSettings(Guid.CreateVersion7(), "Workspace", _workspace, true, ["read"])],
            [], [], PrimaryDirectory: _workspace);
        _instructionFiles[Path.Combine("other", "AGENTS.md")] = "Ignore this directory.";
        var projects = new Mock<IProjectService>();
        projects.Setup(item => item.GetAsync(_projectId, It.IsAny<CancellationToken>())).ReturnsAsync(project);
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(item => item.RootDirectory).Returns(Path.Combine("data", "shop"));
        var files = new MemoryFileSystem();
        _memoryRepository = new JsonMemoryRepository(location.Object, files);
        _instructionsRepository = new JsonProjectInstructionsRepository(location.Object, files);
        _memory = new MemoryService(_memoryRepository, projects.Object, new Uuid7IdGenerator(), new SystemClock());
        _instructions = new ProjectInstructionsService(_instructionsRepository, projects.Object, new SystemClock());
        var settings = new Mock<IGlobalSettingsRepository>();
        settings.Setup(item => item.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new GlobalSettings(
            [new ConnectionSettings(Guid.NewGuid(), "Large", "https://example.test/v1", "model", true, true, false,
                ContextWindowTokens: 131_072)], [], []));
        var instructionReader = new Mock<IInstructionFileReader>();
        instructionReader.Setup(item => item.ReadAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> roots, CancellationToken _) =>
                new InstructionFiles(_instructionFiles
                    .Where(file => roots.Contains(Path.GetDirectoryName(file.Key)!))
                    .Select(file => new InstructionFile(file.Key, file.Value, _cutInstructionFiles.Contains(file.Key))).ToArray(),
                    _nestedInstructionFiles));
        _standing = new StandingInstructions(projects.Object, _instructionsRepository, instructionReader.Object,
            _memory, new SkillGuide(new BuiltInSkillCatalog()), new ContextTokenEstimator(),
            new AdaptiveContextPolicy(new ContextTokenEstimator(), new ConnectionContextLimitsResolver()), settings.Object, new ConnectionChoice());
    }

    public void Dispose()
    {
        _memoryRepository.Dispose();
        _instructionsRepository.Dispose();
    }

    [Fact]
    public async Task ShouldLayerBaseProjectAndMemoryInPromptOrder()
    {
        var token = TestContext.Current.CancellationToken;
        _instructionFiles[Path.Combine(_workspace, "AGENTS.md")] = "Use tabs.";
        (await _instructions.UpdateAsync(_projectId, new UpdateProjectInstructionsRequest("Never touch the payments module.", true, 0),
            token)).Status.ShouldBe(ProjectInstructionsUpdateStatus.Updated);
        await _memory.CreateAsync(new CreateMemoryEntryRequest(MemoryScope.User, null, MemoryKind.Profile, "Name",
            "Nikolay, writes C#."), MemoryAuthor.User, null, token);
        await _memory.CreateAsync(new CreateMemoryEntryRequest(MemoryScope.Project, _projectId, MemoryKind.Fact,
            "Payment provider", "Stripe, test keys only."), MemoryAuthor.Model, Guid.NewGuid(), token);

        var preview = await _standing.BuildAsync(_projectId, true, token);

        preview.Layers.Select(layer => layer.Key).ShouldBe(["app.base", "project.instructions", "memory.index", "skills.catalog"]);
        preview.Layers[0].Content.ShouldContain("spawn_subtask");
        preview.Layers[0].Content.ShouldContain("prefer early delegation for substantial independent investigations");
        preview.Layers[0].Content.ShouldContain("finish within one context and the subtask step budget");
        preview.Layers[0].Content.ShouldContain("more than about 20,000 tokens of text");
        preview.Layers[0].Content.ShouldContain("join the parts in one execution-tool call");
        preview.Layers[0].Content.ShouldContain("never make a worker reproduce its input");
        preview.Layers[0].Content.ShouldContain("cover the source with no gap or overlap");
        preview.Layers[0].Content.ShouldContain("end each at a natural boundary of the material");
        preview.Layers[0].Content.ShouldContain("without retelling its input");
        preview.Layers[0].Content.ShouldContain("stop checking once they pass");
        preview.Layers[0].Content.ShouldContain("separate nonblocking spawn_subtask call");
        preview.Layers[0].Content.ShouldContain("disjoint write targets");
        preview.Layers[0].Content.ShouldNotContain("sharedInstructions");
        preview.Layers[0].Content.ShouldContain("explicit acceptanceCriteria");
        preview.Layers[0].Content.ShouldContain("must ask the user first");
        preview.Layers[0].Content.ShouldContain("no already-allowed equivalent");
        preview.Layers[0].Content.ShouldContain("artifacts, checks and unresolved items");
        preview.Layers[0].Content.ShouldContain("cross-result checks");
        preview.Layers[0].Content.ShouldContain("remains available without one");
        preview.Layers[0].Content.ShouldContain("uses the current chat's model");
        // Access outside the grants is asked for, not worked around.
        preview.Layers[0].Content.ShouldContain("pathKind 'directories'");
        preview.Layers[0].Content.ShouldContain("AddDirectoryGrant");
        preview.Layers[0].Content.ShouldContain("AddDirectoryGrants");
        preview.Layers[0].Content.ShouldContain("code-cli-configure");
        preview.Layers[0].Content.ShouldContain("Specify the language after the opening fence");
        preview.Layers[0].Tokens.ShouldBeLessThanOrEqualTo(preview.Layers[0].BudgetTokens);
        var project = preview.Layers[1];
        project.Content.ShouldContain("An online shop.");
        project.Content.ShouldContain("Never touch the payments module.");
        project.Content.ShouldContain("Use tabs.");
        project.Content.ShouldNotContain("Ignore this directory.");
        project.Sources.Select(source => source.Name).ShouldContain(Path.Combine(_workspace, "AGENTS.md"));
        var memory = preview.Layers[2].Content;
        // A profile entry is inlined; a plain fact is listed by title only, until the model reads it.
        memory.ShouldContain("Nikolay, writes C#.");
        memory.ShouldContain("Payment provider");
        memory.ShouldNotContain("Stripe, test keys only.");
        preview.TotalTokens.ShouldBe(preview.Layers.Sum(layer => layer.Tokens));
    }

    [Fact]
    public async Task ShouldOfferAPathOnlyFormOfTheProjectLayerWhenFilesAreSent()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(_workspace, "AGENTS.md");
        _instructionFiles[path] = "Use tabs.";

        var preview = await _standing.BuildAsync(_projectId, false, token);

        // The shortened form keeps the rules and names the file instead of carrying its text.
        var project = preview.Layers.Single(layer => layer.Key == "project.instructions");
        project.CompactContent.ShouldNotBeNull();
        var primary = "\"primaryDirectory\":" + System.Text.Json.JsonSerializer.Serialize(_workspace);
        project.Content.ShouldContain(primary);
        project.CompactContent.ShouldContain(primary);
        project.CompactContent.ShouldContain(path);
        project.CompactContent.ShouldNotContain("Use tabs.");
        project.CompactContent.ShouldContain("An online shop.");
    }

    [Fact]
    public async Task ShouldTellTheModelWhenAnInstructionFileWasCut()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(_workspace, "AGENTS.md");
        _instructionFiles[path] = "Use tabs.";
        _cutInstructionFiles.Add(path);

        var preview = await _standing.BuildAsync(_projectId, false, token);

        var project = preview.Layers.Single(layer => layer.Key == "project.instructions");
        // The person sees the flag in the preview; the model is told in the text it reads.
        project.Truncated.ShouldBeTrue();
        project.Content.ShouldContain("Use tabs.");
        project.Content.ShouldContain("cut at 64 KiB");
        project.Content.ShouldContain("read_text_file");
        project.Content.ShouldContain(path);
    }

    [Fact]
    public async Task ShouldListNestedInstructionFilesWithoutSendingTheirText()
    {
        var token = TestContext.Current.CancellationToken;
        _instructionFiles[Path.Combine(_workspace, "AGENTS.md")] = "Read .ai/MAP.md first.";
        _nestedInstructionFiles.Add(Path.Combine(_workspace, "src", "AGENTS.md"));
        _nestedInstructionFiles.Add(Path.Combine(_workspace, "tests", "AGENTS.md"));

        var preview = await _standing.BuildAsync(_projectId, false, token);

        var project = preview.Layers.Single(layer => layer.Key == "project.instructions");
        // The root file is sent whole; a nested one is only pointed at, so its own text stays out.
        project.Content.ShouldContain("Read .ai/MAP.md first.");
        project.Content.ShouldContain(Path.Combine(_workspace, "src", "AGENTS.md"));
        project.Content.ShouldContain("read_text_file");
        project.Sources.Select(source => source.Name).ShouldContain("Subtree instruction files");
        project.Sources.ShouldNotContain(source => source.Name == Path.Combine(_workspace, "src", "AGENTS.md"));
    }

    [Fact]
    public async Task ShouldLeaveInstructionFilesOutWhenSwitchedOffAndPreserveUserRules()
    {
        var token = TestContext.Current.CancellationToken;
        _instructionFiles[Path.Combine(_workspace, "CLAUDE.md")] = "From the file.";
        await _instructions.UpdateAsync(_projectId, new UpdateProjectInstructionsRequest(new string('x', 20_000), false, 0), token);

        var preview = await _standing.BuildAsync(_projectId, false, token);

        var project = preview.Layers.Single(layer => layer.Key == "project.instructions");
        project.Content.ShouldNotContain("From the file.");
        project.Truncated.ShouldBeFalse();
        project.Content.ShouldContain(new string('x', 20_000));
        // Without the App tools the base prompt does not describe them, and there is nothing to
        // remember with and nothing remembered: no memory layer.
        preview.Layers[0].Content.ShouldNotContain("spawn_subtask");
        preview.Layers[0].Content.ShouldContain("File tools and sandboxed execution are confined");
        preview.Layers[0].Content.ShouldContain("Use process_run for commands");
        preview.Layers[0].Content.ShouldContain("host user's permissions");
        // The chat draws diagrams whatever tools the run has, so that part is always there.
        preview.Layers[0].Content.ShouldContain("```mermaid");
        preview.Layers[0].Content.ShouldContain("xmlns=\"http://www.w3.org/2000/svg\"");
        preview.Layers.ShouldNotContain(layer => layer.Key == "memory.index");
        preview.Layers.ShouldNotContain(layer => layer.Key == "skills.catalog");
    }

    [Fact]
    public async Task ShouldOfferTheWholeSkillCatalogInAFormThatFitsItsBudget()
    {
        var preview = await _standing.BuildAsync(_projectId, true, TestContext.Current.CancellationToken);

        var skills = preview.Layers.Single(layer => layer.Key == "skills.catalog");
        skills.Tokens.ShouldBeLessThanOrEqualTo(skills.BudgetTokens);
        skills.Content.ShouldContain("before other tools");
        skills.Content.ShouldContain("mcp_app__skill_search");
        skills.Content.ShouldContain("mcp_app__run_skill");
        skills.Content.ShouldNotContain("app_skill_search");
        skills.Content.ShouldNotContain("app_run_skill");
        skills.Content.ShouldContain("changes task");
        // Executors run on their own; the model is never offered them.
        skills.Content.ShouldNotContain("chat-reply-suggest");
    }

    [Fact]
    public async Task ShouldLeaveTheSkillCatalogOutWhenNoSkillCanStart()
    {
        var preview = await _standing.BuildAsync(_projectId, true, TestContext.Current.CancellationToken, skillsRunnable: false);

        preview.Layers.ShouldNotContain(layer => layer.Key == "skills.catalog");
    }

    [Fact]
    public async Task ShouldRejectStaleRevisionsAndInvalidEntries()
    {
        var token = TestContext.Current.CancellationToken;
        var created = await _memory.CreateAsync(new CreateMemoryEntryRequest(MemoryScope.User, null, MemoryKind.Preference,
            "Style", "Short answers."), MemoryAuthor.User, null, token);
        var entry = created.Entry.ShouldNotBeNull();

        var update = new UpdateMemoryEntryRequest(MemoryKind.Preference, "Style", "Very short answers.", ["tone"], true, true, entry.Revision);
        (await _memory.UpdateAsync(entry.Id, null, update, MemoryAuthor.User, null, token)).Status.ShouldBe(MemoryWriteStatus.Saved);
        (await _memory.UpdateAsync(entry.Id, null, update, MemoryAuthor.User, null, token)).Status.ShouldBe(MemoryWriteStatus.Conflict);
        (await _memory.CreateAsync(new CreateMemoryEntryRequest(MemoryScope.User, null, MemoryKind.Fact, " ", "x"),
            MemoryAuthor.User, null, token)).Status.ShouldBe(MemoryWriteStatus.Rejected);
        (await _memory.SearchAsync("very tone", null, token)).ShouldHaveSingleItem().Id.ShouldBe(entry.Id);
        await Should.ThrowAsync<ArgumentException>(() => _memory.CreateAsync(new CreateMemoryEntryRequest(
            MemoryScope.Project, null, MemoryKind.Fact, "No project", "x"), MemoryAuthor.User, null, token));
    }
}
