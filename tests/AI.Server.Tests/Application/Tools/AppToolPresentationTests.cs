namespace AI.Application.Tests.Tools;

using AI.Contracts.Tools;
using AI.Contracts.Settings;
using Shouldly;
using System.Text.Json;
using Xunit;

public sealed class AppToolPresentationTests
{
    // The adapter set, codec and fallback the containers really produce.
    private readonly ToolsComposition _tools = new();

    [Theory]
    [InlineData("browser_tabs")]
    [InlineData("browser_navigate")]
    [InlineData("browser_inspect")]
    [InlineData("browser_act")]
    [InlineData("browser_read")]
    [InlineData("browser_wait")]
    [InlineData("browser_screenshot")]
    [InlineData("browser_diagnostics")]
    [InlineData("browser_viewport")]
    public void BrowserDefaultsApplyOnlyToKnownAppTools(string name)
    {
        var defaults = new ToolDefaultDecision();
        const string original = "83eee4f310786c134078204d53769a5b1bc4d90761fd3579d04d8dcf28585b80";
        AppMcpServer.MatchesPolicy(AppMcpServer.Id, name, original, "updated").ShouldBeTrue();
        AppMcpServer.MatchesPolicy(AppMcpServer.Id, name, "other", "updated").ShouldBeFalse();
        AppMcpServer.MatchesPolicy(Guid.NewGuid(), name, original, "updated").ShouldBeFalse();
        defaults.GetDecision(AppMcpServer.Id, name).ShouldBe("Allow");
        defaults.GetDecision(Guid.NewGuid(), name).ShouldBe("Ask");
        defaults.GetDecision(AppMcpServer.Id, "browser_unknown").ShouldBe("Ask");
    }

    [Fact]
    public void BrowserRowsShowActionsWithoutInputOrPageContent()
    {
        var visit = _tools.Presentations.DescribeCall("mcp_app__browser_navigate",
            """{"text":"https://example.org/private?q=secret"}""");
        visit.Title.ShouldBe("Visit page");
        visit.Detail.ShouldBe("example.org");
        var fill = _tools.Presentations.DescribeCall("mcp_app__browser_act", """{"action":"fill","text":"secret"}""");
        fill.Title.ShouldBe("Fill field");
        fill.Detail.ShouldBeNull();
        fill.Safety.ShouldBe(ToolSafety.Mutating);
        _tools.Presentations.DescribeCall("mcp_app__browser_read", null).Safety.ShouldBe(ToolSafety.ReadOnly);
        _tools.Presentations.DescribeResult("mcp_app__browser_read", null, Structured("""{"data":"secret"}"""))
            .Summary.ShouldBe("Completed");
    }

    [Fact]
    public void ShouldDescribeSingleLaunchAndPartialCollectionWithoutClaimingCompletion()
    {
        _tools.Presentations.DescribeCall("mcp_app__spawn_subtask", """{"task":"Inspect the contract"}""")
            .Detail.ShouldBe("Inspect the contract");
        var launch = _tools.Presentations.DescribeResult("mcp_app__spawn_subtask", null,
            Structured("""{"taskId":"abcdefgh1234","task":"Inspect","status":"queued"}"""));
        launch.Summary.ShouldBe("1 subtask running");
        launch.Facts.ShouldContain(fact => fact.Label == "abcdefgh" && fact.Value == "queued");
        var partial = _tools.Presentations.DescribeResult("mcp_app__subtask_wait", null,
            Structured("""
                {"tasks":[{"taskId":"abcdefgh1234","status":"running","activity":"thinking"},
                {"taskId":"ijklmnop1234","status":"completed","result":{"answer":"Verified","checks":[{"status":"Passed"}],"unresolved":[]}}]}
                """));
        partial.Summary.ShouldBe("1 subtask running");
        partial.Facts.ShouldContain(fact => fact.Value == "thinking");
        partial.Facts.ShouldContain(fact => fact.Value.Contains("1 check passed", StringComparison.Ordinal));
        _tools.Presentations.DescribeCall("mcp_app__subtask_wait", """{"taskIds":["abcdefgh1234"]}""")
            .Safety.ShouldBe(ToolSafety.ReadOnly);
    }

    [Fact]
    public void ShouldDistinguishCancelledWorkFromSuccess()
    {
        var cancelled = _tools.Presentations.DescribeResult("mcp_app__subtask_stop", null,
            Structured("""{"tasks":[{"taskId":"abcdefgh1234","status":"cancelled","result":{"completed":false,"error":"Cancelled"}}]}"""));
        cancelled.Summary.ShouldBe("1 subtask cancelled");
        cancelled.Severity.ShouldBe(ToolResultSeverity.Warning);
        _tools.Presentations.DescribeCall("mcp_app__subtask_stop", """{"taskIds":["abcdefgh1234"]}""")
            .Safety.ShouldBe(ToolSafety.Mutating);
    }

    [Fact]
    public void ShouldNameTheResourceBeingRead()
    {
        var call = _tools.Presentations.DescribeCall("mcp_app__app_read",
            """{"resource":"Messages","chatId":"0199c0de-0000-7000-8000-000000000001"}""");

        call.Title.ShouldBe("Read messages");
        call.Detail.ShouldBe("chat 0199c0de");
        call.Safety.ShouldBe(ToolSafety.ReadOnly);
    }

    [Fact]
    public void ShouldSummariseHowMuchOfAPageCameBack()
    {
        var result = _tools.Presentations.DescribeResult("mcp_app__app_read", """{"resource":"Chats"}""",
            Structured("""{"resource":"Chats","items":[],"nextCursor":"2","truncated":false,"returned":2,"total":9,"error":null}"""));

        result.Summary.ShouldBe("2 of 9 items");
        result.Severity.ShouldBe(ToolResultSeverity.Ok);
        result.Facts.ShouldContain(fact => fact.Label == "Next cursor" && fact.Value == "2");
    }

    [Fact]
    public void ShouldWarnWhenAPageEndedOnItsCharacterBudget()
    {
        var result = _tools.Presentations.DescribeResult("mcp_app__app_read", null,
            Structured("""{"resource":"Messages","items":[],"nextCursor":"1","truncated":true,"returned":1,"total":4,"error":null}"""));

        result.Severity.ShouldBe(ToolResultSeverity.Warning);
    }

    [Fact]
    public void ShouldDescribeAChangeByWhatItDid()
    {
        var result = _tools.Presentations.DescribeResult("mcp_app__app_chats", """{"operation":"Create"}""",
            Structured("""
                {"operation":"Create","applied":true,"dryRun":false,"effect":"Created chat 'Notes'.",
                 "projectId":"0199c0de-0000-7000-8000-000000000002","chatId":null,"branchId":null,"messageId":null,
                 "revision":1,"status":null,"current":null,"replayed":false,"error":null}
                """));

        result.Summary.ShouldBe("Created chat 'Notes'.");
        result.Severity.ShouldBe(ToolResultSeverity.Ok);
        result.Facts.ShouldContain(fact => fact.Label == "Revision" && fact.Value == "1");
    }

    [Fact]
    public void ShouldTreatAConflictAsSomethingToNoticeRatherThanAFailure()
    {
        var result = _tools.Presentations.DescribeResult("mcp_app__app_chats", """{"operation":"Rename"}""",
            Structured("""
                {"operation":"Rename","applied":false,"dryRun":false,"effect":"Nothing was changed.",
                 "projectId":null,"chatId":null,"branchId":null,"messageId":null,"revision":7,"status":"Conflict",
                 "current":null,"replayed":false,"error":"The revision does not match the stored one."}
                """, isError: true));

        result.Severity.ShouldBe(ToolResultSeverity.Warning);
        result.Facts.ShouldContain(fact => fact.Label == "Status" && fact.Value == "Conflict");
    }

    [Theory]
    [InlineData("app_runs", "SendQueuedNow")]
    [InlineData("app_runs", "Discard")]
    [InlineData("app_runs", "ClearAll")]
    [InlineData("app_resources", "DeleteReview")]
    [InlineData("app_resources", "DeleteHistoryCheckpoint")]
    [InlineData("app_resources", "UndoWorkspace")]
    public void ShouldMarkInterruptionsAndResourceRemovalAsDestructive(string name, string operation)
    {
        var tool = "mcp_app__" + name;
        var args = JsonSerializer.Serialize(new { operation });
        _tools.Presentations.DescribeCall(tool, args).Safety.ShouldBe(ToolSafety.Destructive);
        var result = _tools.Presentations.DescribeResult(tool, args,
            Structured("""{"applied":true,"effect":"Operation finished."}"""));
        result.Summary.ShouldBe("Operation finished.");
    }

    [Fact]
    public void ShouldMarkARunAsMutatingRatherThanDestructive()
    {
        _tools.Presentations.DescribeCall("mcp_app__app_runs", """{"operation":"Submit","content":"Go"}""")
            .Safety.ShouldBe(ToolSafety.Mutating);
        _tools.Presentations.DescribeCall("mcp_app__app_security", """{"operation":"SetProjectSecurity"}""")
            .Safety.ShouldBe(ToolSafety.Destructive);
    }

    [Fact]
    public void ShouldShowSkillTargetAndOutcome()
    {
        var call = _tools.Presentations.DescribeCall("mcp_app__run_skill",
            """{"skillId":"chat-rename","parameters":{"chat_id":"current","mode":"requested"}}""");
        call.Title.ShouldBe("Run skill");
        call.Detail.ShouldBe("chat-rename");
        call.Safety.ShouldBe(ToolSafety.Mutating);

        var result = _tools.Presentations.DescribeResult("mcp_app__run_skill", null,
            Structured("""{"status":"Completed","message":"Renamed chat to 'Dependency injection'.","chatId":"0199c0de-0000-7000-8000-000000000001"}"""));
        result.Summary.ShouldBe("Renamed chat to 'Dependency injection'.");
        result.Severity.ShouldBe(ToolResultSeverity.Ok);

        var proposal = _tools.Presentations.DescribeResult("mcp_app__run_skill", null,
            Structured("""{"status":"Completed","message":"Skill returned a result.","output":{"name":"C# assistant"}}"""));
        proposal.Body.ShouldNotBeNull().ShouldContain("C# assistant");
    }

    [Fact]
    public void ShouldNotClaimAThirdPartyToolThatSharesAName()
    {
        // Tool names are unique only within a server, so the prefix is what decides ownership.
        _tools.Presentations.DescribeCall("mcp_other__app_read", """{"resource":"Projects"}""")
            .Title.ShouldBe("App read");
    }

    [Fact]
    public void ShouldSummariseDelegatedWorkAndKeepItsTranscriptOutOfTheSummary()
    {
        var structured = JsonElement.Parse("""
            {"results":[
              {"task":"count the files","answer":"There are 12.","connection":"Cheap","messages":3,"toolCalls":2,"filesChanged":0,"completed":true,"error":null,
               "checks":[{"name":"count","status":"Passed"}],"unresolved":[]},
              {"task":"break","answer":"","connection":"Cheap","messages":1,"toolCalls":0,"filesChanged":0,"completed":false,"error":"The endpoint refused."}],
             "error":null}
            """);
        var meta = JsonElement.Parse("""
            {"transcript":[{"task":"count the files","role":"assistant","content":"Looking.","toolName":"mcp_built_in__list_directory"}]}
            """);
        var result = new ToolCallResult([new ToolContent(ToolContentKind.Text, structured.GetRawText(), null, null, null)],
            structured, meta, false, structured.GetRawText());

        var presentation = _tools.Presentations.DescribeResult("mcp_app__spawn_subtask", """{"tasks":["count the files"]}""", result);

        presentation.Summary.ShouldBe("1 of 2 subtasks failed");
        presentation.Severity.ShouldBe(ToolResultSeverity.Warning);
        // A label is a label: the task prompts live in the arguments, not in the definition list.
        // The connection is part of the record: it says what the work was worth.
        presentation.Facts.ShouldContain(fact => fact.Label == "Subtask 1" && fact.Value.Contains("Cheap · 2 tool calls"));
        presentation.Facts.ShouldContain(fact => fact.Label == "Subtask 1" && fact.Value.Contains("1 check passed"));
        presentation.Facts.ShouldAllBe(fact => fact.Label.Length <= 12);
        // The transcript is what the expandable body is for; the collapsed row never carries it.
        presentation.Body.ShouldNotBeNull().ShouldContain("list_directory");
        presentation.Summary.ShouldNotContain("Looking");
    }

    [Fact]
    public void ShouldKeepASubtaskTranscriptThroughStorageAndOutOfTheModelProjection()
    {
        var structured = JsonElement.Parse("""
            {"results":[{"task":"count","answer":"12","connection":"Test","messages":2,"toolCalls":1,"filesChanged":0,"completed":true,"error":null}],"error":null}
            """);
        var meta = JsonElement.Parse("""
            {"transcript":[{"task":"count","role":"assistant","content":"secret reasoning","toolName":null}]}
            """);
        var live = new ToolCallResult([new ToolContent(ToolContentKind.Text, structured.GetRawText(), null, null, null)],
            structured, meta, false, _tools.ModelProjector.Project(
                [new ToolContent(ToolContentKind.Text, structured.GetRawText(), null, null, null)], structured, false));

        // History is what the card is rendered from, so the transcript has to survive the round trip
        // — and the model projection has to be re-derived without it on the way back.
        var restored = _tools.Codec.Read(_tools.Codec.Write(live));

        restored.ModelContent.ShouldNotContain("secret reasoning");
        _tools.Presentations.DescribeResult("mcp_app__spawn_subtask", """{"tasks":["count"]}""", restored)
            .Body.ShouldNotBeNull().ShouldContain("secret reasoning");
    }

    [Fact]
    public void ShouldDescribeADelegationByItsFirstTask()
    {
        var call = _tools.Presentations.DescribeCall("mcp_app__spawn_subtask",
            """{"tasks":[{"task":"read the changelog"},{"task":"summarise it"}]}""");

        call.Title.ShouldBe("Delegate 2 subtasks");
        call.Detail.ShouldBe("read the changelog");

        // History written before tasks carried their own connection still describes itself.
        _tools.Presentations.DescribeCall("mcp_app__spawn_subtask", """{"tasks":["older shape"]}""")
            .Detail.ShouldBe("older shape");
    }

    [Fact]
    public void ShouldShowGitPickerValuesInTheAnswerSummary()
    {
        var result = Structured("""
            {"answers":[{"id":"branch","selected":[],"other":null,"values":["refs/heads/main","refs/heads/topic"]}],
             "outcome":"answered","guidance":"Proceed on these answers."}
            """);
        var presentation = _tools.Presentations.DescribeResult("mcp_app__ask_user",
            """{"questions":[{"id":"branch","label":"Branches","text":"Choose branches"}]}""", result);
        presentation.Summary.ShouldBe("Branches: refs/heads/main, refs/heads/topic");
        presentation.Severity.ShouldBe(ToolResultSeverity.Ok);
    }

    [Fact]
    public void ShouldKeepEveryAskedQuestionReadableAfterThePromptCloses()
    {
        var result = Structured("""
            {"answers":[{"id":"install","selected":["Portable binary"],"other":null}],
             "outcome":"answered","guidance":"Proceed on these answers."}
            """);
        var presentation = _tools.Presentations.DescribeResult("mcp_app__ask_user", """
            {"questions":[
                {"id":"install","label":"Install","text":"How should the server be installed?"},
                {"id":"location","label":"Location","text":"Where should its files go?"}]}
            """, result);

        presentation.Facts.ShouldContain(fact => fact.Label == "How should the server be installed?"
            && fact.Value == "Portable binary");
        presentation.Facts.ShouldContain(fact => fact.Label == "Where should its files go?"
            && fact.Value == "No answer");
        presentation.Body.ShouldBeNull();
    }

    [Fact]
    public void ShouldReadThePersonsAnswerForTheirReplyCard()
    {
        var answer = AskUserAnswers.TryRead("""
            {"questions":[
                {"id":"install","label":"Install","text":"How should the server be installed?"},
                {"id":"location","label":"Location","text":"Where should its files go?"},
                {"id":"tests","label":"Tests","text":"Run the tests?"}]}
            """, """
            {"isError":false,"structuredContent":{"outcome":"answered","answers":[
                {"id":"install","selected":["Portable binary"]},
                {"id":"location","selected":[],"paths":["D:\\MCP"]}]}}
            """).ShouldNotBeNull();

        answer.Outcome.ShouldBe("answered");
        answer.Answers.ShouldBe([
            new AskUserAnswerItem("Install", "How should the server be installed?", "Portable binary", false),
            new AskUserAnswerItem("Location", "Where should its files go?", "D:\\MCP", true),
            new AskUserAnswerItem("Tests", "Run the tests?", "", false)]);
    }

    [Fact]
    public void ShouldNotRepeatAnOptionValueItsLabelAlreadySays()
    {
        var answer = AskUserAnswers.TryRead("""
            {"questions":[{"id":"version","text":"Which version?"},{"id":"date","text":"When?"}]}
            """, """
            {"isError":false,"structuredContent":{"outcome":"answered","answers":[
                {"id":"version","selected":["v0.0.29-rc (Recommended)"],"values":["v0.0.29-rc"]},
                {"id":"date","selected":["Tomorrow"],"values":["2026-10-16"]}]}}
            """).ShouldNotBeNull();

        answer.Answers.Select(item => item.Answer).ShouldBe(["v0.0.29-rc (Recommended)", "Tomorrow, 2026-10-16"]);
    }

    [Theory]
    [InlineData("interrupted")]
    [InlineData("invalid")]
    public void ShouldShowNoReplyForAQuestionNobodySaw(string outcome)
    {
        AskUserAnswers.TryRead("""{"questions":[{"id":"a","text":"Which?"}]}""",
            $$$"""{"isError":false,"structuredContent":{"outcome":"{{{outcome}}}","answers":[]}}""").ShouldBeNull();
    }

    private static ToolCallResult Structured(string json, bool isError = false)
    {
        var content = JsonElement.Parse(json);
        return new ToolCallResult([new ToolContent(ToolContentKind.Text, content.GetRawText(), null, null, null)],
            content, null, isError, content.GetRawText());
    }
}
