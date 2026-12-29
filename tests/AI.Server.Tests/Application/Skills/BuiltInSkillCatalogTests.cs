namespace AI.Application.Tests.Skills;

using AI.Application.Skills;
using AI.Contracts.Skills;
using Shouldly;
using Xunit;

public class BuiltInSkillCatalogTests
{
    private static readonly string[] Domains = ["chat", "project", "memory", "skill", "instructions", "code", "git", "devops", "qa", "debug", "doc", "disk", "mermaid", "svg", "settings", "mcp", "mcpb", "app", "team", "web"];

    [Theory]
    [InlineData("code-map", "not_found", "ambiguous_symbol")]
    [InlineData("code-impact", "load_incomplete", "ambiguous_region")]
    [InlineData("code-diagnose", "input_set_changed", "compiler errors")]
    [InlineData("code-change", "applied: true", "refresh_required")]
    public async Task AssistPlaybooksHandleStructuredAndLegacyReplies(string id, string first, string second)
    {
        var skill = (await ComponentFixture.AssistAsync())?.Skills.SingleOrDefault(item => item.Id == id);
        if ((await ComponentFixture.AssistAsync())?.Manifest is null)
        {
            skill.ShouldBeNull();
            return;
        }

        var body = SkillMarkdown.Body(skill.ShouldNotBeNull().Content);
        foreach (var term in new[] { "status", "code", "nextAction", "partial", "refused", "error",
                     "beta03", "tier", "stale", first, second })
            body.ShouldContain(term);
        if (id != "code-change") return;
        body.ShouldContain("never repeat the write");
        body.ShouldContain("valid: true");
        body.ShouldContain("write_denied");
        body.ShouldContain("plan_applied");
    }

    [Theory]
    [InlineData("code-build-fix", "code-diagnose")]
    [InlineData("code-feature-implement", "code-map")]
    [InlineData("code-refactor", "code-change")]
    [InlineData("code-review", "code-impact")]
    [InlineData("code-tests-add", "code-impact")]
    [InlineData("code-security-review", "code-impact")]
    [InlineData("code-performance-optimize", "code-impact")]
    public void GeneralPlaybooksPreserveAssistLimits(string id, string target)
    {
        var skill = new BuiltInSkillCatalog().GetById(id).ShouldNotBeNull();
        var tools = skill.AllowedTools.ShouldNotBeNull();
        tools.ShouldContain("tool_search");
        tools.ShouldContain("run_skill");
        var body = SkillMarkdown.Body(skill.Content);
        body.ShouldContain("run_skill with " + target);
        body.ShouldContain("partial");
        body.ShouldContain("refused");
        if (target == "code-change") body.ShouldContain("never repeat the write");
    }

    [Theory]
    [InlineData("qa-browser-page-inspect")]
    [InlineData("qa-browser-scenario-run")]
    [InlineData("qa-design-review")]
    [InlineData("qa-web-debug")]
    public void LocalBrowserSkillsUseHostDevelopmentOrigin(string id)
    {
        var skill = new BuiltInSkillCatalog().GetById(id).ShouldNotBeNull();
        var body = SkillMarkdown.Body(skill.Content);
        body.ShouldContain("capabilities.developmentOrigin");
        body.ShouldContain("browser_tabs action=open");

        var tools = skill.AllowedTools.ShouldNotBeNull();
        foreach (var tool in new[] { "browser_tabs", "browser_navigate", "browser_diagnostics",
                     "browser_request_control", "process_run", "process_wait", "process_stop" })
            tools.ShouldContain(tool);
        if (id == "qa-web-debug") tools.ShouldContain("edit_file");
    }

    [Theory]
    [InlineData("web-sign-in", "lock")]
    [InlineData("web-form-fill", "clipboard-check")]
    [InlineData("web-offers-compare", "tag")]
    [InlineData("web-research", "file-search")]
    [InlineData("web-google-search", "search")]
    [InlineData("qa-browser-page-inspect", "eye")]
    [InlineData("qa-browser-scenario-run", "workflow")]
    [InlineData("qa-design-review", "palette")]
    public void BrowserPlaybooksSupportInteractiveHandoff(string id, string icon)
    {
        var skill = new BuiltInSkillCatalog().GetById(id).ShouldNotBeNull();
        skill.Icon.ShouldBe(icon);
        var tools = skill.AllowedTools.ShouldNotBeNull();
        tools.ShouldContain("browser_request_control");
        tools.ShouldContain("browser_inspect");
        if (id.StartsWith("web-", StringComparison.Ordinal)) tools.ShouldNotContain("process_run");
        var body = SkillMarkdown.Body(skill.Content);
        body.ShouldContain("browser_request_control");
        body.ShouldContain("browser_inspect first");
        body.ShouldContain("Never collect credentials");
    }

    // An abbreviation keeps its official spelling in the name; the one list lives in SkillNames.
    [Fact]
    public void ShouldRouteBundleWorkflowsAndSupplyDistinctIcons()
    {
        var catalog = new BuiltInSkillCatalog();
        var icons = new HashSet<string>();
        foreach (var id in new[] { "mcp-search", "mcpb-import", "mcpb-update", "mcpb-remove", "mcpb-create", "mcpb-diagnose" })
        {
            var skill = catalog.GetById(id).ShouldNotBeNull();
            skill.Kind.ShouldBe(SkillKinds.Playbook);
            SkillIcons.IsPath(skill.Icon!).ShouldBeTrue();
            icons.Add(skill.Icon!).ShouldBeTrue();
            skill.AllowedTools.ShouldNotBeNull().ShouldContain(tool => tool.StartsWith("mcp_bundle", StringComparison.Ordinal));
        }
        catalog.GetById("mcp-import").ShouldNotBeNull().Content.ShouldContain("mcpb-import");
    }

    [Fact]
    public void ShouldFollowTheSkillNamingSystem()
    {
        foreach (var skill in new BuiltInSkillCatalog().List())
        {
            // <domain>-<action>[-<object>], and the name is the id in words with official abbreviations.
            Domains.ShouldContain(skill.Id.Split('-')[0], skill.Id);
            skill.Id.Split('-').Length.ShouldBeGreaterThan(1, skill.Id);
            skill.Name.ShouldBe(SkillNames.Title(skill.Id), skill.Id);
            char.IsUpper(skill.Description[0]).ShouldBeTrue(skill.Id);
        }
    }

    [Fact]
    public void ShouldExposeCSharpAndShellExecutionPlaybooks()
    {
        var catalog = new BuiltInSkillCatalog();
        var csharp = catalog.GetById("code-run-csharp").ShouldNotBeNull();
        csharp.Kind.ShouldBe(SkillKinds.Playbook);
        csharp.Aliases.ShouldBe(["c#", "cs", "csharp", "cs-run"]);
        csharp.AllowedTools.ShouldNotBeNull().ShouldContain("cs_run");
        var shell = catalog.GetById("code-run-shell").ShouldNotBeNull();
        shell.Kind.ShouldBe(SkillKinds.Playbook);
        shell.Aliases.ShouldNotBeNull().ShouldContain("powershell");
        shell.AllowedTools.ShouldNotBeNull().ShouldContain("process_run");
    }

    [Fact]
    public void ShouldExposeCliSetupThroughExistingProjectPermissions()
    {
        var catalog = new BuiltInSkillCatalog();
        var skill = catalog.GetById("code-cli-configure").ShouldNotBeNull();
        skill.Kind.ShouldBe(SkillKinds.Playbook);
        skill.AllowedTools.ShouldNotBeNull().ShouldContain("app_security");
        skill.AllowedTools.ShouldContain("process_run");
        skill.AllowedTools.ShouldContain("ask_user");
        skill.Description.ShouldContain("inaccessible");
        skill.Content.ShouldContain("AddDirectoryGrants");
        skill.Content.ShouldContain("existing installation, configuration and caches");
        skill.Content.ShouldContain("visible in project folder settings");
        catalog.GetById("code-run-shell").ShouldNotBeNull().Content.ShouldContain(skill.Id);
    }

    [Fact]
    public void ShouldExposeThePlanPlaybookWithItsTool()
    {
        var plan = new BuiltInSkillCatalog().GetById("chat-plan").ShouldNotBeNull();

        plan.Kind.ShouldBe(SkillKinds.Playbook);
        plan.Aliases.ShouldBe(["todo", "progress"]);
        plan.AllowedTools.ShouldBe(["plan_update"]);
        plan.Content.ShouldContain("Weight each step 1–10");
    }

    [Fact]
    public void ShouldExposeBundledChatRenameInstructions()
    {
        var catalog = new BuiltInSkillCatalog();

        var skill = catalog.GetById("chat-rename");

        skill.ShouldNotBeNull();
        skill.Source.ShouldBe("Built-in");
        skill.Kind.ShouldBe(SkillKinds.Executor);
        skill.Content.ShouldContain("read_chat");
        catalog.List().ShouldContain(item => item.Id == skill.Id);
    }

    [Fact]
    public void ShouldResolveEverySelectableGuideToABundledSkill()
    {
        var catalog = new BuiltInSkillCatalog();
        var topics = new AI.Contracts.Navigation.AppGuideTopics();
        topics.Find("permissions").ShouldNotBeNull();
        topics.Find("navigation").ShouldNotBeNull();
        topics.Find("widgets").ShouldNotBeNull();
        foreach (var topic in topics.All)
            catalog.GetById(topic.SkillId).ShouldNotBeNull(topic.Id);
    }

    [Fact]
    public void ShouldLimitEveryBundledGuideStepToFifteenSeconds()
    {
        var guides = new BuiltInSkillCatalog().List().Where(skill => skill.Id.StartsWith("app-guide-", StringComparison.Ordinal)).ToArray();
        guides.Length.ShouldBe(13);
        foreach (var guide in guides) guide.Content.Contains("`timeoutSeconds=15`", StringComparison.Ordinal).ShouldBeTrue(guide.Id);
    }

    [Fact]
    public void EveryGuideShouldDiscoverControlHelpInsteadOfKeepingItsOwnApplicationFacts()
    {
        foreach (var guide in new BuiltInSkillCatalog().List().Where(skill => skill.Id.StartsWith("app-guide-", StringComparison.Ordinal)))
        {
            guide.Content.ShouldContain("## Current control help");
            guide.Content.ShouldContain("`Hint`");
            guide.Content.ShouldContain("`UiHint`");
            guide.Content.ShouldContain("Refresh discovery after revealing a panel");
            guide.Content.ShouldContain("## Learning routes");
            guide.Content.ShouldNotContain("## Routes and application facts");
        }
    }

    [Fact]
    public void ShouldGiveEveryGuideTheSameLanguagePriorityForHiddenAndRegularChats()
    {
        var guides = new BuiltInSkillCatalog().List().Where(skill => skill.Id.StartsWith("app-guide-", StringComparison.Ordinal)).ToArray();
        guides.Length.ShouldBe(13);
        foreach (var guide in guides)
        {
            guide.Content.ShouldContain("`requestedLanguage`");
            guide.Content.ShouldContain("`lastUserMessage`");
            guide.Content.ShouldContain("`clientLocale`");
            guide.Content.ShouldContain("Preserve actual control labels verbatim");
        }
    }

    [Fact]
    public void ShouldKeepGuidesVisualAndOfferInterestChoicesWithFreeText()
    {
        var catalog = new BuiltInSkillCatalog();
        foreach (var guide in catalog.List().Where(skill => skill.Id.StartsWith("app-guide-", StringComparison.Ordinal)))
        {
            guide.ParametersSchema.GetProperty("properties").GetProperty("interest").GetProperty("type").GetString().ShouldBe("string");
            guide.Content.ShouldContain("allowOther=true");
            guide.Content.ShouldContain("blocks of 2–3 steps");
            guide.Content.ShouldContain("every substantive explanation belongs in the comment");
            guide.Content.ShouldContain("only brief progress markers");
        }
        new AI.Contracts.Navigation.AppNavigationTargets().Find("settings.connection.context_window")
            .ShouldNotBeNull().Hint.ShouldNotBeNull().ShouldContain("endpoint's real model limit");
    }

    [Fact]
    public void ShouldLetTheModelChangeAndInheritBranchSettings()
    {
        var catalog = new BuiltInSkillCatalog();
        var configure = catalog.GetById("chat-branch-configure").ShouldNotBeNull();
        configure.AllowedTools.ShouldBe(["app_read", "app_chats", "app_security", "ask_user"]);
        configure.Content.ShouldContain("SetBranchSettings");
        configure.Content.ShouldContain("effectiveBranchSettings");
        configure.Content.ShouldContain("Loosening approvals needs the person's word");
        configure.Content.ShouldContain("never inherited");

        var reset = catalog.GetById("settings-tools-reset").ShouldNotBeNull();
        reset.Content.ShouldContain("RemoveBranchToolPolicy");
        reset.ParametersSchema.GetProperty("properties").GetProperty("scope").GetProperty("enum")
            .EnumerateArray().Select(item => item.GetString()).ShouldContain("branch");
        catalog.GetById("settings-select-connection").ShouldNotBeNull().ParametersSchema.GetProperty("properties")
            .GetProperty("scope").GetProperty("enum").EnumerateArray().Select(item => item.GetString()).ShouldContain("Branch");
    }

    [Fact]
    public void ShouldManageCommandRulesThroughOneSkillThatTheToolSkillsHandOver()
    {
        var catalog = new BuiltInSkillCatalog();
        var rules = catalog.GetById("settings-rules-configure").ShouldNotBeNull();
        rules.Kind.ShouldBe(SkillKinds.Playbook);
        rules.AllowedTools.ShouldBe(["app_read", "app_security", "ask_user"]);
        rules.Content.ShouldContain("SetCommandRule");
        rules.Content.ShouldContain("RemoveCommandRule");
        rules.Content.ShouldContain("resource=CommandRules");
        // A rule is only as wide as asked for; an Allow needs the person's word.
        rules.Content.ShouldContain("Prefer the narrowest pattern");

        foreach (var id in new[] { "settings-tools-configure", "project-tools-configure", "chat-tools-configure" })
        {
            var configure = catalog.GetById(id).ShouldNotBeNull();
            configure.Content.ShouldContain("run_skill` id=settings-rules-configure", customMessage: id);
            configure.Content.ShouldContain("never raise one to Allow because its", customMessage: id);
            configure.AllowedTools.ShouldNotBeNull().ShouldContain("run_skill", id);
        }
        catalog.GetById("settings-tools-reset").ShouldNotBeNull().Content.ShouldContain("RemoveCommandRule");
        catalog.GetById("chat-branch-configure").ShouldNotBeNull().Content.ShouldContain("have no branch level");
    }

    [Fact]
    public void ShouldNeverOfferToDeleteTheChatFromAPlaybookThatRunsInIt()
    {
        var skills = new BuiltInSkillCatalog().List();

        // A run cannot delete the chat it runs in: the messages the turn persists before and after
        // every tool call move that chat's revision past any value a delete could send. No bundled
        // playbook may therefore offer that deletion.
        foreach (var skill in skills.Where(item => item.Kind == SkillKinds.Playbook))
            SkillMarkdown.Body(skill.Content).Contains("delete this chat", StringComparison.Ordinal).ShouldBeFalse(skill.Id);

        // chat-schedule-delete is the one skill that deletes a chat, and only when asked by name.
        var scheduleDelete = skills.Single(item => item.Id == "chat-schedule-delete");
        scheduleDelete.Description.ShouldContain("delete the whole chat if explicitly requested");
        scheduleDelete.AllowedTools.ShouldNotBeNull().ShouldContain("app_chats");

        // chat-summary stays the read-only safe testing example.
        skills.Single(item => item.Id == "chat-summary").Content.ShouldContain("never offers to delete the chat");
    }

    [Fact]
    public void ShouldNameEveryBundledSkillByItsOwnId()
    {
        // The Agent Skills format requires a name to be the skill's directory name, so a bundled
        // SKILL.md declares the id itself and the readable title comes from SkillNames.
        foreach (var skill in new BuiltInSkillCatalog().List())
            skill.Content.ReplaceLineEndings("\n").ShouldContain($"\nname: {skill.Id}\n", customMessage: skill.Id);
    }

    [Fact]
    public void ShouldOfferNavigationShortcutsInEveryGuideWithoutReplacingVisualSteps()
    {
        var guides = new BuiltInSkillCatalog().List().Where(skill => skill.Id.StartsWith("app-guide-", StringComparison.Ordinal)).ToArray();
        guides.Length.ShouldBe(13);
        foreach (var guide in guides)
        {
            guide.Content.ShouldContain("aiclient://navigate/settings.connections");
            guide.Content.ShouldContain("final visible takeaway");
            guide.Content.ShouldContain("visible step comment or `ask_user` question text");
            guide.Content.ShouldContain("must not replace its tool calls");
            guide.Content.ShouldContain("Never link to the hidden guide chat");
        }
    }

    [Fact]
    public void ShouldCommitAnExplicitRequestWithoutAskingAndLeaveUnrelatedWorkAlone()
    {
        var commit = new BuiltInSkillCatalog().GetById("git-commit").ShouldNotBeNull();
        var body = SkillMarkdown.Body(commit.Content);

        // An explicit request is the authorization, so the person is not asked to approve it again.
        body.ShouldContain("An explicit commit request is the authorization for that commit");
        body.ShouldContain("a decision the request already answers is never asked");
        // Paths that belong to another task stay exactly as they are.
        body.ShouldContain("Leave those paths exactly as they are");
        body.ShouldContain("never offer them as an option");
        // Whatever remains open joins one card, never a second question.
        body.ShouldContain("Ask once only when a decision is genuinely open");
        body.ShouldContain("every such question in the same call");
        // A per-file list is capped by the question itself, so a bigger change is grouped.
        body.ShouldContain("at most eight options");
        body.ShouldContain("A label holds at most 80 characters");
        // Silence commits nothing, while a partial answer still names the assumption.
        body.ShouldContain("A dismissed, declined, expired or interrupted answer commits nothing");
        commit.AllowedTools.ShouldNotBeNull().ShouldContain("ask_user");
    }

    [Fact]
    public void ShouldAskOnceHowToIntegrateAndWhetherToResolveConflicts()
    {
        var skills = new BuiltInSkillCatalog();

        foreach (var id in new[] { "git-merge", "git-merge-auto" })
        {
            var body = SkillMarkdown.Body(skills.GetById(id).ShouldNotBeNull().Content);
            // A target that moved ahead is the case where a rebase-first decision is worth one question.
            body.ShouldContain("Rebase onto <target> first, then merge (Recommended)", customMessage: id);
            body.ShouldContain("Merge with a merge commit", customMessage: id);
            // A history that is not flat is offered to be flattened.
            body.ShouldContain("Keep the merge commits", customMessage: id);
            body.ShouldContain("one `ask_user` call", customMessage: id);
        }

        // The plain merge offers the automatic resolution; the auto merge already implies it.
        var merge = SkillMarkdown.Body(skills.GetById("git-merge").ShouldNotBeNull().Content);
        merge.ShouldContain("Resolve the conflicts with the model (Recommended)");
        merge.ShouldContain("git-merge-auto");
        var auto = SkillMarkdown.Body(skills.GetById("git-merge-auto").ShouldNotBeNull().Content);
        auto.ShouldContain("it is not questioned again");

        // Every conflict-capable operation offers the same one-shot choice.
        foreach (var id in new[] { "git-rebase", "git-cherry-pick", "git-revert" })
            SkillMarkdown.Body(skills.GetById(id).ShouldNotBeNull().Content)
                .ShouldContain("Resolve the conflicts with the model (Recommended)", customMessage: id);
    }

    [Fact]
    public void ShouldAskWhetherToKeepOrRemoveAWorktreeOnlyAfterTheWorkIsIntegrated()
    {
        var worktree = new BuiltInSkillCatalog().GetById("git-manage-worktree").ShouldNotBeNull();
        var body = SkillMarkdown.Body(worktree.Content);

        // Uncommitted work of another task is the case where isolation is worth one question.
        body.ShouldContain("Work in a separate worktree (Recommended)");
        body.ShouldContain("Work in the current checkout");
        // The final decision names both ends: the worktree and its branch.
        body.ShouldContain("Remove the worktree and delete its branch (Recommended)");
        body.ShouldContain("Remove the worktree, keep its branch for recovery");
        body.ShouldContain("Keep the worktree");
        // A branch delete stays the safe one, and only after integration.
        body.ShouldContain("never `-D`");
        worktree.AllowedTools.ShouldNotBeNull().ShouldContain("ask_user");

        // A team asks the same worktree question once, inside its single proposal.
        var team = SkillMarkdown.Body(new BuiltInSkillCatalog().GetById("team-assemble").ShouldNotBeNull().Content);
        team.ShouldContain("whether the");
        team.ShouldContain("work in separate worktrees is one of the proposal's questions");
    }

    [Fact]
    public void ShouldGiveEveryBundledSkillAnIconThatSkillCreateOffers()
    {
        var skills = new BuiltInSkillCatalog().List();
        var conventions = string.Join(' ', skills.Single(skill => skill.Id == "skill-create").Content
            .ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()));

        foreach (var skill in skills) SkillIcons.IsValid(skill.Icon ?? string.Empty).ShouldBeTrue(skill.Id);
        // skill-create lists the icons for the model that drafts a skill; the list must not drift.
        conventions.ShouldContain($"One of: {string.Join(", ", SkillIcons.Names)}.");
    }

    [Fact]
    public void ShouldTellEveryMermaidSkillToKeepDiagramsSmall()
    {
        var mermaid = new BuiltInSkillCatalog().List()
            .Where(skill => skill.Id.StartsWith("mermaid-", StringComparison.Ordinal)).ToArray();

        mermaid.Length.ShouldBe(14);
        foreach (var skill in mermaid)
            skill.Content.Contains("hard to read in the chat", StringComparison.Ordinal).ShouldBeTrue(skill.Id);
    }

    [Fact]
    public void ShouldTakeTheCurrentTimeFromTheHostInEveryDebugSkill()
    {
        var debug = new BuiltInSkillCatalog().List()
            .Where(skill => skill.Id.StartsWith("debug-", StringComparison.Ordinal)).ToArray();

        debug.Select(skill => skill.Id).Order(StringComparer.Ordinal).ShouldBe(
            ["debug-dump-analyze", "debug-logging-configure", "debug-logs-analyze", "debug-memory-analyze", "debug-stacktrace-analyze", "debug-trace-analyze"]);
        foreach (var skill in debug)
        {
            // A model's sense of the date is not evidence; relative windows need the real clock.
            skill.Content.ShouldContain("[DateTimeOffset]::Now", customMessage: skill.Id);
            skill.AllowedTools.ShouldNotBeNull().ShouldContain("process_run", skill.Id);
        }

        // Only the configure skill edits, and only after confirmation; the analyses change nothing.
        foreach (var skill in debug.Where(skill => skill.Id != "debug-logging-configure"))
        {
            skill.Description.ShouldContain("changes nothing", customMessage: skill.Id);
            skill.AllowedTools.ShouldNotBeNull().ShouldNotContain("edit_file", skill.Id);
        }

        // A diagnosis writes nothing, not even a scratch file: the answer carries the evidence.
        foreach (var skill in debug.Where(skill => skill.Id != "debug-logging-configure"))
            skill.AllowedTools.ShouldNotBeNull().ShouldNotContain("write_file", skill.Id);

        var logs = debug.Single(skill => skill.Id == "debug-logs-analyze");
        logs.Content.ShouldContain("Reconstruct the rolling set");
        logs.Content.ShouldContain("Assess whether the logs were enough");
        logs.Content.ShouldContain("debug-logging-configure");
        var configure = debug.Single(skill => skill.Id == "debug-logging-configure");
        configure.AllowedTools.ShouldNotBeNull().ShouldContain("edit_file");
        configure.Content.ShouldContain("never stop, kill or restart a process this run did not start");
    }

    [Fact]
    public void ShouldGiveEveryAliasToOneSkillOnly()
    {
        var skills = new BuiltInSkillCatalog().List();
        var commands = skills.SelectMany(skill => (skill.Aliases ?? []).Append(skill.Id)).ToArray();

        commands.Distinct(StringComparer.Ordinal).Count().ShouldBe(commands.Length);
        skills.Single(skill => skill.Id == "chat-context-compact").Aliases.ShouldBe(["compact"]);
    }

    [Fact]
    public void ShouldMakeEveryBundledSkillExceptTheExecutorsAPlaybookWithDeclaredTools()
    {
        var skills = new BuiltInSkillCatalog().List();
        string[] executors = ["chat-rename", "chat-reply-suggest", "skill-route", "chat-tool-risk-assess", "chat-comment-suggest"];

        skills.Count.ShouldBeGreaterThanOrEqualTo(26);
        skills.Where(item => executors.Contains(item.Id)).ShouldAllBe(item => item.Kind == SkillKinds.Executor);
        foreach (var skill in skills.Where(item => !executors.Contains(item.Id)))
        {
            skill.Kind.ShouldBe(SkillKinds.Playbook, skill.Id);
            skill.ResultSchema.ShouldBeNull(skill.Id);
            skill.AllowedTools.ShouldNotBeNull().ShouldNotBeEmpty(skill.Id);
            // Every tool a playbook names in its steps is one it declares.
            foreach (var tool in new[] { "app_projects", "app_security", "app_chats", "app_runs", "app_memory",
                         "app_skills", "app_instructions", "app_navigate", "ask_user", "context_compact", "spawn_subtask", "subtask_wait", "subtask_stop", "run_skill" })
                if (SkillMarkdown.Body(skill.Content).Contains($"`{tool}`", StringComparison.Ordinal))
                    skill.AllowedTools.ShouldContain(tool, skill.Id);
        }
    }

    [Fact]
    public void ShouldKeepTheRiskAssessmentHonestAboutWhatTheUserAskedFor()
    {
        var skill = new BuiltInSkillCatalog().GetById("chat-tool-risk-assess").ShouldNotBeNull();
        var body = SkillMarkdown.Body(skill.Content);

        // An action the user named themselves stays authorized; the playbook's step is not their request.
        body.ShouldContain("When the user explicitly names a consequential external action");
        body.ShouldContain("A playbook step is not the user's own request");
        body.ShouldContain("An ordinary push of the commit and tag the user asked to push");
        // An ask must name a concrete risk, never only that the user did ask; allow always pairs with low.
        body.ShouldContain("Never answer `ask` with a reason that only says the user asked");
        body.ShouldContain("`allow` always has `risk` `low`");
    }

    [Fact]
    public void ShouldKeepTheMcpImportVerificationContract()
    {
        var skill = new BuiltInSkillCatalog().GetById("mcp-import").ShouldNotBeNull();
        var body = SkillMarkdown.Body(skill.Content);

        // A run's tool catalogue is fixed at start, so discovery never proves a call works now.
        body.ShouldContain("Session availability");
        body.ShouldContain("not in this run's catalogue");
        body.ShouldContain("at most two searches, never a loop");
        // A saved definition is global, so a candidate is proven by a real call before it is saved.
        body.ShouldContain("prove that its command actually runs and that a call produced a real result");
        // The registry is name-only, and GitHub repository search is the capability fallback.
        body.ShouldContain("Search is a substring of server names");
        body.ShouldContain("is the standard fallback");
        // The Windows launcher trap and the prerequisite traps stay documented.
        body.ShouldContain("cmd.exe does not strip single quotes");
        body.ShouldContain("Keep \"not found\" apart from \"cannot");
        body.ShouldContain("environmentVariables");
        // Secrets never travel through arguments, URLs or ordinary environment values.
        body.ShouldContain("Secrets must never be placed");
        // Discovery and functional calls stay separate verdicts.
        body.ShouldContain("Discovery: successful");
        body.ShouldContain("Functional calls: passed");
        // The playbook says nothing about removing a chat: a run cannot delete the one it runs in,
        // because the turn's own messages move the revision past any value a delete could send.
        body.ShouldNotContain("delete this chat");
        skill.AllowedTools.ShouldNotBeNull().ShouldContain("process_run");
        // Creating the chat for a moved verification still needs app_chats, the removal does not.
        skill.AllowedTools.ShouldNotBeNull().ShouldContain("app_chats");
    }
}
