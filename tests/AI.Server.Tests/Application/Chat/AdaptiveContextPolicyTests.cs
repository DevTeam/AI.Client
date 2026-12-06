namespace AI.Application.Tests.Chat;

using System.Text.Json;
using AI.Application.Chat;
using AI.Application.Instructions;
using AI.Application.Search;
using AI.Application.Skills;
using AI.Application.Tools;
using AI.Application.Usage;
using AI.Contracts.Chat;
using AI.Contracts.Instructions;
using AI.Contracts.Settings;
using AI.Contracts.Skills;
using AI.Contracts.Tools;
using AI.Contracts.Usage;
using Shouldly;
using Moq;
using Xunit;

public sealed class AdaptiveContextPolicyTests
{
    private readonly ContextTokenEstimator _estimator = new();
    private AdaptiveContextPolicy Policy() => new(_estimator, new ConnectionContextLimitsResolver());

    [Fact]
    public void CompactCoreDoesNotPreloadInactiveCapabilityRules()
    {
        var preview = Policy().PrepareStanding(Preview(), Connection(4096, 1024), true);
        var core = preview.Layers.Single(item => item.Key == StandingInstructions.BaseKey);
        core.Tokens.ShouldBeLessThan(300);
        core.Content.ShouldNotContain("operationId");
        core.Content.ShouldNotContain("spawn_subtask");
        core.Content.ShouldNotContain("AddDirectoryGrants");
        preview.Layers.Single(item => item.Key == StandingInstructions.ProjectKey).Content.ShouldBe("Keep project rules.");
    }

    [Fact]
    public void CapabilityContractsAreSelectedByTrustedToolIdentityAndDeduplicated()
    {
        var policy = Policy();
        var security = Tool("app_security", "Security", app: true) with { ServerId = AppMcpServer.Id };
        var projects = Tool("app_projects", "Projects", app: true) with { ServerId = AppMcpServer.Id };
        policy.ToolInstructions([]).ShouldBeEmpty();
        policy.ToolInstructions([security with { ServerId = Guid.NewGuid() }]).ShouldBeEmpty();
        var modules = policy.ToolInstructions([security, projects]);
        modules.Select(item => item.Key).ShouldBe(["capability.writes", "capability.security"]);
        modules.ShouldAllBe(item => item.Required);
        modules.Single(item => item.Key == "capability.security").Content.ShouldContain("Never infer approval");
    }

    [Fact]
    public void ToolAndRequiredContractMustFitTogether()
    {
        var policy = Policy();
        var connection = Connection(4096, 1500);
        var security = Tool("app_security", "Security", app: true) with { ServerId = AppMcpServer.Id };
        _estimator.EstimateTools([security.ModelDefinition]).ShouldBeLessThan(policy.Resolve(connection).ToolTokens);
        policy.Choose(connection, "security", [new("user", new string('x', 2000))], [security]).Tools.ShouldBeEmpty();
    }

    [Fact]
    public void ScopedRunContractIsPartOfTheToolAdmissionCost()
    {
        var policy = Policy();
        var connection = Connection(4096, 1024);
        var execution = Tool("process_run", "Run a command");
        policy.Choose(connection, "command", [], [execution]).Tools.ShouldContain(execution);
        ModelInstruction[] scoped = [new("execution-policy", new string('x', 4000), Required: true,
            AppliesToTools: ["process_run"])];
        policy.Choose(connection, "command", [], [execution], scopedInstructions: scoped).Tools.ShouldBeEmpty();
    }
    private static ConnectionSettings Connection(long window, long reserve = 1_000) =>
        new(Guid.NewGuid(), "Test", "https://example.test/v1", "model", true, true, false,
            ContextWindowTokens: window, ReservedOutputTokens: reserve);

    [Theory]
    [InlineData(4_096)]
    [InlineData(8_192)]
    [InlineData(16_384)]
    [InlineData(32_768)]
    [InlineData(131_072)]
    public void ShouldFitTheCompleteRequestWithAnOversizedCatalogue(long window)
    {
        var connection = Connection(window);
        var policy = Policy();
        var preview = policy.PrepareStanding(Preview(), connection, true);
        var messages = preview.Layers.Where(layer => layer.Content.Length > 0)
            .Select(layer => new ChatCompletionMessage("system", layer.Content))
            .Append(new ChatCompletionMessage("user", "Read a file")).ToArray();
        var search = Tool("tool_search", "Find capabilities", app: true);
        var tools = Enumerable.Range(0, 100).Select(index => Tool($"tool_{index}", new string('x', 600))).Prepend(search).ToArray();

        var selection = policy.Choose(connection, "Read a file", messages, tools);
        var plan = new ChatContextPlanner(_estimator, new ChatContextCompactor(_estimator, new ContextSummaryWriter(new ContextTokenEstimator(), new ToolResultContextProjector(), new AdaptiveContextPolicy(new ContextTokenEstimator(), new AI.Contracts.Settings.ConnectionContextLimitsResolver())), new ToolResultContextProjector()),
            new ConnectionContextLimitsResolver(), policy).Plan(connection, "model", messages,
                selection.Tools.Select(tool => tool.ModelDefinition).ToArray());

        plan.Fits.ShouldBeTrue();
        selection.Tools.ShouldContain(search);
        selection.SelectedTokens.ShouldBeLessThanOrEqualTo(selection.BudgetTokens);
        selection.BudgetTokens.ShouldBeLessThanOrEqualTo(policy.Resolve(connection).ToolTokens);
        preview.TotalTokens.ShouldBeLessThanOrEqualTo(policy.Resolve(connection).InstructionTokens);
        preview.Layers.Single(layer => layer.Key == StandingInstructions.ProjectKey).Content.ShouldBe("Keep project rules.");
    }

    [Fact]
    public void ShouldReduceBudgetsWhenTheOutputReserveGrows()
    {
        var normal = Policy().Resolve(Connection(8_192, 1_000));
        var largeOutput = Policy().Resolve(Connection(8_192, 4_000));
        largeOutput.ToolTokens.ShouldBeLessThan(normal.ToolTokens);
        largeOutput.InstructionTokens.ShouldBeLessThan(normal.InstructionTokens);
        largeOutput.UsableTokens.ShouldBeLessThan(normal.UsableTokens);
        var exhausted = Policy().Resolve(Connection(1_024, 1_000));
        exhausted.ToolTokens.ShouldBe(0);
        exhausted.InstructionTokens.ShouldBe(0);
        Policy().Resolve(Connection(32_768, 1_000)).Compact.ShouldBeTrue();
        Policy().Resolve(Connection(32_768, 20_000)).Compact.ShouldBeTrue();
    }

    [Fact]
    public void ShouldExpandInstructionsAndToolsWithTheAvailableWindow()
    {
        var policy = Policy();
        var source = Preview();
        var small = policy.PrepareStanding(source, Connection(8_192), true);
        var large = policy.PrepareStanding(source, Connection(131_072), true);
        small.Profile.ShouldBe("Compact");
        large.Profile.ShouldBe("Full");
        small.TotalTokens.ShouldBeLessThan(large.TotalTokens);
        // A small window has no skills unless the person invokes one, so it lists none.
        small.Layers.Single(layer => layer.Key == StandingInstructions.SkillsKey).Content.ShouldBeEmpty();
        large.Layers.Single(layer => layer.Key == StandingInstructions.SkillsKey).Content.ShouldBe(source.Layers[^1].Content);
        var tools = Enumerable.Range(0, 100).Select(index => Tool($"tool_{index}", new string('x', 500))).ToArray();
        var smallTools = policy.Choose(Connection(8_192), "request", [], tools);
        var largeTools = policy.Choose(Connection(131_072), "request", [], tools);
        smallTools.Tools.Count.ShouldBeLessThan(largeTools.Tools.Count);
        source.Layers[0].Content.ShouldStartWith("Full guide");
    }

    [Fact]
    public void ShouldKeepTheFullBasePromptWhenOnlyTheSkillCatalogIsLarge()
    {
        var skills = Enumerable.Range(0, 400).Select(index =>
            new SkillCatalogEntry($"skill-{index}", "A useful procedure " + new string('d', 150))).ToArray();

        var prepared = Policy().PrepareStanding(Preview(skills: skills), Connection(131_072), true);

        // The catalog is fitted to its own share; it no longer decides the base prompt.
        prepared.Profile.ShouldBe("Full");
        prepared.Layers.Single(layer => layer.Key == StandingInstructions.BaseKey).Content
            .ShouldStartWith("Full guide");
    }

    [Fact]
    public void ShouldStepDownToTheShortenedGuideBeforeTheOneParagraphPrompt()
    {
        var policy = Policy();
        var source = Preview();
        var baseLayer = source.Layers[0] with { Content = new string('b', 40_000), CompactContent = "Shortened guide" };
        var layers = source.Layers.ToArray();
        layers[0] = baseLayer;
        var prepared = policy.PrepareStanding(source with { Layers = layers }, Connection(49_152), true);

        // The rules fit the standing budget, so the run is not compact, and the base prompt uses the
        // middle form instead of falling to the one-paragraph prompt.
        prepared.Profile.ShouldBe("Full");
        prepared.Layers.Single(layer => layer.Key == StandingInstructions.BaseKey).Content.ShouldBe("Shortened guide");
    }

    [Fact]
    public void ShouldSendInstructionFilePathsWhenTheirTextNoLongerFits()
    {
        var policy = Policy();
        var source = Preview();
        var layers = source.Layers.ToArray();
        layers[1] = layers[1] with
        {
            Content = "Project rules.\n" + new string('r', 200_000),
            CompactContent = "Project rules.\nInstruction files:\n- C:\\data\\AGENTS.md",
            BudgetTokens = 4_096
        };
        var overflowed = source with { Layers = layers, TotalTokens = layers.Sum(layer => layer.Tokens) };

        var prepared = policy.PrepareStanding(overflowed, Connection(131_072), true);

        // The person's rules stay; what gives way is the text of a file the model can read itself.
        var project = prepared.Layers.Single(layer => layer.Key == StandingInstructions.ProjectKey);
        project.Content.ShouldContain("Project rules.");
        project.Content.ShouldContain("C:\\data\\AGENTS.md");
        project.Content.ShouldNotContain("rrrr");
        project.Truncated.ShouldBeTrue();
        prepared.Profile.ShouldBe("Full");
    }

    [Fact]
    public void ShouldGiveMemoryAndTheCatalogTheirOwnSharesOfTheStandingBudget()
    {
        var policy = Policy();
        var source = Preview();
        ModelContextPreview WithMemory(string memory)
        {
            var layers = source.Layers.ToArray();
            layers[2] = layers[2] with
            {
                Content = memory, Tokens = _estimator.EstimateMessages([new ChatCompletionMessage("system", memory)]),
                BudgetTokens = 2_048
            };
            return source with { Layers = layers, TotalTokens = layers.Sum(layer => layer.Tokens) };
        }

        var small = policy.PrepareStanding(WithMemory("Memory\n- [one] A fact"), Connection(131_072), true);
        var large = policy.PrepareStanding(WithMemory("Memory\n- [one] " + new string('m', 40_000)), Connection(131_072), true);

        // What memory holds never decides how much of the catalog survives, and the largest memory
        // index stays inside its own small share.
        string Catalog(ModelContextPreview preview) =>
            preview.Layers.Single(layer => layer.Key == StandingInstructions.SkillsKey).Content;
        Catalog(large).ShouldBe(Catalog(small));
        large.Layers.Single(layer => layer.Key == StandingInstructions.MemoryKey).Tokens.ShouldBeLessThanOrEqualTo(2_048 + 64);
    }

    [Fact]
    public void ShouldNeverShowAPartialSkillCatalogWhenNoFormFits()
    {
        var policy = Policy();
        var source = Preview();
        var layers = source.Layers.ToArray();
        // The person's rules are mandatory and take the whole standing budget, so the catalog has
        // nothing left. The window is large enough that skills are offered at all, so this is the
        // fitting path and not the small-window rule that drops the catalog before it is fitted.
        layers[1] = layers[1] with
        {
            Content = "Keep project rules." + new string('p', 200_000),
            Tokens = _estimator.EstimateMessages([new ChatCompletionMessage("system", new string('p', 200_000))])
        };
        var prepared = policy.PrepareStanding(source with { Layers = layers, TotalTokens = layers.Sum(layer => layer.Tokens) },
            Connection(65_536), true);

        var skills = prepared.Layers.Single(layer => layer.Key == StandingInstructions.SkillsKey);
        // A list of some skills reads as the list of all of them, so what is left is either a rule that
        // says how to look one up or nothing at all, and the layer says it is not the whole catalog.
        skills.Content.ShouldNotContain("skill-0");
        skills.Truncated.ShouldBeTrue();
        skills.Sources.ShouldAllBe(item => !item.Included);
        skills.Content.ShouldBeOneOf(string.Empty, SkillCatalogText.RulesOnly);
    }

    [Fact]
    public void ShouldCutTheMemoryIndexBetweenWholeEntriesAndSayMoreExist()
    {
        var source = Preview();
        var layers = source.Layers.ToArray();
        var entries = string.Join("\n", Enumerable.Range(0, 200).Select(index =>
            $"- [id-{index}] (user, fact) An entry long enough to need its own room in the index {new string('m', 40)}"));
        layers[2] = layers[2] with
        {
            Content = "Memory\n" + entries, Tokens = _estimator.EstimateMessages([new ChatCompletionMessage("system", entries)])
        };

        var memory = Policy().PrepareStanding(source with { Layers = layers, TotalTokens = layers.Sum(layer => layer.Tokens) },
            Connection(131_072), true).Layers.Single(layer => layer.Key == StandingInstructions.MemoryKey);

        // An entry is never shown half: the index stops between entries and says how to read the rest.
        memory.Content.ShouldContain("- [id-0]");
        memory.Content.ShouldContain("More memory entries are available through app_read resource=Memory.");
        memory.Content.ShouldNotContain("- [id-199]");
        memory.Truncated.ShouldBeTrue();
        memory.Content.Split('\n').Where(line => line.StartsWith("- ", StringComparison.Ordinal))
            .ShouldAllBe(line => line.Length > 20);
    }

    [Theory]
    [InlineData(262_144, SkillCatalogForm.Full)]
    [InlineData(196_608, SkillCatalogForm.Full)]
    [InlineData(131_072, SkillCatalogForm.Brief)]
    // The catalog grows with the product: past this weight a 64K window only fits the ids.
    [InlineData(98_304, SkillCatalogForm.Brief)]
    [InlineData(65_536, SkillCatalogForm.Ids)]
    [InlineData(49_152, SkillCatalogForm.Ids)]
    [InlineData(32_768, SkillCatalogForm.Families)]
    public void ShouldShowTheWholeSkillCatalogInTheMostDetailedFormTheWindowAllows(long window, SkillCatalogForm expected)
    {
        var skills = new BuiltInSkillCatalog().List().Where(skill => skill.Enabled && skill.Kind != SkillKinds.Executor)
            .Select(SkillCatalogEntry.Of).ToArray();

        var prepared = Policy().PrepareStanding(Preview(skills: skills), Connection(window), true)
            .Layers.Single(layer => layer.Key == StandingInstructions.SkillsKey);

        // A form is all or nothing: no skill is cut from the list to make it fit.
        prepared.Content.ShouldBe(SkillCatalogText.Layer(skills, expected));
        prepared.Tokens.ShouldBeLessThanOrEqualTo(prepared.BudgetTokens);
    }

    [Theory]
    [InlineData(16_384)]
    [InlineData(8_192)]
    [InlineData(4_096)]
    public void ASmallWindowListsNoSkills(long window)
    {
        Policy().OffersSkills(Connection(window)).ShouldBeFalse();
        // The default window of a connection whose window is unknown keeps them.
        Policy().OffersSkills(Connection(32_768)).ShouldBeTrue();
        var skills = new BuiltInSkillCatalog().List().Where(skill => skill.Enabled && skill.Kind != SkillKinds.Executor)
            .Select(SkillCatalogEntry.Of).ToArray();

        var prepared = Policy().PrepareStanding(Preview(skills: skills), Connection(window), true)
            .Layers.Single(layer => layer.Key == StandingInstructions.SkillsKey);

        prepared.Content.ShouldBeEmpty();
        prepared.Tokens.ShouldBe(0);
        prepared.Truncated.ShouldBeTrue();
        prepared.Sources.ShouldAllBe(source => !source.Included);
    }

    [Fact]
    public void ShouldUseThePreparedCompactInstructionWithoutClippingItsText()
    {
        var source = new ModelInstruction("run.protocol", new string('f', 2_000), Required: true,
            CompactContent: "Complete the authorized task and preserve the call protocol.");
        var small = Policy().SelectInstructions([source], Connection(8_192)).ShouldHaveSingleItem();
        var large = Policy().SelectInstructions([source], Connection(131_072)).ShouldHaveSingleItem();
        small.Content.ShouldBe(source.CompactContent);
        large.Content.ShouldBe(source.Content);
        source.Content.ShouldBe(new string('f', 2_000));
    }

    [Fact]
    public void ShouldPreserveRequiredInstructionsAndSpendOptionalBudgetByPriority()
    {
        var mandatory = new ModelInstruction("run.protocol", "Always finish the protocol.", Required: true);
        var high = new ModelInstruction("high", new string('h', 400), 100);
        var low = new ModelInstruction("low", new string('l', 1_000), 1, ModelInstructionLifetime.Request);
        var chosen = Policy().SelectInstructions([low, high, mandatory], Connection(8_192));
        chosen.ShouldContain(mandatory);
        chosen.ShouldContain(high);
        chosen.ShouldNotContain(low);
    }

    [Fact]
    public void ShouldPreserveOversizedUserInstructionsAndExplainTheFailure()
    {
        var policy = Policy();
        var connection = Connection(4_096);
        var source = Preview(new string('p', 20_000));
        var prepared = policy.PrepareStanding(source, connection, true);
        prepared.Layers.Single(layer => layer.Key == StandingInstructions.ProjectKey).Content.ShouldBe(source.Layers[1].Content);
        var messages = prepared.Layers.Where(layer => layer.Content.Length > 0).Select(layer => new ChatCompletionMessage("system", layer.Content))
            .Append(new ChatCompletionMessage("user", "Hello")).ToArray();
        var plan = new ChatContextPlanner(_estimator, new ChatContextCompactor(_estimator, new ContextSummaryWriter(new ContextTokenEstimator(), new ToolResultContextProjector(), new AdaptiveContextPolicy(new ContextTokenEstimator(), new AI.Contracts.Settings.ConnectionContextLimitsResolver())), new ToolResultContextProjector()),
            new ConnectionContextLimitsResolver(), policy).Plan(connection, "model", messages, []);
        plan.Fits.ShouldBeFalse();
        var error = new ContextWindowExceededException(plan);
        error.Message.ShouldContain("Context window 4096");
        error.Message.ShouldContain("history compaction cannot make this request fit");
    }

    [Fact]
    public async Task ShouldNotAskAnLlmToCompactAnUnavoidableFailure()
    {
        var policy = Policy();
        var summarizer = new Mock<IContextSummarizer>(MockBehavior.Strict);
        var messages = new ChatCompletionMessage[] { new("system", new string('s', 20_000)),
            new("user", "Earlier question"), new("assistant", "Earlier answer"), new("user", "Current question") };
        var plan = await new ChatContextPlanner(_estimator, new ChatContextCompactor(_estimator, new ContextSummaryWriter(new ContextTokenEstimator(), new ToolResultContextProjector(), new AdaptiveContextPolicy(new ContextTokenEstimator(), new AI.Contracts.Settings.ConnectionContextLimitsResolver())), new ToolResultContextProjector()),
            new ConnectionContextLimitsResolver(), policy).PlanAsync(Connection(4_096), "model", messages, [], summarizer.Object,
                800, TestContext.Current.CancellationToken);
        plan.Fits.ShouldBeFalse();
        plan.Messages.ShouldContain(message => message.Content == "Current question");
        summarizer.VerifyNoOtherCalls();
    }

    [Fact]
    public void ShouldPreferDiscoveryAndQuestionsToExpensiveAppManagementTools()
    {
        var search = Tool("tool_search", "Search tools", app: true);
        var ask = Tool("ask_user", "Ask the user", app: true);
        var management = Enumerable.Range(0, 20).Select(index => Tool($"app_manage_{index}", new string('m', 1_000), app: true)).ToArray();
        var selection = Policy().Choose(Connection(4_096), "Manage projects", [], [.. management, ask, search]);
        selection.Tools.ShouldContain(search);
        selection.Tools.ShouldContain(ask);
        selection.Tools.ShouldNotContain(tool => management.Contains(tool));
    }

    [Fact]
    public void ShouldNotLetDiscoveredToolsBypassTheBudget()
    {
        var huge = Tool("huge", new string('h', 20_000));
        var small = Tool("small", "Operation");
        var selection = Policy().Choose(Connection(8_192), "huge", [], [huge, small],
            new HashSet<string>([huge.ModelDefinition.Name]));
        selection.Tools.ShouldNotContain(huge);
        selection.SelectedTokens.ShouldBeLessThanOrEqualTo(selection.BudgetTokens);
    }

    [Fact]
    public void ShouldProtectCurrentProtocolButNotToolsFromOlderUserTurns()
    {
        var old = Tool("old", new string('o', 10_000));
        var current = Tool("current", new string('c', 3_000));
        ChatCompletionMessage[] messages = [new("user", "old task"),
            new("assistant", "", [new ChatToolCall("old-call", old.ModelDefinition.Name, "{}")]),
            new("tool", "done", ToolCallId: "old-call"), new("user", "new task"),
            new("assistant", "", [new ChatToolCall("current-call", current.ModelDefinition.Name, "{}")]),
            new("tool", "done", ToolCallId: "current-call")];
        var selection = Policy().Choose(Connection(8_192), "new task", messages, [old, current]);
        selection.Tools.ShouldContain(current);
        selection.Tools.ShouldNotContain(old);
        // Only protocol-required definitions may exceed the schema share; the final planner still validates them.
        selection.SelectedTokens.ShouldBeGreaterThan(selection.BudgetTokens);
        messages[2].Content.ShouldBe("done");
    }

    [Fact]
    public void ShouldKeepTheTurnsToolsWhenAMessageJoinsTheTurn()
    {
        var submit = Tool("app_runs", new string('r', 3_000), app: true);
        var read = Tool("app_read", new string('a', 3_000), app: true);
        var others = Enumerable.Range(0, 20).Select(index => Tool($"other_{index}", new string('x', 1_000))).ToArray();
        // The charter the lead submitted joins its own turn; the history is past the window.
        ChatCompletionMessage[] messages = [new("user", "/team " + new string('u', 400_000)),
            new("assistant", "", [new ChatToolCall("call-1", submit.ModelDefinition.Name, "{}")]),
            new("tool", "queued", ToolCallId: "call-1"), new("user", "Team charter", JoinsTurn: true),
            new("assistant", "", [new ChatToolCall("call-2", read.ModelDefinition.Name, "{}")]),
            new("tool", "messages", ToolCallId: "call-2")];

        var selection = Policy().Choose(Connection(131_072), "/team", messages, [submit, read, .. others]);

        selection.Tools.ShouldContain(submit);
        selection.Tools.ShouldContain(read);
    }

    [Fact]
    public void ShouldKeepBasicFileAndExecutionToolsForARequestNoDescriptionMatches()
    {
        string[] basic = ["read_text_file", "write_file", "edit_file", "grep_files", "list_directory", "search_files",
            "directory_tree", "process_run", "process_wait", "process_stop", "trigger_wait"];
        var core = basic.Select(name => Tool(name, new string('d', 1_500))).ToArray();
        // Shorter schemas would win every free place, and a pin narrows the ordinary ones to a handful.
        var others = Enumerable.Range(0, 30).Select(index => Tool($"other_{index}", "Short")).ToArray();
        var sandboxed = Tool("process_run_sandboxed", new string('d', 1_500));
        var pinned = new HashSet<string>([others[0].ModelDefinition.Name], StringComparer.Ordinal);

        var selection = Policy().Choose(Connection(131_072), "Переведи фрагмент и запиши результат", [],
            [.. others, .. core, sandboxed], pinned);

        selection.Tools.ShouldContain(others[0]);
        foreach (var tool in core) selection.Tools.ShouldContain(tool);
        selection.Tools.ShouldNotContain(sandboxed);
        selection.Tools.Count.ShouldBeLessThan(others.Length + core.Length);
    }

    [Theory]
    [InlineData("какие файлы у менят есть")]
    [InlineData("Welche Dateien habe ich?")]
    [InlineData("我有哪些文件")]
    public void ShouldRankToolsByTheConceptsARequestNamesInAnyLanguage(string request)
    {
        var policy = new AdaptiveContextPolicy(_estimator, new ConnectionContextLimitsResolver(), concepts: new ToolConcepts());
        var search = Tool("tool_search", "Search tools", app: true);
        var app = AppNames.Select(name => Tool(name, new string('a', 400), app: true)).ToArray();
        var listing = ListingNames.Select(name => Tool(name, new string('r', 400))).ToArray();
        var theme = Tool("app_theme", new string('t', 100), app: true);

        var selection = policy.Choose(Connection(8_192), request, [], [.. app, theme, .. listing, search]);

        selection.Tools[0].ShouldBe(search);
        selection.Tools.Skip(1).Take(listing.Length).ShouldBe(listing, ignoreOrder: true);
        selection.Tools.ShouldNotContain(theme);
    }

    private static readonly string[] AppNames = ["ask_user", "plan_update", "skill_search", "run_skill", "spawn_subtask"];
    private static readonly string[] ListingNames = ["directory_tree", "list_directory"];

    [Fact]
    public void ACompactWindowKeepsItsWholeSchemaShareUnderHistoryPressure()
    {
        // A local model at 8K with a loaded playbook in its history got 588 schema tokens, one tool, and
        // could only call that one. The planner shortens the history instead.
        var policy = new AdaptiveContextPolicy(_estimator, new ConnectionContextLimitsResolver(), concepts: new ToolConcepts());
        var connection = Connection(8_192);
        var search = Tool("tool_search", "Search tools", app: true);
        var runSkill = Tool("run_skill", new string('s', 1_200), app: true);
        var files = FileToolNames.Select(name => Tool(name, new string('f', 600))).ToArray();
        ChatCompletionMessage[] messages = [new("user", "Тестируем редактирование нескольких файлов"),
            new("tool", new string('p', 40_000), ToolCallId: "skill")];

        var selection = policy.Choose(connection, "Тестируем редактирование нескольких файлов", messages, [runSkill, .. files, search]);

        selection.BudgetTokens.ShouldBe(policy.Resolve(connection).ToolTokens);
        selection.Tools.Count.ShouldBeGreaterThan(2);
        selection.Tools.ShouldContain(search);
        selection.Tools.ShouldContain(files.Single(tool => tool.OriginalName == "edit_file"));
    }

    private static readonly string[] FileToolNames = ["edit_file", "read_text_file", "list_directory"];

    [Fact]
    public void ShouldKeepAFloorOfToolsWhenHistoryAloneExceedsTheWindow()
    {
        var search = Tool("tool_search", "Find capabilities", app: true);
        var ask = Tool("ask_user", "Ask the person", app: true);
        var others = Enumerable.Range(0, 20).Select(index => Tool($"other_{index}", new string('x', 200))).ToArray();
        // The planner summarizes such a history after the choice; the turn must still have tools then.
        ChatCompletionMessage[] messages = [new("user", "request"), new("assistant", new string('h', 600_000))];

        var selection = Policy().Choose(Connection(131_072), "request", messages, [search, ask, .. others]);

        selection.BudgetTokens.ShouldBeGreaterThan(0);
        selection.Tools.ShouldContain(search);
        selection.Tools.ShouldContain(ask);
        selection.SelectedTokens.ShouldBeLessThanOrEqualTo(selection.BudgetTokens);
    }

    [Fact]
    public void ShouldReleaseProtocolDefinitionsAfterACheckpointRemovesTheirCalls()
    {
        var policy = Policy();
        var connection = Connection(8_192);
        var completed = Tool("completed", new string('c', 3_000));
        var search = Tool("tool_search", "Find capabilities", app: true);
        ChatCompletionMessage[] before = [new("user", "Investigate"),
            new("assistant", "", [new ChatToolCall("call-1", completed.ModelDefinition.Name, "{}")]),
            new("tool", "Evidence", ToolCallId: "call-1")];
        var previous = policy.Choose(connection, "Investigate", before, [completed, search]);
        previous.Tools.ShouldContain(completed);
        ChatCompletionMessage[] after = [new("user", "Investigate"), new("user", "Checkpoint: finished the inspection.")];
        var next = policy.Choose(connection, "Investigate", after, [completed, search], previousTools: previous.Tools);
        next.Tools.ShouldNotContain(completed);
        next.Tools.ShouldContain(search);
        next.SelectedTokens.ShouldBeLessThanOrEqualTo(next.BudgetTokens);
    }

    [Fact]
    public void ShouldReserveSpaceForCurrentTextAndTrailingGuidanceBeforeSelectingTools()
    {
        // A compact window keeps its schema share whatever the history (see the compact test above);
        // a larger one gives schema room to the history it has to carry.
        var tools = Enumerable.Range(0, 20).Select(index => Tool($"tool_{index}", new string('x', 4_000))).ToArray();
        var policy = Policy();
        var connection = Connection(65_536);
        var ordinary = policy.Choose(connection, "request", [], tools);
        var pressured = policy.Choose(connection, "request", [new("system", new string('s', 180_000)), new("user", new string('u', 20_000))],
            tools, trailingInstructionTokens: 8_000);
        pressured.SelectedTokens.ShouldBeLessThan(ordinary.SelectedTokens);
        pressured.BudgetTokens.ShouldBeLessThan(ordinary.BudgetTokens);
    }

    [Fact]
    public void ShouldKeepTheExactSchemaAndCachedPrefixAsTheTurnGrows()
    {
        var policy = Policy();
        var connection = Connection(16_384);
        var tools = Enumerable.Range(0, 30).Select(index => Tool($"tool_{index}", "Generic operation " + new string('x', 500))).ToArray();
        ChatCompletionMessage[] firstMessages = [new("system", "Stable instructions"), new("user", "Investigate")];
        var first = policy.Choose(connection, "Investigate", firstMessages, tools);
        ChatCompletionMessage[] nextMessages = [.. firstMessages, new("assistant", "Working"), new("tool", "New evidence")];
        var next = policy.Choose(connection, "Investigate", nextMessages, tools, previousTools: first.Tools);
        next.Tools.ShouldBe(first.Tools);

        var tracker = new PromptPrefixTracker(_estimator);
        var key = new PromptPrefixKey(Guid.NewGuid(), Guid.NewGuid(), TokenUsagePurpose.Answer);
        tracker.Compare(key, tracker.Shape(Request(firstMessages, first.Tools))).ShouldBeNull();
        var prefix = tracker.Compare(key, tracker.Shape(Request(nextMessages, next.Tools))).ShouldNotBeNull();
        prefix.Change.ShouldBeNull();
        prefix.ReusableTokens.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void ShouldAddADiscoveredCapabilityOnceAndKeepItsSchemaStable()
    {
        var policy = Policy();
        var connection = Connection(8_192);
        var tools = Enumerable.Range(0, 30).Select(index => Tool($"tool_{index}", new string('x', 500))).ToArray();
        var first = policy.Choose(connection, "request", [], tools);
        var discovered = tools.First(tool => !first.Tools.Contains(tool));
        var pins = new HashSet<string>([discovered.ModelDefinition.Name]);
        var next = policy.Choose(connection, "request", [], tools, pins, first.Tools);
        var again = policy.Choose(connection, "request", [], tools, pins, next.Tools);
        next.Tools.ShouldContain(discovered);
        again.Tools.ShouldBe(next.Tools);
        next.SelectedTokens.ShouldBeLessThanOrEqualTo(next.BudgetTokens);
        discovered.ModelDefinition.InputSchema.GetRawText().ShouldBe("{}");
    }

    [Fact]
    public void ShouldEvictOptionalToolsUnderPressureAndKeepSurvivorsInOrder()
    {
        var policy = Policy();
        var connection = Connection(65_536);
        var tools = Enumerable.Range(0, 30).Select(index => Tool($"tool_{index}", new string('x', 4_000))).ToArray();
        var first = policy.Choose(connection, "request", [], tools);
        var next = policy.Choose(connection, "request", [new("system", new string('s', 200_000)), new("user", "request")],
            tools, previousTools: first.Tools);
        next.Tools.Count.ShouldBeLessThan(first.Tools.Count);
        next.SelectedTokens.ShouldBeLessThanOrEqualTo(next.BudgetTokens);
        next.Tools.ShouldBe(first.Tools.Where(next.Tools.Contains));
    }

    [Fact]
    public void ShouldCombineBatchedSearchesAndReleasePrioritiesAfterSelection()
    {
        var catalog = new ToolCatalogRegistry();
        var run = new ToolRunContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true);
        using var scope = catalog.Begin(run);
        var alpha = Tool("alpha", "alpha");
        var beta = Tool("beta", "beta");
        catalog.Update(run, [alpha, beta]);
        catalog.SearchAndPin(run, "alpha", 1);
        catalog.SearchAndPin(run, "beta", 1);
        catalog.ConsumePinned(run).ShouldBe(new HashSet<string>([alpha.ModelDefinition.Name, beta.ModelDefinition.Name]));
        catalog.GetPinned(run).ShouldBeEmpty();
        catalog.SearchAndPin(run, "beta", 1);
        catalog.ConsumePinned(run).ShouldBe(new HashSet<string>([beta.ModelDefinition.Name]));
    }

    private ModelContextPreview Preview(string project = "Keep project rules.", IReadOnlyList<SkillCatalogEntry>? skills = null)
    {
        ModelContextLayer Layer(string key, string text) => new(key, key, [], text,
            _estimator.EstimateMessages([new ChatCompletionMessage("system", text)]), 24_576, false);
        var layers = new[] { Layer(StandingInstructions.BaseKey, "Full guide " + new string('b', 4_000)) with
                { CompactContent = "Shortened guide" },
            Layer(StandingInstructions.ProjectKey, project), Layer(StandingInstructions.MemoryKey, "Memory\n- [one] A fact"),
            Layer(StandingInstructions.SkillsKey, SkillCatalogText.Layer(skills ?? Enumerable.Range(0, 100)
                .Select(index => new SkillCatalogEntry($"skill-{index}", "A useful procedure " + new string('d', 120))).ToArray(),
                SkillCatalogForm.Full)) };
        return new(layers, layers.Sum(layer => layer.Tokens));
    }

    private static AgentTool Tool(string name, string description, bool app = false)
    {
        var schema = JsonElement.Parse("{}");
        var definition = new ChatToolDefinition((app ? ToolRef.AppPrefix : ToolRef.BuiltInPrefix) + name, description, schema);
        return new(definition, ToolDescriptor.Basic(name, name, description, schema), Guid.NewGuid(), name, name);
    }

    private static ChatCompletionRequest Request(IReadOnlyList<ChatCompletionMessage> messages, IReadOnlyList<AgentTool> tools) =>
        new("https://example.test/v1", "model", null, "Investigate", ContextMessages: messages,
            Tools: tools.Select(tool => tool.ModelDefinition).ToArray());

    [Theory]
    [InlineData(32_768)]
    [InlineData(131_072)]
    [InlineData(250_000)]
    public void ShouldRetainEveryOfferedToolDuringProgressiveDiscovery(long window)
    {
        var policy = Policy();
        var connection = Connection(window);
        var tools = Enumerable.Range(0, 45).Select(index => Tool($"operation_{index}", new string('x', 1_000))).ToArray();
        var initial = policy.Choose(connection, "request", [new("user", "request")], tools);
        initial.SelectedTokens.ShouldBeLessThanOrEqualTo(initial.BudgetTokens * 4 / 5);
        var previous = initial;
        for (var step = 0; step < 3; step++)
        {
            var discovered = tools.First(tool => !previous.Tools.Contains(tool));
            var cost = _estimator.EstimateTools([discovered.ModelDefinition]);
            if (previous.SelectedTokens + cost > previous.BudgetTokens) break;
            var pins = new HashSet<string>([discovered.ModelDefinition.Name]);
            var next = policy.Choose(connection, "request", [new("user", "request")], tools, pins, previous.Tools);
            next.Tools.Take(previous.Tools.Count).ShouldBe(previous.Tools);
            next.Tools.ShouldContain(discovered);
            next.Reason.ShouldBe("expanded");
            next.AddedCount.ShouldBe(1);
            next.RemovedCount.ShouldBe(0);
            next.Reordered.ShouldBeFalse();
            next.SelectedTokens.ShouldBeLessThanOrEqualTo(next.BudgetTokens);
            policy.Choose(connection, "another query", [new("user", "request")], tools, previousTools: next.Tools).Tools.ShouldBe(next.Tools);
            previous = next;
        }
        previous.Tools.Count.ShouldBeGreaterThan(initial.Tools.Count);
    }

    [Fact]
    public void ShouldUseLargeWindowHeadroomInsteadOfTheFormerSixThousandTokenCeiling()
    {
        var policy = Policy();
        var tools = Enumerable.Range(0, 49).Select(index => Tool($"operation_{index}", new string('x', 1_000))).ToArray();
        var connection = Connection(250_000, 10_000);
        var selection = policy.Choose(connection, "request", [new("system", new string('s', 38_000)), new("user", "request")], tools);
        selection.SelectedTokens.ShouldBeGreaterThan(6_000);
        selection.Tools.Count.ShouldBeGreaterThan(16);
        var smaller = policy.Choose(Connection(32_768), "request", [], tools);
        selection.BudgetTokens.ShouldBeGreaterThan(smaller.BudgetTokens);
    }

    [Fact]
    public void ShouldKeepASmallWorkingSetWhenASkillPinsItsTools()
    {
        var policy = Policy();
        var working = new[]
        {
            Tool("app_read", "Read application state", app: true),
            Tool("ask_user", "Ask for missing choices", app: true),
            Tool("skill_search", "Find a skill", app: true),
            Tool("tool_search", "Find a tool", app: true),
            Tool("run_skill", "Run a skill", app: true)
        };
        var others = Enumerable.Range(0, 35).Select(index => Tool($"operation_{index}", "Unrelated operation")).ToArray();
        var pins = working.Select(tool => tool.ModelDefinition.Name).ToHashSet(StringComparer.Ordinal);

        var selection = policy.Choose(Connection(250_000, 10_000), "Configure project", [], [.. working, .. others], pins);

        selection.Tools.Count.ShouldBe(8);
        foreach (var tool in working) selection.Tools.ShouldContain(tool);
        selection.Tools.ShouldContain(tool => tool.OriginalName == "tool_search");
    }

    [Fact]
    public void ShouldReduceTheSchemaBudgetWhenConversationHistoryConsumesHeadroom()
    {
        var policy = Policy();
        var connection = Connection(131_072);
        var tools = Enumerable.Range(0, 30).Select(index => Tool($"operation_{index}", new string('x', 3_000))).ToArray();
        ChatCompletionMessage[] start = [new("system", "Stable"), new("user", "request")];
        var first = policy.Choose(connection, "request", start, tools);
        ChatCompletionMessage[] history = [.. start, new("assistant", new string('h', 470_000))];
        var next = policy.Choose(connection, "request", history, tools, previousTools: first.Tools);
        next.BudgetTokens.ShouldBeLessThan(first.BudgetTokens);
        next.Reason.ShouldBe("pressure");
        next.RemovedCount.ShouldBeGreaterThan(0);
        next.Tools.Count.ShouldBeLessThan(first.Tools.Count);
        next.SelectedTokens.ShouldBeLessThanOrEqualTo(next.BudgetTokens);
        next.Tools.ShouldBe(first.Tools.Where(next.Tools.Contains));
        policy.Choose(connection, "request", history, tools, previousTools: next.Tools).Tools.ShouldBe(next.Tools);
    }

    [Fact]
    public void ShouldGrowTheCarriedSetIntoLargeWindowHeadroomInsteadOfEvicting()
    {
        // A call to a tool the set lacks used to reselect the whole set once the schema share was
        // full, changing the request's start and missing the provider cache on all of it.
        var policy = Policy();
        var connection = Connection(400_000, 10_000);
        var tools = Enumerable.Range(0, 40).Select(index => Tool($"operation_{index}", new string('x', 4_000))).ToArray();
        var large = Tool("large", new string('y', 60_000));
        ChatCompletionMessage[] start = [new("user", "request")];
        var first = policy.Choose(connection, "request", start, [.. tools, large]);
        first.Tools.ShouldNotContain(large);
        ChatCompletionMessage[] called = [.. start,
            new("assistant", "", [new ChatToolCall("call-1", large.ModelDefinition.Name, "{}")]),
            new("tool", "Done", ToolCallId: "call-1")];
        (first.SelectedTokens + _estimator.EstimateTools([large.ModelDefinition])).ShouldBeGreaterThan(first.BudgetTokens);

        var next = policy.Choose(connection, "request", called, [.. tools, large], previousTools: first.Tools);

        next.Tools.ShouldBe([.. first.Tools, large]);
        next.Reason.ShouldBe("expanded");
        next.RemovedCount.ShouldBe(0);
        next.SelectedTokens.ShouldBeLessThanOrEqualTo(next.BudgetTokens);
        policy.Choose(connection, "request", called, [.. tools, large], previousTools: next.Tools).Tools.ShouldBe(next.Tools);
    }

    [Fact]
    public void ShouldStartATurnFromTheToolsItsBranchLastSent()
    {
        var clock = new TestClock();
        var memory = new ToolSetMemory(clock);
        var chatId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var alpha = Tool("alpha", "Alpha");
        var beta = Tool("beta", "Beta");
        var gamma = Tool("gamma", "Gamma");
        memory.Recall(chatId, branchId, "model", [alpha, beta]).ShouldBeNull();

        memory.Remember(chatId, branchId, "model", [beta, gamma, alpha]);

        // Sent order is kept, and a tool no longer offered is left out.
        memory.Recall(chatId, branchId, "model", [alpha, beta]).ShouldBe([beta, alpha]);
        memory.Recall(chatId, branchId, "other-model", [alpha, beta]).ShouldBeNull();
        memory.Recall(chatId, Guid.NewGuid(), "model", [alpha, beta]).ShouldBeNull();
        clock.UtcNow += ToolSetMemory.Lifetime + TimeSpan.FromSeconds(1);
        memory.Recall(chatId, branchId, "model", [alpha, beta]).ShouldBeNull();
    }

    [Fact]
    public void ShouldHandBackSchemasInsteadOfPinningWhenSearchIsDeferred()
    {
        var catalog = new ToolCatalogRegistry();
        var run = new ToolRunContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true);
        using var scope = catalog.Begin(run);
        var schema = JsonElement.Parse("{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"}}}");
        var read = Tool("read_text_file", "Read a text file") with { };
        read = read with { ModelDefinition = read.ModelDefinition with { InputSchema = schema } };
        catalog.Update(run, [read]);
        catalog.SetDeferred(run, true);

        var found = catalog.SearchAndPin(run, "read text file", 5);

        found.Deferred.ShouldBeTrue();
        var match = found.Tools.ShouldHaveSingleItem();
        match.InputSchema.ShouldNotBeNull().GetRawText().ShouldBe(schema.GetRawText());
        match.Prioritized.ShouldBeFalse();
        catalog.ConsumePinned(run).ShouldBeEmpty();
        catalog.SetDeferred(run, false);
        catalog.SearchAndPin(run, "read text file", 5).Tools.Single().InputSchema.ShouldBeNull();
        catalog.ConsumePinned(run).ShouldContain(read.ModelDefinition.Name);
    }

    [Theory]
    [InlineData("{\"name\":\"mcp_built_in__read\",\"arguments\":{\"path\":\"a.txt\"}}")]
    [InlineData("{\"name\":\"read\",\"arguments\":{\"path\":\"a.txt\"}}")]
    [InlineData("{\"name\":\"read\",\"arguments\":\"{\\\"path\\\":\\\"a.txt\\\"}\"}")]
    [InlineData("{\"name\":\"read\",\"path\":\"a.txt\"}")]
    public void ShouldTakeAStandInCallApartIntoTheToolItNames(string arguments)
    {
        var read = Tool("read", "Read files");
        var resolved = new ToolCallStandIn().Resolve(new ChatToolCall("call-1", ToolRef.CallToolName, arguments), [read]);
        resolved.Id.ShouldBe("call-1");
        resolved.Name.ShouldBe(read.ModelDefinition.Name);
        JsonElement.Parse(resolved.Arguments).GetProperty("path").GetString().ShouldBe("a.txt");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"arguments\":{}}")]
    [InlineData("{\"name\":\"mcp_app__call_tool\"}")]
    public void ShouldLeaveAnUnreadableStandInCallForItsServerToRefuse(string arguments)
    {
        var call = new ChatToolCall("call-1", ToolRef.CallToolName, arguments);
        new ToolCallStandIn().Resolve(call, [Tool("read", "Read files")]).ShouldBe(call);
        var ordinary = new ChatToolCall("call-2", "mcp_built_in__read", "{}");
        new ToolCallStandIn().Resolve(ordinary, [Tool("read", "Read files")]).ShouldBe(ordinary);
    }

    [Fact]
    public void ShouldOfferTheStandInOnlyOutsideACompactWindow()
    {
        var policy = Policy();
        var standIn = Tool("call_tool", "Call a discovered tool", app: true) with { ServerId = AppMcpServer.Id };
        var search = Tool("tool_search", "Find a tool", app: true) with { ServerId = AppMcpServer.Id };
        var large = policy.Choose(Connection(400_000, 10_000), "request", [], [search, standIn]);
        large.Tools.ShouldContain(standIn);
        policy.ToolInstructions(large.Tools).Single(item => item.Key == "capability.discovery").Content.ShouldContain("call_tool");
        var compact = policy.Choose(Connection(8_192), "request", [], [search, standIn]);
        policy.Resolve(Connection(8_192)).Compact.ShouldBeTrue();
        compact.Tools.ShouldNotContain(standIn);
        policy.ToolInstructions(compact.Tools).Single(item => item.Key == "capability.discovery").Content.ShouldNotContain("call_tool");
    }

    private sealed class TestClock : AI.Application.Projects.IClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public void ShouldReportPermissionRemovalAndSchemaChangesWithoutKeepingStaleDefinitions()
    {
        var policy = Policy();
        var connection = Connection(32_768);
        var read = Tool("read", "Read files");
        var write = Tool("write", "Write files");
        var first = policy.Choose(connection, "files", [], [read, write]);
        var updatedRead = read with { ModelDefinition = read.ModelDefinition with { Description = "Read permitted files" } };
        var next = policy.Choose(connection, "files", [], [updatedRead], previousTools: first.Tools);
        next.Tools.ShouldBe([updatedRead]);
        next.Reason.ShouldBe("catalog_changed");
        next.RemovedCount.ShouldBe(1);
        next.DefinitionChangedCount.ShouldBe(1);
        next.AddedCount.ShouldBe(0);
        next.Reordered.ShouldBeFalse();
    }

    [Fact]
    public void ShouldAppendDiscoveredToolsBeyondTheOpportunisticCountWhileTheyFit()
    {
        var policy = Policy();
        var connection = Connection(32_768);
        var tools = Enumerable.Range(0, 25).Select(index => Tool($"operation_{index}", "Operation")).ToArray();
        var first = policy.Choose(connection, "request", [], tools);
        first.Tools.Count.ShouldBe(policy.Resolve(connection).MaximumTools);
        var discovered = tools.First(tool => !first.Tools.Contains(tool));
        var next = policy.Choose(connection, "request", [], tools,
            new HashSet<string>([discovered.ModelDefinition.Name]), first.Tools);
        next.Tools.ShouldBe([.. first.Tools, discovered]);
        next.SelectedTokens.ShouldBeLessThanOrEqualTo(next.BudgetTokens);
        policy.Choose(connection, "request", [], tools, previousTools: next.Tools).Tools.ShouldBe(next.Tools);
    }
}
