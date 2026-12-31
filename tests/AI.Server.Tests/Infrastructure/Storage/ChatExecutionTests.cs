namespace AI.Infrastructure.Tests.Storage;

using AI.Application.Chat;
using Application.Chats;
using AI.Application.Projects;
using Application.Runs;
using AI.Application.Settings;
using AI.Contracts.Chat;
using AI.FileSystem;
using Contracts.Chats;
using AI.Contracts.Projects;
using Contracts.Runs;
using AI.Contracts.Settings;
using Projects;
using Settings;
using AI.Infrastructure.Storage;
using AI.Infrastructure.Chat;
using AI.Infrastructure.Tools;
using Moq;
using Shouldly;
using Xunit;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AI.Application.Tools;
using AI.Application.Workspace;
using AI.Contracts.Tools;
using AI.Contracts.Workspace;
using AI.Infrastructure.Workspace;
using AI.Server.Hosting;
using System.Text.Json;
using System.Text.Json.Nodes;
using AI.Mcp.BuiltIn;
using AI.Mcp.BuiltIn.Triggers;
using Json.Schema;

[Trait("Category", "Integration")]
public sealed partial class ChatExecutionTests
{
    [Fact]
    public async Task RegisteredExtensionKindRunsThroughDispatcherAndAgent()
    {
        await using var fixture = await Fixture.CreateAsync();
        var kind = ExtensionChatKindPolicy.KindValue;
        var chat = await fixture.Chats.CreateAsync(fixture.ProjectId,
            new CreateChatRequest("Extension", Kind: kind.Value,
                KindState: JsonSerializer.SerializeToElement(new { marker = 42 }), KindStateVersion: 3),
            CancellationToken.None);

        await fixture.Dispatcher.SubmitAsync(fixture.ProjectId, chat.Id,
            new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Hello from extension"),
            CancellationToken.None);
        var call = await fixture.NextCallAsync();
        var messages = call.Request.ContextMessages.ShouldNotBeNull();
        messages[0].Role.ShouldBe("system");
        messages.Count(message => message.Role == "system").ShouldBe(1);
        messages.ShouldContain(message => message.Content == "Hello from extension");
        call.Answer.SetResult("Extension reply");
        await fixture.WaitAsync(run => run.ChatId == chat.Id && run.Status == ChatRunStatus.Completed);

        var completed = await fixture.Chats.GetAsync(fixture.ProjectId, chat.Id, CancellationToken.None);
        completed.ShouldNotBeNull().Kind.ShouldBe(kind.Value);
        completed.Messages[^1].Content.ShouldBe("Extension reply");

        await fixture.RestartAsync();
        (await fixture.Chats.GetAsync(fixture.ProjectId, chat.Id, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task UpdateMaintenanceWaitsForActiveRunAndBlocksNewSubmissionsUntilReleased()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "First"));
        var first = await fixture.NextCallAsync();
        fixture.Dispatcher.TryEnterUpdateMaintenance().ShouldBeFalse();
        first.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!fixture.Dispatcher.TryEnterUpdateMaintenance()) await Task.Delay(10, timeout.Token);
        await Should.ThrowAsync<InvalidOperationException>(() => fixture.SubmitAsync(
            new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Blocked")));
        fixture.Dispatcher.LeaveUpdateMaintenance();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Second"));
        (await fixture.NextCallAsync()).Answer.SetResult("Done again");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ChatConnectsExternalServersWhileRespectingGlobalAndProjectRestrictions()
    {
        await using var fixture = await Fixture.CreateAsync();
        var allowed = Guid.NewGuid();
        var disabled = Guid.NewGuid();
        var denied = Guid.NewGuid();
        var projectDisabled = Guid.NewGuid();
        await fixture.SetExternalServersAsync(allowed, disabled, denied, projectDisabled);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run C# scripts"));
        var call = await fixture.NextCallAsync();
        fixture.Tools.Servers.ShouldContain(allowed);
        fixture.Tools.Servers.ShouldNotContain(disabled);
        fixture.Tools.Servers.ShouldNotContain(denied);
        fixture.Tools.Servers.ShouldNotContain(projectDisabled);
        call.Answer.SetResult("Connected");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ACancellationThatIsNotAStopShouldFailTheRunInsteadOfPausingIt()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OpenFailure = new TaskCanceledException("A server start timed out.");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Hello"));

        var failed = await fixture.WaitAsync(run => run.Status is ChatRunStatus.Failed or ChatRunStatus.Paused);
        failed.Status.ShouldBe(ChatRunStatus.Failed);
        failed.Error.ShouldNotBeNull().ShouldContain("cancelled by something other than Stop");
    }

    [Fact]
    public async Task ServersThatCouldNotStartShouldBeNamedToTheModel()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.Failures = [new ToolServerFailure(Guid.NewGuid(), "Slow server", "It did not start within 45 seconds.")];
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Hello"));

        var call = await fixture.NextCallAsync();
        call.Request.ContextMessages.ShouldNotBeNull().ShouldContain(message =>
            message.ForModel.Contains("Slow server (It did not start within 45 seconds.)", StringComparison.Ordinal));
        call.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task DirectoryGrantAddedDuringRunReopensToolSessionBeforeNextModelStep()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Read another project"));

        var first = await fixture.NextCallAsync();
        fixture.Tools.OpenCount.ShouldBe(1);
        await fixture.AddGrantAsync(@"C:\Projects\DevTeam\dotnet-matrix");
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");

        var next = await fixture.NextCallAsync();
        fixture.Tools.OpenCount.ShouldBe(2);
        fixture.Tools.Grants.ShouldHaveSingleItem().Root.ShouldBe(@"C:\Projects\DevTeam\dotnet-matrix");
        next.ToolCalls = [new ChatToolCall("call-2", "mcp_built_in__process_run_sandboxed", "{}")];
        next.Answer.SetResult("");
        (await fixture.NextCallAsync()).Answer.SetResult("Read complete");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        fixture.Tools.CallCount.ShouldBe(2);
    }

    [Fact]
    public async Task DirectoryGrantBatchReopensToolSessionOnceWithAllDirectories()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Configure CLI folders"));
        var first = await fixture.NextCallAsync();
        fixture.Tools.OpenCount.ShouldBe(1);
        await fixture.AddGrantsAsync(
            [new(Guid.NewGuid(), "config", @"C:\CLI\config", true, ["read"]),
             new(Guid.NewGuid(), "cache", @"C:\CLI\cache", true, ["read", "write"])]);
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");

        var next = await fixture.NextCallAsync();
        fixture.Tools.OpenCount.ShouldBe(2);
        fixture.Tools.Grants.Select(grant => grant.Root).ShouldBe([@"C:\CLI\config", @"C:\CLI\cache"], ignoreOrder: true);
        next.Answer.SetResult("Configured");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task AnswerShouldStartADraftOfTheReplyWhenSuggestionsAreOn()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(SuggestReplies: true));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Fix the empty list case"));
        (await fixture.NextCallAsync()).Answer.SetResult("Fixed it. Shall I add tests?");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var draft = await fixture.NextCallAsync();
        draft.Request.Tools.ShouldBeNull();
        draft.Request.ContextMessages![^1].Content.ShouldContain("Shall I add tests?");
        draft.Answer.SetResult("Yes, add them and run them.");
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var head = chat!.Branches!.Single(branch => branch.Id == fixture.ChatId).HeadMessageId!.Value;
        var suggestion = await fixture.ReplySuggestions.GetAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, head,
            false, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        suggestion.ShouldNotBeNull().Text.ShouldBe("Yes, add them and run them.");
    }

    [Fact]
    public async Task RoutedPlaybookShouldBeLoadedBeforeTheModelsFirstStep()
    {
        await using var fixture = await Fixture.CreateAsync();
        // Routing is for windows large enough to hold a playbook; a compact one does without it.
        await fixture.SetConnectionLimitsAsync(131_072, 4_096);
        fixture.Tools.OfferRunSkill = true;
        fixture.Completion.RouteAnswer = "{\"skills\":[\"chat-summary\"],\"tools\":[]}";
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "What did we decide?"));

        var first = await fixture.NextCallAsync();
        // The model's first request already holds the loaded playbook and says to follow it.
        var context = first.Request.ContextMessages!;
        context.ShouldContain(message => message.Role == "assistant"
            && message.ToolCalls!.Single().Name == "mcp_app__run_skill");
        // The playbook is the last of the conversation, with this step's guidance attached to it.
        context[^1].Role.ShouldBe("tool");
        context[^1].ForModel.ShouldContain("Summarize the chat");
        context[^1].ForModel.ShouldContain(ModelInstructionComposer.TrailingOpen);
        context[^1].ForModel.ShouldContain(
            "Skill routing: the application loaded the skill chat-summary", Case.Sensitive);
        fixture.Tools.SkillRuns.ShouldHaveSingleItem().ShouldContain("\"skillId\":\"chat-summary\"");
        first.Answer.SetResult("We decided to ship on Friday.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        // The load is part of the transcript, so the skill shows and a later turn sees it.
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.ShouldContain(message => message.Role == "Tool");
        chat.Messages[^1].Content.ShouldBe("We decided to ship on Friday.");
    }

    [Fact]
    public async Task ACompactWindowShouldNeitherRouteNorLoadAPlaybook()
    {
        // A local model at 8K was handed a wrongly routed playbook, which filled its window and left
        // it run_skill alone. In a compact window the model starts from the request itself.
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetConnectionLimitsAsync(8_192, 1_024);
        fixture.Tools.OfferRunSkill = true;
        fixture.Completion.RouteAnswer = "{\"skills\":[\"chat-summary\"],\"tools\":[]}";
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "What did we decide?"));

        var first = await fixture.NextCallAsync();
        var context = first.Request.ContextMessages!;
        context.ShouldNotContain(message => message.ToolCalls != null && message.ToolCalls.Any(call => call.Name == "mcp_app__run_skill"));
        context.ShouldNotContain(message => message.ForModel.Contains("Skill routing:", StringComparison.Ordinal));
        fixture.Tools.SkillRuns.ShouldBeEmpty();
        // No skill tools either: a small model called run_skill for whatever came to mind.
        first.Request.Tools!.ShouldNotContain(tool => tool.Name == "mcp_app__run_skill");
        first.Answer.SetResult("We decided to ship on Friday.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ACompactWindowShouldOfferRunSkillWhenThePersonInvokesASkill()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetConnectionLimitsAsync(8_192, 1_024);
        fixture.Tools.OfferRunSkill = true;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "What did we decide?",
            Resources: [new AI.Contracts.Resources.ChatResource(Guid.NewGuid(), AI.Contracts.Resources.ChatResourceKind.Skill, "chat-summary", "Chat summary")]));

        var first = await fixture.NextCallAsync();
        first.Request.Tools!.ShouldContain(tool => tool.Name == "mcp_app__run_skill");
        first.Request.ContextMessages!.ShouldContain(message =>
            message.ForModel.Contains(AI.Application.Resources.ResourceModelProjection.InvokedSkillLead, StringComparison.Ordinal));
        first.Answer.SetResult("We decided to ship on Friday.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task UnfinishedPlanShouldBeShownToTheModelInTheNextTurn()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        fixture.Tools.OfferPlan = true;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Fix the parser"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_app__plan_update", "{}")];
        first.Answer.SetResult("");

        // The page gets the plan with the result, though the result's body stays behind.
        var published = await fixture.WaitAsync(run => run.MessageDelta?.Appends.Any(append => append.Message.ToolCallId == "call-1") == true);
        var result = published.MessageDelta!.Appends.Single(append => append.Message.ToolCallId == "call-1").Message;
        result.ContentOmitted.ShouldBeTrue();
        result.Plan.ShouldNotBeNull().Steps.Count.ShouldBe(2);
        (await fixture.NextCallAsync()).Answer.SetResult("Studying it.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Go on"));
        var next = await fixture.NextCallAsync();

        var reminder = next.Request.ContextMessages![^1].ForModel;
        reminder.ShouldContain("Current plan \"Fix\", 16% done (mcp_app__plan_update):", Case.Sensitive);
        reminder.ShouldContain("1. [InProgress] Study (weight 2, 40%)", Case.Sensitive);
        reminder.ShouldContain("2. [Pending] Build (weight 3)", Case.Sensitive);
        next.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task AnswerOverUncheckedCriteriaShouldBeAskedForOnceThenStand()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        fixture.Tools.OfferPlan = true;
        fixture.Tools.PlanCriteria = true;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Fix the parser"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_app__plan_update", "{}")];
        first.Answer.SetResult("");
        (await fixture.NextCallAsync()).Answer.SetResult("Studying it.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Go on"));
        // Every step is finished, so the unchecked criterion is asked about before an answer is
        // written rather than by dropping one: the turn costs no answer thrown away.
        var reminded = await fixture.NextCallAsync();
        reminded.Request.ContextMessages![^1].ForModel.ShouldContain("1. [Unverified] The parser tests pass", Case.Sensitive);
        reminded.Request.ContextMessages![^1].ForModel.ShouldContain(
            "Before you answer: these criteria of the plan are still Unverified: 1. The parser tests pass.", Case.Sensitive);
        reminded.Answer.SetResult("Done; the parser tests were not run, so that is not verified.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages[^1].Content.ShouldBe("Done; the parser tests were not run, so that is not verified.");
    }

    [Fact]
    public async Task ToolMessagesShouldBePublishedAsAContiguousChatDelta()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");

        var published = await fixture.WaitAsync(run => run.MessageDelta?.Appends.Any(append => append.Message.ToolCallId == "call-1") == true);
        var appends = published.MessageDelta!.Appends;
        // The question leads the tail as well: without it the open chat had to load the transcript.
        appends[0].Message.Content.ShouldBe("Run command");
        appends.Zip(appends.Skip(1)).ShouldAllBe(pair => pair.First.Revision == pair.Second.BaseRevision);
        appends[^2].Revision.ShouldBe(appends[^1].BaseRevision);
        appends[^2].Message.ToolCalls.ShouldHaveSingleItem().Name.ShouldBe("mcp_built_in__process_run_sandboxed");
        appends[^1].Message.ToolCallId.ShouldBe("call-1");
        // The output itself is loaded when the step is opened, as from the transcript.
        appends[^1].Message.ContentOmitted.ShouldBeTrue();
        appends[^1].Message.Content.ShouldBeEmpty();
        published.ChatRevision.ShouldBe(appends[^1].Revision);

        (await fixture.NextCallAsync()).Answer.SetResult("Done");
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        // So does the answer, which ends the turn.
        var last = completed.MessageDelta!.Appends[^1];
        last.Message.Content.ShouldBe("Done");
        completed.ChatRevision.ShouldBe(last.Revision);
    }

    [Fact]
    public async Task RunShouldPublishHowTheContextWindowIsFilledIncludingTheAnswer()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Hello"));

        var call = await fixture.NextCallAsync();
        var measured = await fixture.WaitAsync(run => run.Context is not null);
        var request = measured.Context!;
        request.ContextWindowTokens.ShouldBeGreaterThan(0);
        request.InstructionTokens.ShouldBeGreaterThan(0);
        request.HistoryTokens.ShouldBeGreaterThan(0);
        request.ReservedOutputTokens.ShouldBeGreaterThan(0);
        request.OverheadTokens.ShouldBeGreaterThan(0);

        call.Answer.SetResult(TextOfTokens(2_000));
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        completed.Context.ShouldNotBeNull().HistoryTokens.ShouldBeGreaterThanOrEqualTo(request.HistoryTokens + 1_000);
    }

    [Fact]
    public async Task StepInFlightShouldBeLiveAndHandOverToItsPreambleInOnePublication()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        var call = await fixture.StreamPreludeAsync(
            new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"), "Checking the setup");

        var drafting = await fixture.WaitAsync(run => run.DraftContent == "Checking the setup");
        drafting.StreamingContent.ShouldBeEmpty();

        call.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        call.Answer.SetResult("");
        var landed = await fixture.WaitAsync(run => run.MessageDelta?.Appends
            .Any(append => append.Message.Content == "Checking the setup") == true);
        landed.DraftContent.ShouldBeNull();

        (await fixture.NextCallAsync()).Answer.SetResult("Done");
        (await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed)).DraftContent.ShouldBeNull();
    }

    [Fact]
    public async Task StartedToolCallShouldMarkTheDraftUntilItsPreambleLands()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        fixture.Completion.NextToolCallStart = "mcp_built_in__process_run_sandboxed";
        var call = await fixture.StreamPreludeAsync(
            new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"), "Creating the project and running it:");

        var starting = await fixture.WaitAsync(run => run.DraftToolCall is not null);
        starting.DraftToolCall.ShouldBe("mcp_built_in__process_run_sandboxed");
        starting.DraftContent.ShouldBe("Creating the project and running it:");

        call.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        call.Answer.SetResult("");
        var landed = await fixture.WaitAsync(run => run.MessageDelta?.Appends
            .Any(append => append.Message.Content == "Creating the project and running it:") == true);
        landed.DraftToolCall.ShouldBeNull();

        (await fixture.NextCallAsync()).Answer.SetResult("Done");
        (await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed)).DraftToolCall.ShouldBeNull();
    }

    [Fact]
    public async Task TextWithoutAToolCallAfterToolsShouldBeTheFinalAnswer()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Change a file"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        var last = await fixture.NextCallAsync();
        last.Request.Tools!.ShouldNotContain(tool => tool.Name.EndsWith("finish_run", StringComparison.Ordinal));
        last.Answer.SetResult("Done and verified.");

        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Where(message => message.Role == "Assistant" && message.ToolCalls is null)
            .ShouldHaveSingleItem().Content.ShouldBe("Done and verified.");
    }

    [Fact]
    public async Task TextBeforeMoreWorkShouldBePublishedAsThatWorksPreamble()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Analyze and save"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("## Report\n\n3 files. Saving it.");
        (await fixture.NextCallAsync()).Answer.SetResult("Saved.");

        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.ShouldContain(message => message.Role == "Assistant" && message.ToolCalls != null
            && message.Content == "## Report\n\n3 files. Saving it.");
        chat.Messages[^1].Content.ShouldBe("Saved.");
    }

    [Fact]
    public async Task AsideOnAnIdleBranchShouldBeRecordedWithoutStartingATurn()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Hello"));
        (await fixture.NextCallAsync()).Answer.SetResult("Hi");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var aside = Guid.NewGuid();
        var snapshot = await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), aside,
            "The logs are in /var/log/app", ChatSubmitMode.Aside));

        snapshot.Queue.ShouldBeEmpty();
        snapshot.Status.ShouldBe(ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var message = chat!.Messages[^1];
        message.Id.ShouldBe(aside);
        message.Delivery.ShouldBe(MessageDelivery.Aside);
        message.ParentId.ShouldBe(chat.Messages[^2].Id);
        chat.Branches!.Single(branch => branch.Id == fixture.ChatId).HeadMessageId.ShouldBe(aside);
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();

        // The next turn reads it as an aside, ahead of its own question.
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Why does it crash?"));
        var next = await fixture.NextCallAsync();
        next.Request.ContextMessages!.ShouldContain(item => item.MessageId == aside
            && item.ForModel.StartsWith("[aside:", StringComparison.Ordinal)
            && item.ForModel.EndsWith("The logs are in /var/log/app", StringComparison.Ordinal));
        next.Answer.SetResult("Because of the logs");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task AsideDuringARunShouldJoinTheTurnAfterTheToolResults()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run the tests"));
        var first = await fixture.NextCallAsync();

        var aside = Guid.NewGuid();
        var queued = await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), aside,
            "They are in tests/Integration", ChatSubmitMode.Aside));
        queued.Queue.ShouldContain(item => item.Id == aside && item.IsAside);
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");

        var second = await fixture.NextCallAsync();
        var context = second.Request.ContextMessages!;
        var index = context.ToList().FindIndex(item => item.MessageId == aside);
        index.ShouldBeGreaterThan(0);
        context[index - 1].ToolCallId.ShouldBe("call-1");
        // The step's guidance is attached to the last message, so only the start is the aside's own.
        context[index].ForModel.ShouldStartWith(
            "[added while you were working: take it into account and continue the task]\nThey are in tests/Integration");
        second.Answer.SetResult("All green");
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        completed.Queue.ShouldBeEmpty();

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var stored = chat!.Messages.Single(message => message.Id == aside);
        stored.Delivery.ShouldBe(MessageDelivery.InTurn);
        stored.StartsTurn.ShouldBeFalse();
        chat.Messages[^1].Content.ShouldBe("All green");
        chat.Messages[^1].ParentId.ShouldBe(aside);
    }

    [Fact]
    public async Task AsideDuringTheFinalAnswerShouldFollowTheReply()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Summarize"));
        var call = await fixture.NextCallAsync();
        var aside = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), aside, "Keep it short", ChatSubmitMode.Aside));
        call.Answer.SetResult("A summary");

        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.Queue.Count == 0);
        completed.HeadMessageId.ShouldBe(aside);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var stored = chat!.Messages.Single(message => message.Id == aside);
        stored.Delivery.ShouldBe(MessageDelivery.Aside);
        chat.Messages.Single(message => message.Id == stored.ParentId).Content.ShouldBe("A summary");
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
    }

    [Fact]
    public async Task TeamMessageDuringARunShouldJoinTheTurnInsteadOfWaitingForItsOwn()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Collect the reports"));
        var first = await fixture.NextCallAsync();
        var report = Guid.NewGuid();
        var queued = await fixture.Dispatcher.SubmitFromRunAsync(fixture.ProjectId, fixture.ChatId,
            new SubmitChatMessageRequest(report, report, "Research finished: three findings."),
            new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, Guid.NewGuid(), "done"), CancellationToken.None);
        queued.Queue.ShouldContain(item => item.Id == report && item.JoinsTurn && !item.IsAside);
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");

        var second = await fixture.NextCallAsync();
        second.Request.ContextMessages!.ShouldContain(item => item.MessageId == report);
        second.Answer.SetResult("All reports are in.");
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        // Read in the turn, so no second turn is spent on it.
        completed.Queue.ShouldBeEmpty();
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Single(message => message.Id == report).Delivery.ShouldBe(MessageDelivery.InTurn);
    }

    [Fact]
    public async Task TeamMessageArrivingDuringTheFinalAnswerShouldStillGetATurn()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Plan the next phase"));
        var first = await fixture.NextCallAsync();
        var question = Guid.NewGuid();
        await fixture.Dispatcher.SubmitFromRunAsync(fixture.ProjectId, fixture.ChatId,
            new SubmitChatMessageRequest(question, question, "Which port does the API use?"),
            new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, Guid.NewGuid(), "question"), CancellationToken.None);
        first.Answer.SetResult("The plan.");

        // No step boundary came, so the question is answered in a turn of its own.
        var next = await fixture.NextCallAsync();
        next.Request.ContextMessages!.Last(item => item.Role == "user" && !item.IsContextSummary).MessageId.ShouldBe(question);
        next.Answer.SetResult("8080");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.Queue.Count == 0);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Single(message => message.Id == question).Delivery.ShouldBe(MessageDelivery.Turn);
    }

    [Fact]
    public async Task APersonsMessageDuringARunShouldJoinTheTurnAndQueuedOnesShouldWaitWithoutStoppingIt()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run the tests"));
        var first = await fixture.NextCallAsync();

        var later = Guid.NewGuid();
        var queued = await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), later, "Then update the changelog",
            ChatSubmitMode.Queue));
        queued.Status.ShouldBe(ChatRunStatus.Generating);
        var hint = Guid.NewGuid();
        var sent = await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), hint, "Use the Release build"));
        sent.Queue.Select(item => item.Id).Skip(1).ShouldBe([hint, later]);
        sent.Queue[1].JoinsTurn.ShouldBeTrue();

        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        var second = await fixture.NextCallAsync();
        second.Request.ContextMessages!.ShouldContain(item => item.MessageId == hint);
        second.Answer.SetResult("All green");

        // The queued message was not part of the turn: it runs after it, as a turn of its own.
        var third = await fixture.NextCallAsync();
        third.Request.ContextMessages!.Last(item => item.Role == "user" && !item.IsContextSummary).MessageId.ShouldBe(later);
        third.Answer.SetResult("Changelog updated");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.Queue.Count == 0);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Single(message => message.Id == hint).Delivery.ShouldBe(MessageDelivery.InTurn);
    }

    [Fact]
    public async Task APersonsMessageArrivingDuringTheFinalAnswerShouldBeTheNextTurnAheadOfTheQueue()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Summarize"));
        var first = await fixture.NextCallAsync();
        var later = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), later, "Translate it", ChatSubmitMode.Queue));
        var hint = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), hint, "Keep it short"));
        first.Answer.SetResult("A summary");

        var next = await fixture.NextCallAsync();
        next.Request.ContextMessages!.Last(item => item.Role == "user" && !item.IsContextSummary).MessageId.ShouldBe(hint);
        next.Answer.SetResult("A short summary");
        var last = await fixture.NextCallAsync();
        last.Request.ContextMessages!.Last(item => item.Role == "user" && !item.IsContextSummary).MessageId.ShouldBe(later);
        last.Answer.SetResult("Translated");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.Queue.Count == 0);
    }

    [Fact]
    public async Task AMessageSentAfterStopShouldStartAfreshInsteadOfRunningTheStoppedTurnAgain()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        var stoppedId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), stoppedId, "Rewrite the whole module"));
        await fixture.NextCallAsync();
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused);

        var next = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), next, "Only fix the null check"));
        var call = await fixture.NextCallAsync();
        var users = call.Request.ContextMessages!.Where(item => item.Role == "user" && !item.IsContextSummary).ToList();
        users[^1].MessageId.ShouldBe(next);
        users.ShouldContain(item => item.MessageId == stoppedId);
        call.Answer.SetResult("Fixed");
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.Queue.Count == 0);
        completed.HeadMessageId.ShouldNotBeNull();
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("trigger_wait")]
    [InlineData("process_wait")]
    public async Task APersonsMessageShouldEndAWaitSoTheTurnReadsItNow(string toolName)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SetPolicyAsync("Allow", timeoutSeconds: 600, toolName: toolName);
        fixture.Tools.OfferTrigger = toolName == "trigger_wait";
        fixture.Tools.OfferProcessWait = toolName == "process_wait";
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Wait for the build"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__" + toolName, "{}")];
        fixture.Tools.HangNextCall = true;
        first.Answer.SetResult("");
        await fixture.WaitAsync(run => run.ActiveTools is { Count: > 0 });

        var hint = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), hint, "The build is broken, stop waiting"));
        var second = await fixture.NextCallAsync();
        second.Request.ContextMessages!.ShouldContain(item => item.MessageId == hint);
        second.Answer.SetResult("Stopped waiting");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.Queue.Count == 0);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var answer = chat!.Messages.Single(message => message.ToolCallId == "call-1").Content;
        if (toolName == "trigger_wait")
        {
            // The turn writes this answer itself, because cancelling the client's token discards the
            // reply the server was preparing. It still has to be the tool's declared result, so the
            // model reads an outcome rather than a sentence it has to interpret. Its fields are read
            // back through the codec and checked against the schema the server really declares, which
            // is what catches a result field the handwritten answer forgot to carry.
            var result = fixture.Codec.Read(answer);
            var structured = result.StructuredContent.ShouldNotBeNull();
            structured.GetProperty("outcome").GetString().ShouldBe("interrupted");
            structured.GetProperty("elapsedMs").GetInt64().ShouldBeGreaterThanOrEqualTo(0);
            structured.GetProperty("timeoutMs").GetInt32().ShouldBe(600000);
            structured.GetProperty("error").GetString().ShouldNotBeNull()
                .ShouldContain("A new message joined this turn");
            // The last state of every condition lived in the cancelled call, so none is invented.
            (!structured.TryGetProperty("observed", out var observed)
             || observed.ValueKind == JsonValueKind.Null).ShouldBeTrue();

            var schema = JsonSchema.Build(TestTools.TriggerWaitSchema, new BuildOptions
            {
                Dialect = Dialect.Draft202012.With([], allowUnknownKeywords: true)
            });
            schema.Evaluate(structured, new EvaluationOptions { OutputFormat = OutputFormat.List })
                .IsValid.ShouldBeTrue($"The interrupted answer must stay the tool's declared result: {structured}");
            // The same check has to reject an answer that lost a field, or it proves nothing.
            var missing = JsonNode.Parse(structured.GetRawText())!.AsObject();
            missing.Remove("elapsedMs");
            schema.Evaluate(JsonSerializer.SerializeToElement(missing), new EvaluationOptions { OutputFormat = OutputFormat.List })
                .IsValid.ShouldBeFalse();
        }
        else answer.ShouldContain("ended early");
    }

    [Fact]
    public async Task QueueOnAnIdleBranchShouldHoldItUntilAMessageIsSent()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        var first = Guid.NewGuid();
        var held = await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), first, "First", ChatSubmitMode.Queue));
        held.Status.ShouldBe(ChatRunStatus.Paused);
        var second = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), second, "Second", ChatSubmitMode.Queue));
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();

        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Third"));
        var call = await fixture.NextCallAsync();
        call.Request.ContextMessages!.Last(item => item.Role == "user" && !item.IsContextSummary).MessageId.ShouldBe(first);
        call.Answer.SetResult("One");
        (await fixture.NextCallAsync()).Answer.SetResult("Two");
        (await fixture.NextCallAsync()).Answer.SetResult("Three");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.Queue.Count == 0);
    }

    [Fact]
    public async Task AStepWhoseStreamBrokeOffShouldBeAskedForAgainWithoutFailingTheRun()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        fixture.Completion.NextPrelude = "Reading the files";
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Summarize the repository"));

        (await fixture.NextCallAsync()).Answer.SetException(
            new AI.Application.Chat.ChatStreamInterruptedException("Tool call stream timed out before completion."));
        (await fixture.NextCallAsync()).Answer.SetResult("The summary.");

        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages[^1].Content.ShouldBe("The summary.");
        // The broken attempt left nothing behind, its half-streamed text included.
        chat.Messages.ShouldNotContain(message => message.Content.Contains("Reading the files"));
    }

    [Fact]
    public async Task TeammateBranchesShouldBeNamedAndColouredByTheirIdentity()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Team charter"));
        (await fixture.NextCallAsync()).Answer.SetResult("Forking the team.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var head = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!.Messages[^1].Id;
        Task<ChatRunSnapshot> Fork(Guid id, string name, string role) => fixture.Dispatcher.SubmitFromRunAsync(
            fixture.ProjectId, fixture.ChatId, new SubmitChatMessageRequest(id, id, $"You are {name}.", ChatSubmitMode.Fork,
                fixture.ChatId, MessageParentMode.Explicit, head, BranchMember: new TeamMember(name, role)),
            new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, fixture.ChatId, "decision"), CancellationToken.None);

        var ada = Guid.NewGuid();
        var bo = Guid.NewGuid();
        await Fork(ada, "Ada", "Backend");
        await Fork(bo, "Bo", "Tests");
        // A second teammate with the same name is refused while the lead can still pick another.
        await Should.ThrowAsync<ArgumentException>(() => Fork(Guid.NewGuid(), "ada", "Frontend"));
        var backend = await fixture.NextCallAsync();
        var tests = await fixture.NextCallAsync();
        foreach (var id in new[] { ada, bo })
            await fixture.Dispatcher.SubmitFromRunAsync(fixture.ProjectId, fixture.ChatId,
                new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Completed."),
                new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, id, "done"), CancellationToken.None);
        backend.Answer.SetResult("Backend done.");
        tests.Answer.SetResult("Tests done.");
        await fixture.WaitAsync(run => run.BranchId == bo && run.Status == ChatRunStatus.Completed);

        var branches = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!.Branches!;
        branches.Single(branch => branch.Id == ada).Title.ShouldBe("Ada · Backend");
        branches.Single(branch => branch.Id == ada).Member.ShouldBe(new TeamMember("Ada", "Backend", "teal"));
        branches.Single(branch => branch.Id == bo).Member.ShouldBe(new TeamMember("Bo", "Tests", "pink"));
        branches.Single(branch => branch.Id == fixture.ChatId).Member.ShouldBeNull();
    }

    [Fact]
    public async Task ForkShouldApplyInitialSettingsBeforeItsFirstModelCallAndNestedForksShouldInherit()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        var alternate = await fixture.AddConnectionAsync("Specialist", "specialist-model");
        var root = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), root, "Team charter"));
        (await fixture.NextCallAsync()).Answer.SetResult("Ready.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var lead = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), lead, "Lead a subteam", ChatSubmitMode.Fork,
            BranchId: fixture.ChatId, ParentMode: MessageParentMode.Explicit, ParentMessageId: root,
            BranchSettings: new BranchSettings(alternate, ToolApprovalMode.Auto, ReasoningEffort: "low")));
        var leadCall = await fixture.NextCallAsync();
        leadCall.Request.Model.ShouldBe("specialist-model");
        leadCall.Request.ReasoningEffort.ShouldBe("low");
        var running = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!;
        running.Branches!.Single(branch => branch.Id == lead).Settings.ShouldBe(
            new BranchSettings(alternate, ToolApprovalMode.Auto, ReasoningEffort: "low"));
        leadCall.Answer.SetResult("Subteam charter.");
        await fixture.WaitAsync(run => run.BranchId == lead && run.Status == ChatRunStatus.Completed);

        var parentMessage = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!
            .Branches!.Single(branch => branch.Id == lead).HeadMessageId!.Value;
        var member = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), member, "Join the subteam", ChatSubmitMode.Fork,
            BranchId: lead, ParentMode: MessageParentMode.Explicit, ParentMessageId: parentMessage));
        var memberCall = await fixture.NextCallAsync();
        memberCall.Request.Model.ShouldBe("specialist-model");
        memberCall.Request.ReasoningEffort.ShouldBe("low");
        var nested = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!;
        nested.Branches!.Single(branch => branch.Id == member).Settings.ShouldBeNull();
        new ChatBranchSettingsResolver().Effective(nested, member).ApprovalMode.ShouldBe(ToolApprovalMode.Auto);
        memberCall.Answer.SetResult("Done.");
        await fixture.WaitAsync(run => run.BranchId == member && run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ForkShouldRejectUnknownInitialConnectionBeforeQueuing()
    {
        await using var fixture = await Fixture.CreateAsync();
        var root = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), root, "Root"));
        (await fixture.NextCallAsync()).Answer.SetResult("Ready.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        await Should.ThrowAsync<ArgumentException>(() => fixture.SubmitAsync(new SubmitChatMessageRequest(
            Guid.NewGuid(), Guid.NewGuid(), "Fork", ChatSubmitMode.Fork, BranchId: fixture.ChatId,
            ParentMode: MessageParentMode.Explicit, ParentMessageId: root,
            BranchSettings: new BranchSettings(Guid.NewGuid()))));
        var chat = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!;
        chat.Branches.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AnIdReusedForAnotherMessageShouldBeRefusedNotSilentlyAccepted()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        var id = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(id, id, "First"));
        (await fixture.NextCallAsync()).Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        // The same call again is a retry and is answered with what it already did.
        (await fixture.SubmitAsync(new SubmitChatMessageRequest(id, id, "First"))).Status.ShouldBe(ChatRunStatus.Completed);
        // A made-up id that collides with an earlier message is an error the caller can correct.
        await Should.ThrowAsync<ArgumentException>(() => fixture.SubmitAsync(new SubmitChatMessageRequest(id, id, "Second")));
        await Should.ThrowAsync<ArgumentException>(() => fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), id, "Third")));
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
    }

    [Fact]
    public async Task TheLeadsTurnShouldStartWithTheTeamStatus()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Team charter"));
        (await fixture.NextCallAsync()).Answer.SetResult("Forking the team.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var head = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!.Messages[^1].Id;
        var ada = Guid.NewGuid();
        await fixture.Dispatcher.SubmitFromRunAsync(fixture.ProjectId, fixture.ChatId,
            new SubmitChatMessageRequest(ada, ada, "You are Ada.", ChatSubmitMode.Fork, fixture.ChatId,
                MessageParentMode.Explicit, head, BranchMember: new TeamMember("Ada", "Backend")),
            new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, fixture.ChatId, "decision"), CancellationToken.None);
        var member = await fixture.NextCallAsync();
        var question = Guid.NewGuid();
        await fixture.Dispatcher.SubmitFromRunAsync(fixture.ProjectId, fixture.ChatId,
            new SubmitChatMessageRequest(question, question, "Which port?"),
            new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, ada, "question"), CancellationToken.None);
        var lead = await fixture.NextCallAsync();
        member.Answer.SetResult("Working on it.");
        await fixture.WaitAsync(run => run.BranchId == ada && run.Status == ChatRunStatus.Completed);
        // The lead is handed the team's state instead of reading branches to rebuild it.
        lead.Request.ContextMessages!.ShouldContain(message => message.ForModel.Contains(
            $"- Ada · Backend (branchId {ada}): working; latest report question: \"Which port?\"; "
            + "waiting for your answer to its question: \"Which port?\"", StringComparison.Ordinal));
        lead.Answer.SetResult("Port 8080.");
        await fixture.WaitAsync(run => run.BranchId == fixture.ChatId && run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task TheGuidesTeamDemoShouldHoldAWorkingTeamWithoutAModel()
    {
        await using var fixture = await Fixture.CreateAsync();

        var chat = await fixture.Chats.CreateAsync(fixture.ProjectId,
            new CreateChatRequest(AI.Application.Chats.TeamDemoChatKindPolicy.Title, Kind: "team-demo"), CancellationToken.None);

        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
        chat.Branches!.Where(branch => branch.Member is not null).Select(branch => branch.Title)
            .ShouldBe(["Ada · Backend", "Bo · Tests"]);
        var roster = new ChatTeamRosterCalculator(new TeamAssignmentPolicy()).Calculate(chat, [], chat.Id);
        roster.Task!.Text.ShouldStartWith("Add a CSV export of orders");
        roster.Charter.ShouldNotBeNull();
        roster.Done.ShouldBe(1);
        roster.Members.Single(member => member.Name == "Bo").Open!.Intent.ShouldBe("question");
        // The lead's branch ends on Bo's open question; each teammate's on its own reply.
        chat.Messages.Single(message => message.Id == chat.Branches!.Single(branch => branch.Id == chat.Id).HeadMessageId)
            .Sender!.Intent.ShouldBe("question");
    }

    [Fact]
    public async Task MissingReportShouldPromptOnceThenWakeTheLeadWithoutForwardingTheDraft()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Team charter"));
        (await fixture.NextCallAsync()).Answer.SetResult("Forking the team.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var head = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!.Messages[^1].Id;
        var bo = Guid.NewGuid();
        await fixture.Dispatcher.SubmitFromRunAsync(fixture.ProjectId, fixture.ChatId,
            new SubmitChatMessageRequest(bo, bo, "Verify the build.", ChatSubmitMode.Fork, fixture.ChatId,
                MessageParentMode.Explicit, head, BranchMember: new TeamMember("Bo", "Tests")),
            new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, fixture.ChatId, "decision"), CancellationToken.None);
        (await fixture.NextCallAsync()).Answer.SetResult("Private draft.");
        var retry = await fixture.NextCallAsync();
        retry.Request.ContextMessages!.ShouldContain(item => item.ForModel.Contains("target Lead"));
        retry.Answer.SetResult("Private result.");
        var lead = await fixture.NextCallAsync();
        var report = lead.Request.ContextMessages!.Last(item => item.Role == "user" && !item.IsContextSummary);
        report.ForModel.ShouldContain("(blocker)");
        report.ForModel.ShouldContain("without a completion report");
        report.ForModel.ShouldNotContain("Private");
        var saved = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!;
        saved.Messages.Single(item => item.Id == saved.Branches!.Single(branch => branch.Id == bo).HeadMessageId)
            .Content.ShouldBe("Private result.");
        lead.Answer.SetResult("Checking the build.");
        await fixture.WaitAsync(run => run.BranchId == fixture.ChatId && run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ATeammatesFailedTurnShouldBeReportedToTheLead()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Team charter"));
        (await fixture.NextCallAsync()).Answer.SetResult("Forking the team.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var head = (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))!.Messages[^1].Id;
        var brief = Guid.NewGuid();
        await fixture.Dispatcher.SubmitFromRunAsync(fixture.ProjectId, fixture.ChatId,
            new SubmitChatMessageRequest(brief, brief, "You are backend.", ChatSubmitMode.Fork, fixture.ChatId,
                MessageParentMode.Explicit, head),
            new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, fixture.ChatId, "decision"), CancellationToken.None);

        (await fixture.NextCallAsync()).Answer.SetException(new InvalidOperationException("The endpoint refused the request."));

        // The lead is woken by the report rather than waiting for a teammate that will never answer.
        var lead = await fixture.NextCallAsync();
        var report = lead.Request.ContextMessages!.Last(item => item.Role == "user" && !item.IsContextSummary);
        report.ForModel.ShouldContain("(blocker)");
        report.ForModel.ShouldContain("Failed: The endpoint refused the request.");
        lead.Answer.SetResult("Resuming the backend branch.");
        await fixture.WaitAsync(run => run.BranchId == fixture.ChatId && run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task MessageFromAnotherBranchsRunShouldCarryItsSender()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        var teammate = Guid.NewGuid();
        var question = Guid.NewGuid();
        await fixture.Dispatcher.SubmitFromRunAsync(fixture.ProjectId, fixture.ChatId,
            new SubmitChatMessageRequest(question, question, "Which port does the API use?"),
            new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, teammate, "question"), CancellationToken.None);

        var call = await fixture.NextCallAsync();
        call.Request.ContextMessages!.Single(item => item.MessageId == question).ForModel
            .ShouldStartWith($"[From a branch (branchId {teammate}) (question); "
                + "team message to the lead: handle it with the team-coordinate protocol]");
        call.Answer.SetResult("8080");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var stored = chat!.Messages.Single(message => message.Id == question);
        stored.Sender.ShouldBe(new MessageSender(fixture.ChatId, teammate, "question"));
        stored.Delivery.ShouldBe(MessageDelivery.Turn);
        stored.Content.ShouldBe("Which port does the API use?");
    }

    [Fact]
    public async Task RepeatedToolResultsShouldBeAnsweredWithoutAnotherTool()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Find information"));

        // One step that finds something, then three that only repeat it.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var work = await fixture.NextCallAsync();
            work.ToolCalls = [new ChatToolCall($"call-{attempt}", "mcp_built_in__process_run_sandboxed", "{}")];
            work.Answer.SetResult("");
        }

        var answer = await fixture.NextCallAsync();
        // The tools stay offered, so the request starts as the ones before it did.
        answer.Request.Tools!.ShouldContain(tool => tool.Name == "mcp_built_in__process_run_sandboxed");
        answer.Request.ContextMessages!.Where(IsInstruction)
            .ShouldContain(message => message.ForModel.Contains("no new information", StringComparison.Ordinal));
        answer.Answer.SetResult("I could not find the answer with the available tools.");

        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        fixture.Tools.CallCount.ShouldBe(4);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Where(message => message.Role == "Assistant" && message.ToolCalls is null)
            .ShouldHaveSingleItem().Content.ShouldBe("I could not find the answer with the available tools.");
    }

    [Fact]
    public async Task StalledRunDoesNotExecuteAnotherToolCall()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Find information"));

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var work = await fixture.NextCallAsync();
            work.ToolCalls = [new ChatToolCall($"call-{attempt}", "mcp_built_in__process_run_sandboxed", "{}")];
            work.Answer.SetResult("");
        }

        var ignored = await fixture.NextCallAsync();
        ignored.ToolCalls = [new ChatToolCall("call-ignored", "mcp_built_in__process_run_sandboxed", "{}")];
        ignored.Answer.SetResult("");

        // The model is asked once more, with nothing to call, for its own account of the turn.
        var report = await fixture.NextCallAsync();
        report.Request.Tools.ShouldBeEmpty();
        report.Answer.SetResult("The command printed the same output every time; I need the log path.");

        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        fixture.Tools.CallCount.ShouldBe(4);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Where(message => message.Role == "Assistant" && message.ToolCalls is null)
            .ShouldHaveSingleItem().Content.ShouldBe("The command printed the same output every time; I need the log path.");
    }

    [Fact]
    public async Task AManualApprovalCardShouldNotWaitForItsRiskAdvice()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Chats.UpdateApprovalModeAsync(fixture.ProjectId, fixture.ChatId,
            new UpdateChatApprovalModeRequest(ToolApprovalMode.Ask), CancellationToken.None);
        fixture.Tools.OfferProcessRun = true;
        fixture.Completion.RiskRelease = new TaskCompletionSource();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run", "{}")];
        first.Answer.SetResult("");

        // The card is up while the assessment is still being written.
        var pending = (await fixture.WaitAsync(run => run.PendingApproval is not null)).PendingApproval!;
        pending.Assessment.ShouldBeNull();
        fixture.Completion.RiskRelease.SetResult();
        var advised = (await fixture.WaitAsync(run => run.PendingApproval?.Assessment is not null)).PendingApproval!;
        advised.Id.ShouldBe(pending.Id);
        advised.Assessment.ShouldBe("Review this call.");

        (await fixture.Dispatcher.DecideToolAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new ToolApprovalDecision(pending.Id, ToolApprovalAction.Allow), CancellationToken.None)).ShouldBeTrue();
        (await fixture.NextCallAsync()).Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ARepeatedReadWithTheSameResultShouldPointAtTheFirst()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferReads = true;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Read the file twice"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("read-1", "mcp_built_in__read_text_file", "{\"path\":\"C:\\\\file.txt\"}")];
        first.Answer.SetResult("");
        var second = await fixture.NextCallAsync();
        second.ToolCalls = [new ChatToolCall("read-2", "mcp_built_in__read_text_file", "{\"path\":\"C:\\\\file.txt\"}")];
        second.Answer.SetResult("");

        var next = await fixture.NextCallAsync();
        var results = next.Request.ContextMessages!.Where(message => message.ToolCallId is not null).ToArray();
        results[0].ForModel.ShouldContain("\"content\":\"text\"", Case.Sensitive);
        results[1].ForModel.ShouldContain("\"sameAs\":\"read-1\"", Case.Sensitive);
        results[1].ForModel.ShouldNotContain("\"content\"", Case.Sensitive);
        next.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ReadsOfABatchShouldRunTogetherAndReturnInTheirOrder()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferReads = true;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Read the three files"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls = [.. Enumerable.Range(1, 3).Select(index =>
            new ChatToolCall($"read-{index}", "mcp_built_in__read_text_file", $"{{\"path\":\"C:\\file{index}.txt\"}}"))];
        first.Answer.SetResult("");

        var next = await fixture.NextCallAsync();
        next.Request.ContextMessages!.Where(message => message.ToolCallId is not null).Select(message => message.ToolCallId)
            .ShouldBe(["read-1", "read-2", "read-3"]);
        fixture.Tools.MostReadsAtOnce.ShouldBeGreaterThan(1);
        next.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task AllowedReadOnlyCallsFromDifferentServersShouldRunTogetherAndReturnInTheirOrder()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferReads = true;
        fixture.Tools.OfferExternalReads = true;
        await fixture.AllowExternalReadAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Inspect two resources"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls =
        [
            new ChatToolCall("external", "mcp_external__inspect", "{}"),
            new ChatToolCall("built-in", "mcp_built_in__read_text_file", "{\"path\":\"C:\\\\file.txt\"}")
        ];
        first.Answer.SetResult("");

        var next = await fixture.NextCallAsync();
        next.Request.ContextMessages!.Where(message => message.ToolCallId is not null).Select(message => message.ToolCallId)
            .ShouldBe(["external", "built-in"]);
        fixture.Tools.MostReadsAtOnce.ShouldBeGreaterThan(1);
        next.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Theory]
    [InlineData("process_run_sandboxed")]
    [InlineData("process_wait")]
    public async Task AChangingOrWaitingCallShouldBeABarrierBetweenReadOnlyGroups(string toolName)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferReads = true;
        fixture.Tools.OfferProcessWait = toolName == "process_wait";
        await fixture.SetPolicyAsync("Allow");
        if (toolName == "process_wait") await fixture.SetPolicyAsync("Allow", toolName: toolName);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Read, change, then read"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls =
        [
            new ChatToolCall("before", "mcp_built_in__read_text_file", "{\"delayMs\":20}"),
            new ChatToolCall("change", "mcp_built_in__" + toolName, "{}"),
            new ChatToolCall("after", "mcp_built_in__read_text_file", "{\"delayMs\":1000}")
        ];
        first.Answer.SetResult("");

        var next = await fixture.NextCallAsync();
        fixture.Tools.ChangingCallOverlappedRead.ShouldBeFalse();
        next.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task AThirdPartyReadOnlyHintShouldNotBypassApproval()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferExternalReads = true;
        await fixture.SetExternalReadPolicyAsync("Ask");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Inspect two resources"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls =
        [
            new ChatToolCall("external-1", "mcp_external__inspect", "{}"),
            new ChatToolCall("external-2", "mcp_external__inspect", "{}")
        ];
        first.Answer.SetResult("");

        await fixture.WaitAsync(run => run.PendingApproval is not null);
        fixture.Tools.MostReadsAtOnce.ShouldBe(0);
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.WaitAsync(run => run.Status != ChatRunStatus.Generating);
    }

    [Fact]
    public async Task ABatchOfRepeatedCallsShouldCountAsOneStepWithoutNews()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Re-read what you need"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-0", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        var again = await fixture.NextCallAsync();
        again.ToolCalls = [.. Enumerable.Range(1, 4).Select(index => new ChatToolCall($"call-{index}", "mcp_built_in__process_run_sandboxed", "{}"))];
        again.Answer.SetResult("");

        // Four repeated results in one step used to stop the turn on their own.
        var next = await fixture.NextCallAsync();
        next.Request.ContextMessages!.Where(IsInstruction)
            .ShouldNotContain(message => message.ForModel.Contains("no new information", StringComparison.Ordinal));
        next.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ATeammateWhoseTurnStalledShouldReportABlockerToTheLead()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Analyse the project as a team"));
        (await fixture.NextCallAsync()).Answer.SetResult("Team charter: QA owns tests/.");
        var lead = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var teammate = Guid.NewGuid();
        await fixture.Dispatcher.SubmitFromRunAsync(fixture.ProjectId, fixture.ChatId,
            new SubmitChatMessageRequest(teammate, teammate, "You are QA in this team.", ChatSubmitMode.Fork,
                fixture.ChatId, MessageParentMode.Explicit, lead.HeadMessageId, BranchTitle: "QA — test coverage"),
            new AI.Domain.Chats.ChatMessageSender(fixture.ChatId, fixture.ChatId, "decision"), CancellationToken.None);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var work = await fixture.NextCallAsync();
            work.ToolCalls = [new ChatToolCall($"call-{attempt}", "mcp_built_in__process_run_sandboxed", "{}")];
            work.Answer.SetResult("");
        }
        var ignored = await fixture.NextCallAsync();
        ignored.ToolCalls = [new ChatToolCall("call-ignored", "mcp_built_in__process_run_sandboxed", "{}")];
        ignored.Answer.SetResult("");
        (await fixture.NextCallAsync()).Answer.SetResult("The test runner never starts; I need the build fixed first.");

        // The blocker wakes the lead, whose next request reads it with the teammate as its sender.
        var woken = await fixture.NextCallAsync();
        woken.Request.ContextMessages!.ShouldContain(message => message.ForModel.Contains(
            $"From branch \"QA — test coverage\" (branchId {teammate}) (blocker)", StringComparison.Ordinal)
            && message.ForModel.Contains("I need the build fixed first", StringComparison.Ordinal));
        woken.Answer.SetResult("Fixing the build first.");
        await fixture.WaitAsync(run => run.BranchId == fixture.ChatId && run.Status == ChatRunStatus.Completed
            && run.Queue.Count == 0 && run.HeadMessageId != lead.HeadMessageId);
    }

    [Fact]
    public async Task ANewChatShouldBeNamedFromItsFirstMessageBeforeTheAnswerEnds()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: true, SuggestReplies: false));
        var chat = await fixture.Chats.CreateAsync(fixture.ProjectId,
            new CreateChatRequest("Explain dependency inj", AutoTitlePending: true), CancellationToken.None);
        await fixture.Dispatcher.SubmitAsync(fixture.ProjectId, chat.Id,
            new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Explain dependency injection in C#"),
            CancellationToken.None);

        Call[] calls = [await fixture.NextCallAsync(), await fixture.NextCallAsync()];
        var title = calls.Single(call => call.Request.Message == "Name this chat");
        var answer = calls.Single(call => call.Request.Message != "Name this chat");
        title.Request.Tools.ShouldBeNull();
        title.Request.ContextMessages![^1].Content.ShouldContain("Explain dependency injection in C#");
        title.Answer.SetResult("Dependency injection in C#");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        ChatDetails? named;
        while ((named = await fixture.Chats.GetAsync(fixture.ProjectId, chat.Id, CancellationToken.None))!.AutoTitlePending)
            await Task.Delay(10, timeout.Token);
        named.Title.ShouldBe("Dependency injection in C#");
        named.Messages.ShouldNotContain(message => message.Role == "Assistant");

        answer.Answer.SetResult("It supplies dependencies to an object.");
        await fixture.WaitAsync(run => run.ChatId == chat.Id && run.Status == ChatRunStatus.Completed);
        // Named already, the chat costs no second naming request after the answer.
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ABranchShouldBeRenamedWhateverChangedInTheChatMeanwhile()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Hello"));
        (await fixture.NextCallAsync()).Answer.SetResult("Hi");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        // Revision 0 is long gone; a title conflicts with none of what was written since.
        var renamed = await fixture.Chats.RenameBranchAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new RenameChatBranchRequest("Greeting", 0), CancellationToken.None);

        renamed.ShouldNotBeNull().Branches!.Single(branch => branch.Id == fixture.ChatId).Title.ShouldBe("Greeting");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ABranchTitleShouldUseItsOwnFirstTurnAndRespectManualRename(bool automatic, bool renameWhileWaiting)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: automatic, SuggestReplies: false));
        var forkPoint = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), forkPoint, "Check JIRA tasks"));
        (await fixture.NextCallAsync()).Answer.SetResult("Original path");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var branchId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), branchId, "Check the closed issues",
            ChatSubmitMode.Fork, ParentMessageId: forkPoint));
        var answer = await fixture.NextCallAsync();
        var before = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        before.ShouldNotBeNull().Branches!.Single(branch => branch.Id == branchId).Title.ShouldBe("Check the closed issues");
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
        answer.Answer.SetResult("These three issues are closed");
        await fixture.WaitAsync(run => run.BranchId == branchId && run.Status == ChatRunStatus.Completed);

        Task<AI.Contracts.Skills.SkillRunRecord?>? requested = null;
        if (!automatic)
        {
            fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
            requested = fixture.Dispatcher.SuggestBranchTitleAsync(fixture.ProjectId, fixture.ChatId, branchId, CancellationToken.None);
        }
        var title = await fixture.NextCallAsync();
        title.Request.Message.ShouldBe("Name this branch");
        title.Request.Tools.ShouldBeNull();
        var prompt = title.Request.ContextMessages![^1].Content;
        prompt.ShouldContain("Check JIRA tasks");
        prompt.ShouldContain("Check the closed issues");
        prompt.ShouldContain("These three issues are closed");
        prompt.ShouldNotContain("Original path");
        if (renameWhileWaiting)
            await fixture.Chats.RenameBranchAsync(fixture.ProjectId, fixture.ChatId, branchId,
                new RenameChatBranchRequest("My JIRA branch", before.Revision), CancellationToken.None);
        title.Answer.SetResult("Closed JIRA issues");

        if (requested is not null)
            (await requested).ShouldNotBeNull().Status.ShouldBe(renameWhileWaiting ? "Skipped" : "Completed");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        ChatBranchView named;
        do
        {
            var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, timeout.Token);
            named = chat.ShouldNotBeNull().Branches!.Single(branch => branch.Id == branchId);
            if (named.AutoTitlePending) await Task.Delay(10, timeout.Token);
        } while (named.AutoTitlePending);
        named.Title.ShouldBe(renameWhileWaiting ? "My JIRA branch" : "Closed JIRA issues");
    }

    [Fact]
    public async Task AnEmptyResponseShouldBeAskedAgainAndTheAnswerPublished()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Remember that I use DI"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        (await fixture.NextCallAsync()).Answer.SetResult("");
        var retry = await fixture.NextCallAsync();
        retry.Request.ContextMessages!.Where(IsInstruction)
            .ShouldContain(message => message.ForModel.Contains("last response was empty", StringComparison.Ordinal));
        retry.Answer.SetResult("Saved: you use DI through interfaces.");

        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages[^1].Content.ShouldBe("Saved: you use DI through interfaces.");
    }

    [Fact]
    public async Task RepeatedEmptyResponsesShouldFailTheRun()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Hello"));

        for (var attempt = 0; attempt < 3; attempt++)
            (await fixture.NextCallAsync()).Answer.SetResult("");

        var failed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Failed);
        failed.Error.ShouldNotBeNull().ShouldContain("empty response");
    }

    [Fact]
    public async Task RepeatedEmptyResponsesAfterALongHistoryShouldCompactItOnceAndAskAgain()
    {
        // Given a chat whose earlier turn left a long answer behind, in a window it still fits,
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetConnectionLimitsAsync(65_536, 4_096);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Describe the system"));
        (await fixture.NextCallAsync()).Answer.SetResult(string.Concat(Enumerable.Repeat("The system has many parts. ", 2_000)));
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        // When the next turn gets nothing but empty responses,
        fixture.Completion.SummaryAnswer = "Earlier the user asked for a description of a system with many parts.";
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Now summarize it"));
        for (var attempt = 0; attempt < 3; attempt++)
            (await fixture.NextCallAsync()).Answer.SetResult("");

        // Then the history is summarized and the turn is asked once more, with the summary in place
        // of the long answer, instead of the run failing.
        var retry = await fixture.NextCallAsync();
        fixture.Completion.SummaryRequests.ShouldBeGreaterThan(0);
        retry.Request.ContextMessages!.ShouldNotContain(message => message.ForModel.Length > 40_000);
        retry.Answer.SetResult("It has many parts.");

        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages[^1].Content.ShouldBe("It has many parts.");
    }

    [Fact]
    public async Task WorkspaceChangesShouldBeLiveBeforeBecomingPartOfTheFinalReply()
    {
        var workspace = new TestWorkspaceChangeTracker();
        var changes = new WorkspaceChangeSet(
            [new FileChange("live.cs", FileChangeKind.Modified, 1, 1, Diff: "live diff")], 1, 1);
        workspace.Enqueue(changes);
        await using var fixture = await Fixture.CreateAsync(workspace);
        await fixture.SetPolicyAsync("Allow");

        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Change a file"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        var final = await fixture.NextCallAsync();

        var live = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Generating
            && run.WorkspaceChanges is { IsEmpty: false });
        live.WorkspaceChanges!.Files.ShouldHaveSingleItem().Path.ShouldBe("live.cs");

        final.Answer.SetResult("Done");
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        completed.WorkspaceChanges.ShouldBeNull();
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Single(message => message.Content == "Done")
            .WorkspaceChanges!.Files.ShouldHaveSingleItem().Path.ShouldBe("live.cs");
    }

    [Fact]
    public async Task StoppingAndResumingShouldKeepLiveWorkspaceChanges()
    {
        var workspace = new TestWorkspaceChangeTracker();
        workspace.Enqueue(new WorkspaceChangeSet(
            [new FileChange("continued.cs", FileChangeKind.Modified, 2, 0, Diff: "saved diff")], 2, 0));
        await using var fixture = await Fixture.CreateAsync(workspace);
        await fixture.SetPolicyAsync("Allow");

        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Edit a file"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        await fixture.NextCallAsync();
        await fixture.WaitAsync(run => run.WorkspaceChanges is { IsEmpty: false });

        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused && run.WorkspaceChanges is { IsEmpty: false });
        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        var resumed = await fixture.NextCallAsync();
        var live = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Generating
            && run.WorkspaceChanges is { IsEmpty: false });
        live.WorkspaceChanges!.Files.ShouldHaveSingleItem().Path.ShouldBe("continued.cs");

        resumed.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task CompletedRepliesShouldKeepTheirOwnWorkspaceChangesAfterRestart()
    {
        var workspace = new TestWorkspaceChangeTracker();
        await using var fixture = await Fixture.CreateAsync(workspace);
        workspace.Enqueue(new WorkspaceChangeSet(
            [new FileChange("first.cs", FileChangeKind.Modified, 2, 1, Diff: "first diff")], 2, 1));
        workspace.Enqueue(new WorkspaceChangeSet(
            [new FileChange("second.cs", FileChangeKind.Added, 3, 0, Diff: "second diff")], 3, 0));

        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "First"));
        (await fixture.NextCallAsync()).Answer.SetResult("First reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Second"));
        (await fixture.NextCallAsync()).Answer.SetResult("Second reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        await fixture.RestartAsync();

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var replies = chat!.Messages.Where(message => message.Role == "Assistant").ToArray();
        replies.Length.ShouldBe(2);
        replies[0].WorkspaceChanges!.Files.ShouldHaveSingleItem().Path.ShouldBe("first.cs");
        replies[0].WorkspaceChanges!.Additions.ShouldBe(2);
        replies[1].WorkspaceChanges!.Files.ShouldHaveSingleItem().Path.ShouldBe("second.cs");
        replies[1].WorkspaceChanges!.Additions.ShouldBe(3);

        var transcript = await fixture.Chats.GetTranscriptAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var visibleReplies = transcript!.Messages.Where(message => message.Role == "Assistant").ToArray();
        visibleReplies.Length.ShouldBe(2);
        visibleReplies[0].WorkspaceChanges!.Files.ShouldHaveSingleItem().Diff.ShouldBe("first diff");
        visibleReplies[1].WorkspaceChanges!.Files.ShouldHaveSingleItem().Diff.ShouldBe("second diff");
    }

    [Theory]
    [InlineData(ToolApprovalAction.AllowForChat)]
    [InlineData(ToolApprovalAction.AllowForProject)]
    [InlineData(ToolApprovalAction.AllowGlobally)]
    public async Task ScopedApprovalShouldPersistAtTheSelectedLevel(ToolApprovalAction action)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferProcessRun = true;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run", "{}")];
        first.Answer.SetResult("");
        var pending = await fixture.WaitAsync(run => run.PendingApproval is not null);
        (await fixture.Dispatcher.DecideToolAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new ToolApprovalDecision(pending.PendingApproval!.Id, action), CancellationToken.None)).ShouldBeTrue();
        var second = await fixture.NextCallAsync();
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var project = await fixture.GetProjectAsync();
        var global = await fixture.GetGlobalAsync();
        (chat!.ToolPolicies?.Count ?? 0).ShouldBe(action == ToolApprovalAction.AllowForChat ? 1 : 0);
        project!.ToolPolicies.Count.ShouldBe(action == ToolApprovalAction.AllowForProject ? 1 : 0);
        global.ToolPolicies.Count.ShouldBe(action == ToolApprovalAction.AllowGlobally ? 1 : 0);
    }

    [Fact]
    public async Task RememberedCommandShouldBeSavedAsACommandRuleOfTheOfferedPattern()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferProcessRun = true;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run",
            """{"executable":"git","arguments":["log","--oneline"]}""")];
        first.Answer.SetResult("");
        var pending = (await fixture.WaitAsync(run => run.PendingApproval is not null)).PendingApproval!;

        var command = pending.Command.ShouldNotBeNull();
        command.Display.ShouldBe("git log --oneline");
        command.Options.ShouldBe(["git log *", "git log --oneline", "git *"]);
        command.Warnings.ShouldNotBeEmpty();
        // A pattern the card did not offer is refused, so a client cannot widen what was shown.
        (await fixture.Dispatcher.DecideToolAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new ToolApprovalDecision(pending.Id, ToolApprovalAction.AllowForProject, "git * *"), CancellationToken.None))
            .ShouldBeFalse();
        (await fixture.Dispatcher.DecideToolAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new ToolApprovalDecision(pending.Id, ToolApprovalAction.AllowForProject, "git log *"), CancellationToken.None))
            .ShouldBeTrue();
        (await fixture.NextCallAsync()).Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var rule = (await fixture.CommandRules.ListAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None))
            .ShouldHaveSingleItem();
        (rule.Scope, rule.ProjectId, rule.Pattern, rule.Decision).ShouldBe(("Project", (Guid?)fixture.ProjectId, "git log *", "Allow"));
        (await fixture.GetProjectAsync())!.ToolPolicies.ShouldBeEmpty();
    }

    [Fact]
    public async Task FullAccessShouldRunAskToolsWithoutACardButKeepDeny()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Chats.UpdateApprovalModeAsync(fixture.ProjectId, fixture.ChatId,
            new UpdateChatApprovalModeRequest(ToolApprovalMode.FullAccess), CancellationToken.None);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");

        var second = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(1);
        second.Answer.SetResult("Done");
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        completed.PendingApproval.ShouldBeNull();

        await fixture.SetPolicyAsync("Deny");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run it again"));
        var third = await fixture.NextCallAsync();
        third.ToolCalls = [new ChatToolCall("call-2", "mcp_built_in__process_run_sandboxed", "{}")];
        third.Answer.SetResult("");
        var fourth = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(1);
        fourth.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task SwitchingToFullAccessShouldAnswerTheWaitingCard()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferProcessRun = true;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run", "{}")];
        first.Answer.SetResult("");
        await fixture.WaitAsync(run => run.PendingApproval is not null);

        await fixture.Chats.UpdateApprovalModeAsync(fixture.ProjectId, fixture.ChatId,
            new UpdateChatApprovalModeRequest(ToolApprovalMode.FullAccess), CancellationToken.None);

        var second = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(1);
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ToolLimitShouldIdentifyTheToolPolicyScopeAndKeepOtherToolsAvailable()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow", maxCalls: 1);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run twice"));

        var first = await fixture.NextCallAsync();
        first.ToolCalls =
        [
            new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}"),
            new ChatToolCall("call-2", "mcp_built_in__process_run_sandboxed", "{}")
        ];
        first.Answer.SetResult("");

        var next = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(1);
        var limited = next.Request.ContextMessages!.Where(message => message.Role == "tool").Last();
        limited.ModelContent.ShouldNotBeNull();
        limited.ModelContent!.ShouldContain("Only this tool is limited for the current run");
        limited.ModelContent.ShouldContain("other available tools remain usable");
        var result = fixture.Codec.Read(limited.Content);
        result.IsError.ShouldBeTrue();
        result.StructuredContent!.Value.GetProperty("code").GetString().ShouldBe("tool_call_limit_reached");
        result.StructuredContent.Value.GetProperty("tool").GetString().ShouldBe("mcp_built_in__process_run_sandboxed");
        result.StructuredContent.Value.GetProperty("count").GetInt32().ShouldBe(2);
        result.StructuredContent.Value.GetProperty("limit").GetInt32().ShouldBe(1);
        result.StructuredContent.Value.GetProperty("scope").GetString().ShouldBe("project");
        result.StructuredContent.Value.GetProperty("limitedToolOnly").GetBoolean().ShouldBeTrue();
        result.StructuredContent.Value.GetProperty("otherToolsAvailable").GetBoolean().ShouldBeTrue();

        next.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task QuestionShouldStopTheRunAndCarryTheAnswerBack()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.Broker = fixture.Broker;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Refactor it"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_app__ask_user", "{}")];
        first.Answer.SetResult("");

        // No confirmation card on the way in: asking to be allowed to ask would put the same
        // decision to the same person twice.
        var waiting = await fixture.WaitAsync(run => run.PendingPrompt is not null);
        waiting.PendingApproval.ShouldBeNull();
        var prompt = waiting.PendingPrompt!;
        prompt.Questions.ShouldHaveSingleItem().Options.Count.ShouldBe(2);

        (await fixture.Dispatcher.AnswerPromptAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new UserPromptResponse(prompt.Id, UserPromptOutcome.Answered,
                [new UserPromptAnswer("scope", [1], null)]), CancellationToken.None)).ShouldBeTrue();

        var second = await fixture.NextCallAsync();
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        fixture.Tools.LastResponse!.Outcome.ShouldBe(UserPromptOutcome.Answered);
        fixture.Tools.LastResponse.Answers.ShouldHaveSingleItem().Selected.ShouldBe([1]);
        // The card belongs to the question, not to the chat: once answered there is nothing to show.
        (await fixture.WaitAsync(run => run.PendingPrompt is null)).PendingPrompt.ShouldBeNull();
    }

    [Fact]
    public async Task AnswerToAQuestionThatIsNoLongerCurrentShouldBeRefused()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.Broker = fixture.Broker;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Refactor it"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_app__ask_user", "{}")];
        first.Answer.SetResult("");
        var prompt = (await fixture.WaitAsync(run => run.PendingPrompt is not null)).PendingPrompt!;

        // A card left open in another window names a prompt that has moved on; answering the
        // question that replaced it is not what that click meant.
        (await fixture.Dispatcher.AnswerPromptAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new UserPromptResponse(Guid.NewGuid(), UserPromptOutcome.Answered, []), CancellationToken.None)).ShouldBeFalse();
        (await fixture.Dispatcher.AnswerPromptAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new UserPromptResponse(prompt.Id, UserPromptOutcome.Dismissed, []), CancellationToken.None)).ShouldBeTrue();

        var second = await fixture.NextCallAsync();
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        fixture.Tools.LastResponse!.Outcome.ShouldBe(UserPromptOutcome.Dismissed);
    }

    [Fact]
    public async Task StoppingTheRunShouldReleaseTheQuestionWithIt()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.Broker = fixture.Broker;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Refactor it"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_app__ask_user", "{}")];
        first.Answer.SetResult("");
        await fixture.WaitAsync(run => run.PendingPrompt is not null);

        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);

        // Whoever was waiting on the answer is gone, so the card cannot be left behind for someone
        // to answer into nothing.
        (await fixture.WaitAsync(run => run.PendingPrompt is null)).PendingPrompt.ShouldBeNull();
    }

    [Fact]
    public async Task UntimedPromptShouldStayPendingUntilCancelled()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Show the guide"));
        var first = await fixture.NextCallAsync();
        using var cancellation = new CancellationTokenSource();
        var asking = fixture.Broker.AskAsync(
            new ToolRunContext(fixture.ProjectId, fixture.ChatId, fixture.ChatId, Interactive: true),
            new UserPromptRequest([new UserPromptQuestion("next", "What next?", null, [], false, true)], "overlay"),
            Timeout.InfiniteTimeSpan, cancellation.Token);
        var pending = await fixture.WaitAsync(run => run.PendingPrompt is not null);
        pending.PendingPrompt!.TimeoutSeconds.ShouldBe(0);
        pending.PendingPrompt.ExpiresAt.ShouldBeNull();
        asking.IsCompleted.ShouldBeFalse();

        await cancellation.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(async () => await asking);
        (await fixture.WaitAsync(run => run.PendingPrompt is null)).PendingPrompt.ShouldBeNull();
        first.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task BackgroundRunShouldBeToldAtOnceThatNobodyIsThere()
    {
        await using var fixture = await Fixture.CreateAsync();
        var response = await ((IUserPromptBroker)fixture.Dispatcher).AskAsync(
            new ToolRunContext(fixture.ProjectId, fixture.ChatId, fixture.ChatId, Interactive: false),
            new UserPromptRequest([new UserPromptQuestion("q", "Which?", null, [], false, true)]),
            TimeSpan.FromMinutes(15), CancellationToken.None);

        response.Outcome.ShouldBe(UserPromptOutcome.Interrupted);
        response.Answers.ShouldBeEmpty();
    }

    [Fact]
    public async Task GlobalToolPolicyShouldApplyWithoutProjectSettings()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetGlobalPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.Request.Tools!.Count.ShouldBe(1);
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        var second = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(1);
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Theory]
    [InlineData("Allow", 1)]
    [InlineData("Deny", 0)]
    public async Task ShouldRespectPoliciesWithoutPrompting(string decision, int expectedCalls)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync(decision);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.Request.Tools!.Count.ShouldBe(decision == "Deny" ? 0 : 1);
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        var second = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(expectedCalls);
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task RevokedPolicyWhileWaitingForApprovalMustPreventExecution()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Ask");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        var pending = await fixture.WaitAsync(run => run.PendingApproval is not null);
        await fixture.SetPolicyAsync("Deny");
        await fixture.Dispatcher.DecideToolAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new ToolApprovalDecision(pending.PendingApproval!.Id, ToolApprovalAction.Allow), CancellationToken.None);
        var second = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(0);
        second.Answer.SetResult("Denied");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToolMustWaitForApprovalAndPersistTheExchange(bool allow)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Ask");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        var pending = await fixture.WaitAsync(run => run.PendingApproval is not null);
        fixture.Tools.CallCount.ShouldBe(0);
        var before = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        before!.Messages.Single(message => message.ToolCalls is not null).ToolCalls![0].Id.ShouldBe("call-1");
        (await fixture.Dispatcher.DecideToolAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new ToolApprovalDecision(Guid.NewGuid(), ToolApprovalAction.Allow), CancellationToken.None)).ShouldBeFalse();
        (await fixture.Dispatcher.DecideToolAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new ToolApprovalDecision(pending.PendingApproval!.Id, allow ? ToolApprovalAction.Allow : ToolApprovalAction.Deny), CancellationToken.None)).ShouldBeTrue();
        var second = await fixture.NextCallAsync();
        second.Request.ContextMessages![^1].ToolCallId.ShouldBe("call-1");
        fixture.Tools.CallCount.ShouldBe(allow ? 1 : 0);
        second.Answer.SetResult("Final response");
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        await fixture.RestartAsync();
        var restored = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        restored!.Messages.Single(message => message.Id == completed.HeadMessageId).Content.ShouldBe("Final response");
        fixture.Context.Build(restored, completed.HeadMessageId!.Value).Select(message => message.Role).ShouldBe(["user", "assistant", "tool", "assistant"]);
        fixture.Tools.CallCount.ShouldBe(allow ? 1 : 0);
    }

    [Fact]
    public async Task AnswerWhileTheSwitchedModeIsAssessingMustWinAndTakeTheCardDown()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Chats.UpdateApprovalModeAsync(fixture.ProjectId, fixture.ChatId,
            new UpdateChatApprovalModeRequest(ToolApprovalMode.Ask), CancellationToken.None);
        fixture.Tools.OfferProcessRun = true;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run", "{}")];
        first.Answer.SetResult("");
        var pending = await fixture.WaitAsync(run => run.PendingApproval is not null);
        var approvalId = pending.PendingApproval!.Id;

        // The assessment is left unanswered: the person decides while it is still running.
        fixture.Completion.RiskStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Completion.RiskRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await fixture.Chats.UpdateApprovalModeAsync(fixture.ProjectId, fixture.ChatId,
            new UpdateChatApprovalModeRequest(ToolApprovalMode.Auto), CancellationToken.None);
        await fixture.Completion.RiskStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        (await fixture.Dispatcher.DecideToolAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            new ToolApprovalDecision(approvalId, ToolApprovalAction.Allow), CancellationToken.None)).ShouldBeTrue();

        var next = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(1);
        (await fixture.Dispatcher.GetSnapshotAsync(CancellationToken.None))
            .Single(run => run.ChatId == fixture.ChatId).PendingApproval.ShouldBeNull();
        next.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ShouldOpenAToolSessionEvenThoughToolsCanStartNestedRuns()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");

        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Anything"));
        (await fixture.NextCallAsync()).Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        // A tool that can start a nested run makes the agent depend on the tools and the tools
        // depend on the agent. Asking for the session factory by instance closed that loop during
        // construction and produced an agent holding null, which surfaced only here — as a bare
        // "Object reference not set" the moment a run started.
        fixture.Tools.OpenCount.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task GrantingTheToolInSettingsMustReleaseAWaitingApproval()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Ask");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        await fixture.WaitAsync(run => run.PendingApproval is not null);

        // Answering from settings rather than from the card is still answering. Before this, the
        // prompt kept waiting on a policy that already said yes, and the run died on its timeout.
        await fixture.SetPolicyAsync("Allow");

        var second = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(1);
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task ATimedOutCallMustNotTakeTheRestOfTheBatchWithIt()
    {
        await using var fixture = await Fixture.CreateAsync();
        // One second of patience per call, so the first one's timeout arrives quickly.
        await fixture.SetPolicyAsync("Allow", timeoutSeconds: 1);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run two commands"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls =
        [
            new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}"),
            new ChatToolCall("call-2", "mcp_built_in__process_run_sandboxed", "{}"),
        ];
        fixture.Tools.HangNextCall = true;
        first.Answer.SetResult("");

        // The second call must still run: one unresponsive server is that call's failure, not the
        // turn's. Before this, its timeout ended the whole run and every later call was abandoned.
        var second = await fixture.NextCallAsync();
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        fixture.Tools.CallCount.ShouldBe(2);
        var answered = await fixture.WaitForToolAnswersAsync(2);
        answered.ShouldBe(["call-1", "call-2"], ignoreOrder: true);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Single(message => message.ToolCallId == "call-1").Content.ShouldContain("went silent for");
    }

    [Theory]
    [InlineData("process_run_sandboxed", null, null, 600000)]
    [InlineData("process_run_sandboxed", 600, null, 600000)]
    [InlineData("process_run_sandboxed", 90, null, 90000)]
    [InlineData("process_run_sandboxed", 1, null, 1000)]
    [InlineData("process_run_sandboxed", 90, 600000, 90000)]
    [InlineData("process_run_sandboxed", 600, 120000, 120000)]
    [InlineData("process_run_sandboxed", 3600, null, 3600000)]
    [InlineData("process_run_sandboxed", 86400, null, 86400000)]
    [InlineData("process_run", 90, 600000, 90000)]
    [InlineData("process_run", 3600, null, 3600000)]
    [InlineData("cs_run", null, null, 600000)]
    [InlineData("cs_run", 600, null, 600000)]
    [InlineData("cs_run", 90, null, 90000)]
    [InlineData("cs_run", 90, 600000, 90000)]
    [InlineData("cs_run", 600, 120000, 120000)]
    [InlineData("cs_run", 3600, null, 3600000)]
    [InlineData("cs_run", 86400, null, 86400000)]
    [InlineData("trigger_wait", 90, null, 90000)]
    [InlineData("trigger_wait", 90, 600000, 90000)]
    [InlineData("trigger_wait", 600, 120000, 120000)]
    [InlineData("trigger_wait", 3600, null, 3600000)]
    [InlineData("trigger_wait", 86400, null, 86400000)]
    public async Task ExecutionTimeoutShouldUsePolicyAndHonorShorterExplicitDeadline(
        string toolName, int? policySeconds, int? requestedMs, int expectedMs)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferCSharp = toolName == "cs_run";
        fixture.Tools.OfferTrigger = toolName == "trigger_wait";
        fixture.Tools.OfferProcessRun = toolName == "process_run";
        await fixture.SetPolicyAsync("Allow", timeoutSeconds: policySeconds, toolName: toolName);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        var name = toolName switch
        {
            "cs_run" => "mcp_built_in__cs_run",
            "trigger_wait" => "mcp_built_in__trigger_wait",
            "process_run" => "mcp_built_in__process_run",
            _ => "mcp_built_in__process_run_sandboxed"
        };
        var arguments = requestedMs is { } ms ? JsonSerializer.Serialize(new { timeoutMs = ms }) : "{}";
        first.ToolCalls = [new ChatToolCall("call-1", name, arguments)];
        first.Answer.SetResult("");

        var second = await fixture.NextCallAsync();
        using var executed = JsonDocument.Parse(fixture.Tools.LastExecutionArguments!);
        executed.RootElement.GetProperty("timeoutMs").GetInt32().ShouldBe(expectedMs);
        if (toolName is "process_run_sandboxed" or "process_run")
            executed.RootElement.GetProperty("waitTimeoutMs").GetInt32().ShouldBe(Math.Min(10000, expectedMs));
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task RunShouldDescribeDetectedExecutionCapabilitiesAndTheirPolicy()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Use the available executor"));

        var call = await fixture.NextCallAsync();
        var context = call.Request.ContextMessages.ShouldNotBeNull();
        context.ShouldContain(message => message.ForModel.Contains("Execution capabilities detected for this run", StringComparison.Ordinal));
        context.ShouldContain(message => message.ForModel.Contains("process_run_sandboxed: allowed by current policy", StringComparison.Ordinal));
        context.ShouldContain(message => message.ForModel.Contains("Programs currently found on PATH", StringComparison.Ordinal));
        call.Request.Tools.ShouldNotBeNull().ShouldContain(tool => tool.Name == "mcp_built_in__process_run_sandboxed");

        call.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task AnEmptyTurnShouldBeAskedAgainRatherThanEndTheRun()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"));
        // Nothing at all: no text, no tool calls. Nothing is persisted for such a turn, so the
        // retry sends the same request — and a run that had already done work used to lose it.
        (await fixture.NextCallAsync()).Answer.SetResult("");
        (await fixture.NextCallAsync()).Answer.SetResult("Reply");

        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Select(message => message.Content).ShouldBe(["Question", "Reply"]);
    }

    [Fact]
    public async Task AnEndpointThatKeepsAnsweringNothingShouldStillFailTheRun()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"));
        // Retrying is for a hiccup, not for an endpoint that has nothing to say: the ceiling is
        // what keeps the user from waiting through attempt after attempt for the same silence.
        for (var attempt = 0; attempt < 3; attempt++) (await fixture.NextCallAsync()).Answer.SetResult("");

        (await fixture.WaitAsync(run => run.Status == ChatRunStatus.Failed)).Error.ShouldNotBeNull().ShouldContain("empty response");
    }

    [Fact]
    public async Task AToolThatKeepsReportingMustNotBeKilledForOutLastingOneCallsPatience()
    {
        await using var fixture = await Fixture.CreateAsync();
        // A second of silence is all this policy allows — and the call takes three times that.
        await fixture.SetPolicyAsync("Allow", timeoutSeconds: 1);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Delegate some work"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        fixture.Tools.ReportNextCallFor = TimeSpan.FromSeconds(3);
        first.Answer.SetResult("");

        var second = await fixture.NextCallAsync();
        second.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        // The timeout measures silence, not duration. A fan-out of subtasks reports what each of
        // them is doing throughout, and killing it at the per-call timeout threw that work away.
        await fixture.WaitForToolAnswersAsync(1);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Single(message => message.ToolCallId == "call-1").Content.ShouldNotContain("went silent");
    }

    [Fact]
    public async Task StoppingOneCallMustStillAnswerTheRestOfItsBatch()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Ask");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run three commands"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls =
        [
            new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}"),
            new ChatToolCall("call-2", "mcp_built_in__process_run_sandboxed", "{}"),
            new ChatToolCall("call-3", "mcp_built_in__process_run_sandboxed", "{}"),
        ];
        first.Answer.SetResult("");
        await fixture.WaitAsync(run => run.PendingApproval is not null);
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.WaitAsync(run => run.Status != ChatRunStatus.Generating);

        // Every tool call the model made must end up with an answer, or the stored history is one
        // the endpoint rejects and the run can never be resumed from. Stopping publishes the paused
        // state before the agent has finished unwinding, so the answers are waited for rather than
        // read the instant the status flips.
        var answered = await fixture.WaitForToolAnswersAsync(3);
        answered.ShouldBe(["call-1", "call-2", "call-3"], ignoreOrder: true);
        fixture.Tools.CallCount.ShouldBe(0);
    }

    [Fact]
    public async Task StoppedApprovalMustNotExecuteOnRestart()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Ask");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        first.Answer.SetResult("");
        await fixture.WaitAsync(run => run.PendingApproval is not null);
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.RestartAsync();
        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        var resumed = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(0);
        resumed.Request.ContextMessages![^1].Content.ShouldContain("interrupted", Case.Insensitive);
        resumed.Answer.SetResult("Stopped");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task RepeatingAnInterruptedCallIdMustNotExecuteItAgain()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Write the file"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        fixture.Tools.HangNextCall = true;
        first.Answer.SetResult("");
        await fixture.WaitAsync(run => run.ActiveTools is { Count: > 0 });

        // A repeated call id after Stop must not run the tool a second time. The first call is
        // answered as unknown; a later turn that asks again under the same id is refused before
        // the tool is reached.
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused);
        var answered = await fixture.WaitForToolAnswersAsync(1);
        answered.ShouldBe(["call-1"], ignoreOrder: true);
        var callsAfterStop = fixture.Tools.CallCount;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Write it again"));
        var retry = await fixture.NextCallAsync();
        retry.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        retry.Answer.SetResult("");
        // The tool was not run again: the repeated call id was refused and did not reach it.
        var failed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Failed);
        failed.Error.ShouldNotBeNull().ShouldContain("Duplicate tool call IDs");
        fixture.Tools.CallCount.ShouldBe(callsAfterStop);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Count(message => message.ToolCallId == "call-1").ShouldBe(1);
    }
    [Fact]
    public async Task QueueShouldRemainPausedAndRepeatedSubmitShouldHaveNoSecondEffect()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Queued", ChatSubmitMode.Queue);
        var first = await fixture.SubmitAsync(request);
        var second = await fixture.SubmitAsync(request);
        second.ShouldBe(first);
        second.Status.ShouldBe(ChatRunStatus.Paused);
        second.Queue.ShouldHaveSingleItem();
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        var call = await fixture.NextCallAsync();
        call.Request.Tools!.Count.ShouldBe(1);
        fixture.Tools.OpenCount.ShouldBe(1);
        call.Answer.SetResult("Reply");
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        completed.Queue.ShouldBeEmpty();
        completed.ChatRevision.ShouldBeGreaterThan(first.ChatRevision);
        completed.HeadMessageId.ShouldNotBeNull();
    }

    [Fact]
    public async Task OversizedContextShouldFailBeforeCallingTransport()
    {
        await using var fixture = await Fixture.CreateAsync();

        await fixture.SubmitAsync(new SubmitChatMessageRequest(
            Guid.NewGuid(), Guid.NewGuid(), TextOfTokens(60_000)));

        var failed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Failed, TimeSpan.FromSeconds(20));
        failed.Error.ShouldNotBeNull().ShouldContain("too large for the model context window");
        failed.FailureCode.ShouldBe(RunFailureCode.ContextWindow);
        failed.CanRetry.ShouldBeTrue();
        fixture.Completion.Calls.Reader.TryRead(out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ConnectionContextOverrideShouldReachPlanner()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetConnectionLimitsAsync(65_536, 8_192);

        // Above the default window and below the override, so the override is what lets it through.
        await fixture.SubmitAsync(new SubmitChatMessageRequest(
            Guid.NewGuid(), Guid.NewGuid(), TextOfTokens(40_000)));

        var call = await fixture.NextCallAsync();
        call.Request.CredentialProfileId.ShouldNotBeNull();
        call.Answer.SetResult("Fits configured context");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task AFillingContextShouldBeSummarizedByTheModelOnceAndKeptForLaterTurns()
    {
        await using var fixture = await Fixture.CreateAsync();
        // Keep the space for history bounded independently of the growing bundled skill catalog.
        // Two requests fit; later turns must still trigger a model-written summary.
        var instructions = await fixture.StandingInstructions.BuildAsync(
            fixture.ProjectId, true, CancellationToken.None);
        await fixture.SetConnectionLimitsAsync(instructions.TotalTokens + 16_000, 2_000);
        fixture.Completion.SummaryAnswer = "The user asked for three reports.";
        var requests = Enumerable.Range(1, 4)
            .Select(index => $"request-{index} " + TextOfTokens(10_000))
            .ToArray();
        var calls = new List<Call>();
        foreach (var request in requests)
        {
            await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), request));
            var call = await fixture.NextCallAsync();
            calls.Add(call);
            call.Answer.SetResult("done");
            await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        }

        // Once the context filled up, the earlier turns went into a model-written summary that later
        // requests start from; nothing had to be cut deterministically.
        fixture.Completion.SummaryRequests.ShouldBeGreaterThan(0);
        var last = calls[^1].Request.ContextMessages!.Where(message => message.Role != "system").ToArray();
        last[0].Content.ShouldStartWith(HistoryCheckpointService.SummaryPrefix);
        last[0].Content.ShouldContain("three reports");
        last[^1].Content.ShouldBe(requests[^1]);
        calls.SelectMany(call => call.Request.ContextMessages!)
            .ShouldNotContain(message => message.Content.Contains("(deterministic;", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(4_096)]
    [InlineData(8_192)]
    [InlineData(16_384)]
    public async Task ShouldRunWithAdaptiveInstructionsOnSmallConnections(long window)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetConnectionLimitsAsync(window, 1_000);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Hello"));
        var call = await fixture.NextCallAsync();
        var estimator = new ContextTokenEstimator();
        var messages = call.Request.ContextMessages.ShouldNotBeNull();
        var tools = call.Request.Tools.ShouldNotBeNull();
        (estimator.EstimateMessages(messages) + estimator.EstimateTools(tools) + 1_000 + 1_280)
            .ShouldBeLessThanOrEqualTo(window);
        if (tools.Any(tool => tool.Name == ToolRef.ToolSearchName))
            messages.ShouldContain(message => message.Role == "system" && message.Content.Contains("Discover omitted capabilities", StringComparison.Ordinal));
        else
            messages.ShouldNotContain(message => message.Role == "system" && message.Content.Contains("Discover omitted capabilities", StringComparison.Ordinal));
        tools.ShouldNotBeEmpty();
        call.Answer.SetResult("Hello");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleToolNamesAfterCompactionShouldRecoverThroughOnlyOfferedTools(bool offerSearch)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        fixture.Tools.OfferToolSearch = offerSearch;
        if (offerSearch) await fixture.AllowToolSearchAsync();
        var instructions = await fixture.StandingInstructions.BuildAsync(fixture.ProjectId, true, CancellationToken.None);
        await fixture.SetConnectionLimitsAsync(instructions.TotalTokens + 16_000, 2_000);
        fixture.Completion.SummaryAnswer = "Goal: inspect architecture. Historical evidence: an old plan named mcp_built_in__read_file. Remaining work: read README.";
        for (var turn = 0; turn < 4; turn++)
        {
            await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(),
                "Study architecture " + TextOfTokens(10_000)));
            (await fixture.NextCallAsync()).Answer.SetResult("Continue the investigation.");
            await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        }
        fixture.Completion.SummaryRequests.ShouldBeGreaterThan(0);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Continue architecture analysis"));
        var stale = await fixture.NextCallAsync();
        stale.Request.ContextMessages!.ShouldContain(message => message.IsContextSummary
            && message.Content.Contains("mcp_built_in__read_file", StringComparison.Ordinal));
        stale.Request.Tools!.ShouldNotContain(tool => tool.Name == "mcp_built_in__read_file");
        stale.Request.ContextMessages!.ShouldContain(message => message.ForModel.Contains("Call only exact tool names shown in the current request", StringComparison.Ordinal));
        stale.ToolCalls = [new("stale-call", "mcp_built_in__read_file", "{\"path\":\"README.md\"}")];
        stale.Answer.SetResult("");
        var recovery = await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(0);
        var error = recovery.Request.ContextMessages!.Single(message => message.ToolCallId == "stale-call").ForModel;
        error.ShouldContain("There is no tool named");
        error.ShouldContain("earlier messages and summaries may be stale");
        error.ShouldNotContain("call app_tool_search");
        if (offerSearch)
        {
            recovery.Request.Tools!.ShouldContain(tool => tool.Name == ToolRef.ToolSearchName);
            error.ShouldContain("call " + ToolRef.ToolSearchName);
            recovery.ToolCalls = [new("search-call", ToolRef.ToolSearchName, "{\"query\":\"read text file\",\"limit\":1}")];
            recovery.Answer.SetResult("");
            recovery = await fixture.NextCallAsync();
            recovery.Request.ContextMessages!.Single(message => message.ToolCallId == "search-call").ForModel
                .ShouldContain("mcp_built_in__process_run_sandboxed");
        }
        else
        {
            error.ShouldContain("No tool-discovery tool is offered");
            error.ShouldNotContain(ToolRef.ToolSearchName);
        }
        recovery.ToolCalls = [new("read-call", "mcp_built_in__process_run_sandboxed", "{}")];
        recovery.Answer.SetResult("");
        (await fixture.NextCallAsync()).Answer.SetResult("Architecture inspection continued with the available tools.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        fixture.Tools.CallCount.ShouldBe(offerSearch ? 2 : 1);
    }

    [Fact]
    public async Task LongHistoryShouldBeCompactedOnlyForTransport()
    {
        await using var fixture = await Fixture.CreateAsync();
        var requests = Enumerable.Range(1, 6)
            .Select(index => $"request-{index} " + TextOfTokens(10_000))
            .ToArray();
        Call? last = null;
        foreach (var request in requests)
        {
            await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), request));
            last = await fixture.NextCallAsync();
            last.Answer.SetResult("done");
            await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        }

        last.ShouldNotBeNull();
        var visibleContext = last.Request.ContextMessages!.Where(message => message.Role != "system").ToArray();
        visibleContext[0].Role.ShouldBe("user");
        visibleContext[0].Content.ShouldStartWith("Earlier conversation summary");
        visibleContext[^1].Content.ShouldBe(requests[^1]);

        var stored = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        stored.ShouldNotBeNull();
        stored.Messages.Where(message => message.Role == "User").Select(message => message.Content)
            .ShouldBe(requests);
    }

    [Fact]
    public async Task ClearShouldBehaveTheSameWhileAStoppedWorkerIsStillUnwinding()
    {
        await using var fixture = await Fixture.CreateAsync();
        var cancellationObserved = fixture.Completion.DelayCancellation();
        var messageId = Guid.NewGuid();
        var pendingId = Guid.NewGuid();
        try
        {
            await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), messageId, "Question"));
            await fixture.NextCallAsync();
            await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), pendingId, "Waiting"));

            var stopped = await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
                CancellationToken.None);
            stopped!.Status.ShouldBe(ChatRunStatus.Paused);
            await cancellationObserved.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // Clear used to remove the sent command too, but only while a worker happened to be
            // unwinding - the same click did different things depending on timing. It now removes
            // exactly what has not been sent, whenever it is called.
            var cleared = await fixture.Dispatcher.ClearAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
                CancellationToken.None);
            cleared!.Queue.ShouldHaveSingleItem().Id.ShouldBe(messageId);
            cleared.Queue[0].Stage.ShouldBe(QueuedMessageStage.UserCommitted);
        }
        finally
        {
            fixture.Completion.ReleaseCancellation();
        }

        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused);
        var emptied = await fixture.Dispatcher.ClearAllAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            CancellationToken.None);
        emptied!.Queue.ShouldBeEmpty();
        emptied.Status.ShouldBe(ChatRunStatus.Idle);
    }

    [Fact]
    public async Task ForkShouldUseOnlyItsAncestorsAndKeepTheMainHead()
    {
        await using var fixture = await Fixture.CreateAsync();
        var message = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), message, "Original"));
        (await fixture.NextCallAsync()).Answer.SetResult("Original reply");
        var main = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var forkId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), forkId, "Alternative", ChatSubmitMode.Fork, ParentMessageId: message));
        var fork = await fixture.NextCallAsync();
        fork.Request.ContextMessages!.Where(item => item.Role != "system").Select(item => item.Content)
            .ShouldBe(["Original", "Alternative"]);
        fork.Answer.SetResult("Alternative reply");
        await fixture.WaitAsync(run => run.BranchId == forkId && run.Status == ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Branches!.Single(branch => branch.Id == fixture.ChatId).HeadMessageId.ShouldBe(main.HeadMessageId);
    }

    [Fact]
    public async Task EditingRootIntoForkShouldCreateAnIndependentRootBranch()
    {
        await using var fixture = await Fixture.CreateAsync();
        var original = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), original, "Original root"));
        (await fixture.NextCallAsync()).Answer.SetResult("Original reply");
        var main = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var forkId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), forkId, "Alternative root",
            ChatSubmitMode.Fork, BranchId: fixture.ChatId, ParentMode: MessageParentMode.Root));
        var fork = await fixture.NextCallAsync();
        fork.Request.ContextMessages!.Where(message => message.Role != "system").Select(message => message.Content)
            .ShouldBe(["Alternative root"]);
        fork.Answer.SetResult("Alternative reply");
        await fixture.WaitAsync(run => run.BranchId == forkId && run.Status == ChatRunStatus.Completed);

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var branches = chat!.Branches!;
        branches.Single(branch => branch.Id == fixture.ChatId).HeadMessageId.ShouldBe(main.HeadMessageId);
        fixture.Context.Build(chat, branches.Single(branch => branch.Id == forkId).HeadMessageId!.Value)
            .Select(message => message.Content).ShouldBe(["Alternative root", "Alternative reply"]);
    }

    [Fact]
    public async Task ConcurrentBranchesShouldNotShareTheirReplyParent()
    {
        await using var fixture = await Fixture.CreateAsync();
        var root = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), root, "Root"));
        var main = await fixture.NextCallAsync();
        var forkId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), forkId, "Fork", ChatSubmitMode.Fork, ParentMessageId: root));
        var fork = await fixture.NextCallAsync();
        fork.Answer.SetResult("Fork reply");
        await fixture.WaitAsync(run => run.BranchId == forkId && run.Status == ChatRunStatus.Completed);
        main.Answer.SetResult("Main reply");
        await fixture.WaitAsync(run => run.BranchId == fixture.ChatId && run.Status == ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Single(message => message.Content == "Main reply").ParentId.ShouldBe(root);
        chat.Messages.Single(message => message.Content == "Fork reply").ParentId.ShouldBe(forkId);
    }

    [Fact]
    public async Task ReplacingRootMessageMustPreserveOtherBranches()
    {
        await using var fixture = await Fixture.CreateAsync();
        var original = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), original, "Original"));
        (await fixture.NextCallAsync()).Answer.SetResult("Original reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var forkId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), forkId, "Fork", ChatSubmitMode.Fork,
            BranchId: fixture.ChatId, ParentMode: MessageParentMode.Explicit, ParentMessageId: original));
        (await fixture.NextCallAsync()).Answer.SetResult("Fork reply");
        await fixture.WaitAsync(run => run.BranchId == forkId && run.Status == ChatRunStatus.Completed);

        var replacement = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), replacement, "Replacement",
            ChatSubmitMode.Replace, BranchId: fixture.ChatId, ReplaceSourceId: original));
        var call = await fixture.NextCallAsync();
        call.Request.ContextMessages!.Where(message => message.Role != "system").Select(message => message.Content)
            .ShouldBe(["Replacement"]);
        call.Answer.SetResult("Replacement reply");
        await fixture.WaitAsync(run => run.BranchId == fixture.ChatId && run.Status == ChatRunStatus.Completed);

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var branches = chat!.Branches!;
        fixture.Context.Build(chat, branches.Single(branch => branch.Id == fixture.ChatId).HeadMessageId!.Value)
            .Select(message => message.Content).ShouldBe(["Replacement", "Replacement reply"]);
        fixture.Context.Build(chat, branches.Single(branch => branch.Id == forkId).HeadMessageId!.Value)
            .Select(message => message.Content).ShouldBe(["Original", "Fork", "Fork reply"]);
    }

    [Fact]
    public async Task ReplacingMessageShouldRemoveAbandonedTailBeforeCompletion()
    {
        await using var fixture = await Fixture.CreateAsync();
        var original = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), original, "Original"));
        (await fixture.NextCallAsync()).Answer.SetResult("Original reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var replacement = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), replacement, "Replacement",
            ChatSubmitMode.Replace, BranchId: fixture.ChatId, ReplaceSourceId: original));
        var replacementCall = await fixture.NextCallAsync();

        var runningChat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        runningChat!.Messages.Select(message => message.Content).ShouldBe(["Replacement"]);

        replacementCall.Answer.SetResult("Replacement reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var completedChat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        completedChat!.Messages.Select(message => message.Content).ShouldBe(["Replacement", "Replacement reply"]);
    }

    [Fact]
    public async Task AnOrdinaryMessageShouldRefuseAnOldExplicitParentInsteadOfFailingLater()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "First"));
        (await fixture.NextCallAsync()).Answer.SetResult("First reply");
        var first = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var oldParent = first.HeadMessageId!.Value;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Second"));
        (await fixture.NextCallAsync()).Answer.SetResult("Second reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.HeadMessageId != oldParent);

        // A report naming an old message used to be queued as an explicit parent and blow up the
        // domain invariant later, when that parent was no longer the branch head.
        await Should.ThrowAsync<ArgumentException>(() => fixture.SubmitAsync(new SubmitChatMessageRequest(
            Guid.NewGuid(), Guid.NewGuid(), "Report", ChatSubmitMode.Send,
            ParentMode: MessageParentMode.Explicit, ParentMessageId: oldParent)));

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.ShouldNotContain(message => message.Content == "Report");
        var snapshot = (await fixture.Dispatcher.GetSnapshotAsync(CancellationToken.None))
            .Single(run => run.BranchId == fixture.ChatId);
        snapshot.Status.ShouldBe(ChatRunStatus.Completed);
        snapshot.Queue.ShouldBeEmpty();
    }

    [Fact]
    public async Task AQueuedOrdinaryMessageWithAnOldExplicitParentShouldBeDroppedAsABranchChange()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false));
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "First"));
        (await fixture.NextCallAsync()).Answer.SetResult("First reply");
        var first = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var oldParent = first.HeadMessageId!.Value;
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Second"));
        (await fixture.NextCallAsync()).Answer.SetResult("Second reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.HeadMessageId != oldParent);

        // A build before the guard could queue a plain message with an explicit parent that was
        // already behind the branch head; the retry reproduced the same failure forever.
        var staleId = Guid.NewGuid();
        var nextId = Guid.NewGuid();
        await fixture.RunRepository.SaveAsync(AI.Domain.Runs.ChatRunState.Restore(fixture.ProjectId, fixture.ChatId,
            fixture.ChatId, AI.Domain.Runs.RunStatus.Failed, string.Empty, "The branch changed.",
            AI.Domain.Runs.RunFailureKind.Transient, false, 7,
            [
                new AI.Domain.Runs.QueuedRunMessage(staleId, "Stale report", DateTimeOffset.UtcNow,
                    AI.Domain.Runs.MessageParentMode.Explicit, oldParent),
                new AI.Domain.Runs.QueuedRunMessage(nextId, "Follow up", DateTimeOffset.UtcNow.AddSeconds(1))
            ],
            [staleId, nextId]), CancellationToken.None);
        await fixture.RestartAsync();

        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        var call = await fixture.NextCallAsync();
        call.Request.ContextMessages!.Last(item => item.Role == "user" && !item.IsContextSummary).MessageId.ShouldBe(nextId);
        call.Answer.SetResult("Follow up reply");
        var completed = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed && run.Queue.Count == 0);
        completed.Error.ShouldBeNull();
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.ShouldNotContain(message => message.Id == staleId);
        chat.Messages.ShouldContain(message => message.Id == nextId);
    }

    [Fact]
    public async Task WarmUpShouldRemoveReplacementTailsLeftByOlderBuilds()
    {
        await using var fixture = await Fixture.CreateAsync();
        var original = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), original, "Original"));
        (await fixture.NextCallAsync()).Answer.SetResult("Original reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        await fixture.AppendLegacyReplacementAsync(original, Guid.NewGuid(), "Replacement");
        var staleChat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        staleChat!.Messages.Select(message => message.Content).ShouldBe(["Original", "Original reply", "Replacement"]);

        await fixture.RestartAsync();

        var cleanedChat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        cleanedChat!.Messages.Select(message => message.Content).ShouldBe(["Replacement"]);
    }

    [Fact]
    public async Task DeletingParentBranchMustKeepAndReparentChildBranch()
    {
        await using var fixture = await Fixture.CreateAsync();
        var root = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), root, "Root"));
        (await fixture.NextCallAsync()).Answer.SetResult("Root reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var parentId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), parentId, "Parent", ChatSubmitMode.Fork,
            BranchId: fixture.ChatId, ParentMode: MessageParentMode.Explicit, ParentMessageId: root));
        (await fixture.NextCallAsync()).Answer.SetResult("Parent reply");
        await fixture.WaitAsync(run => run.BranchId == parentId && run.Status == ChatRunStatus.Completed);

        var childId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), childId, "Child", ChatSubmitMode.Fork,
            BranchId: parentId, ParentMode: MessageParentMode.Explicit, ParentMessageId: parentId));
        (await fixture.NextCallAsync()).Answer.SetResult("Child reply");
        await fixture.WaitAsync(run => run.BranchId == childId && run.Status == ChatRunStatus.Completed);

        var queuedId = Guid.NewGuid();
        var queued = await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), queuedId, "Queued child",
            ChatSubmitMode.Queue, BranchId: childId));
        queued.Status.ShouldBe(ChatRunStatus.Paused);

        var before = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var result = await fixture.Dispatcher.DeleteBranchAsync(fixture.ProjectId, fixture.ChatId, parentId,
            before!.Revision, CancellationToken.None);

        result.IsDeleted.ShouldBeTrue();
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var branches = chat!.Branches!;
        branches.ShouldNotContain(branch => branch.Id == parentId);
        var child = branches.Single(branch => branch.Id == childId);
        child.ParentBranchId.ShouldBe(fixture.ChatId);
        fixture.Context.Build(chat, child.HeadMessageId!.Value).Select(message => message.Content)
            .ShouldBe(["Root", "Parent", "Child", "Child reply"]);

        var childRun = (await fixture.Dispatcher.GetSnapshotAsync(CancellationToken.None))
            .Single(run => run.BranchId == childId);
        childRun.Queue.ShouldHaveSingleItem().Id.ShouldBe(queuedId);
        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, childId, CancellationToken.None);
        var resumed = await fixture.NextCallAsync();
        resumed.Request.ContextMessages!.Where(message => message.Role != "system").Select(message => message.Content)
            .ShouldBe(["Root", "Parent", "Child", "Child reply", "Queued child"]);
        resumed.Answer.SetResult("Queued reply");
        await fixture.WaitAsync(run => run.BranchId == childId && run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task StopAndResumeShouldReuseTheCommittedUserMessage()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"));
        await fixture.NextCallAsync();
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused);
        // Wait for the cancelled worker to finish before resuming.
        await fixture.Dispatcher.ShutdownAsync(CancellationToken.None);
        await fixture.RestartAsync();
        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        (await fixture.NextCallAsync()).Answer.SetResult("Reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Count(message => message.Role == "User").ShouldBe(1);
    }

    [Fact]
    public async Task FailedQueueCommitMustNotDeleteTheReplacedMessages()
    {
        await using var fixture = await Fixture.CreateAsync();
        var source = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), source, "Keep me"));
        (await fixture.NextCallAsync()).Answer.SetResult("Keep reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        fixture.FileSystem.FailWriteSuffix = ".run.json.tmp";
        await Should.ThrowAsync<IOException>(() => fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Replacement",
            ChatSubmitMode.Replace, ReplaceSourceId: source)));
        fixture.FileSystem.FailWriteSuffix = null;
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Select(message => message.Content).ShouldBe(["Keep me", "Keep reply"]);
    }

    [Fact]
    public async Task ImmediateResumeAfterStopShouldFinishWithoutDuplicatingTheUserMessage()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"));
        await fixture.NextCallAsync();
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        (await fixture.NextCallAsync()).Answer.SetResult("Reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Select(message => message.Content).ShouldBe(["Question", "Reply"]);
    }

    [Fact]
    public async Task ResumingAContinuedRunShouldLiftTheChatAsActivity()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"));
        await fixture.NextCallAsync();
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused);
        // Wait for the cancelled worker to finish before measuring the moment of the resume.
        await fixture.Dispatcher.ShutdownAsync(CancellationToken.None);
        await fixture.RestartAsync();
        var paused = (await fixture.Chats.ListAsync(fixture.ProjectId, CancellationToken.None)).ShouldHaveSingleItem();
        await Task.Delay(50, TestContext.Current.CancellationToken);

        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None);
        await fixture.NextCallAsync();

        var resumed = (await fixture.Chats.ListAsync(fixture.ProjectId, CancellationToken.None)).ShouldHaveSingleItem();
        resumed.LastActivityAt.ShouldBeGreaterThan(paused.LastActivityAt);
        (await fixture.Dispatcher.GetSnapshotAsync(CancellationToken.None)).ShouldHaveSingleItem()
            .Status.ShouldBe(ChatRunStatus.Generating);
    }

    [Fact]
    public async Task DeletingAnActiveChatShouldCancelItsWorkerAndRemovePersistedRuns()
    {
        await using var fixture = await Fixture.CreateAsync();
        var temporary = NewTemporaryDirectory(fixture.FileSystem);
        var scratch = temporary.GetOrCreate(fixture.ProjectId, fixture.ChatId);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"));
        var call = await fixture.NextCallAsync();
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var result = await fixture.Dispatcher.DeleteChatAsync(fixture.ProjectId, fixture.ChatId, chat!.Revision, CancellationToken.None);
        result.IsDeleted.ShouldBeTrue();
        (await fixture.FileSystem.DirectoryExistsAsync(scratch, CancellationToken.None)).ShouldBeFalse();
        call.Answer.TrySetResult("Too late");
        (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None)).ShouldBeNull();
        await fixture.RestartAsync();
        (await fixture.Dispatcher.GetSnapshotAsync(CancellationToken.None)).ShouldBeEmpty();
    }

    [Fact]
    public async Task DeletingAProjectShouldRemoveItsChatTemporaryDirectories()
    {
        await using var fixture = await Fixture.CreateAsync();
        var temporary = NewTemporaryDirectory(fixture.FileSystem);
        var scratch = temporary.GetOrCreate(fixture.ProjectId, fixture.ChatId);
        var project = await fixture.GetProjectAsync();

        var result = await fixture.Dispatcher.DeleteProjectAsync(fixture.ProjectId, project!.Revision, CancellationToken.None);

        result.IsDeleted.ShouldBeTrue();
        (await fixture.FileSystem.DirectoryExistsAsync(scratch, CancellationToken.None)).ShouldBeFalse();
    }

    [Fact]
    public async Task StoppingShouldNotPublishProvisionalModelText()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StreamPreludeAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"), "Half an");

        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused);

        // Text is not user-visible until the provider has completed a publishable answer. A
        // fragment interrupted mid-stream must not become either an ordinary or an incomplete
        // assistant message.
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.ShouldNotContain(message => message.Role == "Assistant");

        // The command is still queued, because Resume is expected to rebuild it - but it is no
        // longer the active one, so nothing is left claiming to be running.
        var paused = await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused && run.ActiveMessageId is null);
        paused.Queue.ShouldHaveSingleItem().Stage.ShouldBe(QueuedMessageStage.UserCommitted);
    }

    [Fact]
    public async Task ResumingAfterAnUnpublishedFragmentShouldProduceOneAnswer()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StreamPreludeAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"), "Half an");
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused);

        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());
        (await fixture.NextCallAsync()).Answer.SetResult("A whole answer");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        var answers = chat!.Messages.Where(message => message.Role == "Assistant").ToArray();
        answers.ShouldHaveSingleItem().Content.ShouldBe("A whole answer");
        answers[0].IsIncomplete.ShouldBeFalse();
    }

    [Fact]
    public async Task SendNowShouldInterruptAndAnswerTheNewMessageFirst()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StreamPreludeAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Slow question"), "Thinking");
        var queuedId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), queuedId, "Later question"));

        var urgentId = Guid.NewGuid();
        var snapshot = await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), urgentId, "Answer this now", ChatSubmitMode.SendNow));

        // The interrupted command is gone rather than kept for a retry, the urgent message is
        // first, and what was queued behind it keeps its place.
        snapshot.Queue.Select(item => item.Id).ShouldBe([urgentId, queuedId]);
        var urgent = await fixture.NextCallAsync();
        urgent.Request.Message.ShouldBe("Answer this now");
        urgent.Answer.SetResult("Right away");
        await fixture.WaitAsync(run => run.Queue.Count == 1);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.ShouldNotContain(message => message.Content == "Thinking");
    }

    [Fact]
    public async Task SendingQueuedMessageNowShouldInterruptAndPromoteTheSelectedMessage()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StreamPreludeAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Slow question"), "Thinking");
        var firstQueuedId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), firstQueuedId, "First queued"));
        var selectedId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), selectedId, "Send this now"));

        var snapshot = await fixture.Dispatcher.SendQueuedNowAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            selectedId, CancellationToken.None, Guid.NewGuid());

        snapshot!.Queue.Select(item => item.Id).ShouldBe([selectedId, firstQueuedId]);
        var selected = await fixture.NextCallAsync();
        selected.Request.Message.ShouldBe("Send this now");
        selected.Answer.SetResult("Sent first");
        await fixture.WaitAsync(run => run.Queue.Count == 1);
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.ShouldNotContain(message => message.Content == "Thinking");
    }

    [Fact]
    public async Task SendNowFromComposerShouldKeepCompletedToolBatchesValid()
    {
        await using var fixture = await Fixture.CreateAsync();
        await StartRunAfterTwoToolBatchesAsync(fixture);

        var urgent = await fixture.SubmitAsync(new SubmitChatMessageRequest(
            Guid.NewGuid(), Guid.NewGuid(), "Composer urgent", ChatSubmitMode.SendNow));

        urgent.Queue.ShouldHaveSingleItem().Content.ShouldBe("Composer urgent");
        var call = await fixture.NextCallAsync();
        AssertValidToolContext(call.Request.ContextMessages!, "Composer urgent");
        call.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task SendNowFromQueueShouldKeepCompletedToolBatchesValid()
    {
        await using var fixture = await Fixture.CreateAsync();
        await StartRunAfterTwoToolBatchesAsync(fixture);
        var ordinaryId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), ordinaryId, "Ordinary queued"));
        var urgentId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), urgentId, "Queued urgent"));

        var urgent = await fixture.Dispatcher.SendQueuedNowAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            urgentId, CancellationToken.None, Guid.NewGuid());

        urgent!.Queue.Select(item => item.Id).ShouldBe([urgentId, ordinaryId]);
        var call = await fixture.NextCallAsync();
        AssertValidToolContext(call.Request.ContextMessages!, "Queued urgent");
        call.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Queue.Count == 1);
    }

    [Fact]
    public async Task ReplacingAnActiveBranchAfterToolBatchesShouldDropItsOldQueueAndStartReplacement()
    {
        await using var fixture = await Fixture.CreateAsync();
        var sourceId = await StartRunAfterTwoToolBatchesAsync(fixture);
        var abandonedId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), abandonedId, "Abandoned queued message"));

        var replacementId = Guid.NewGuid();
        var replacing = await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), replacementId,
            "Replacement", ChatSubmitMode.Replace, BranchId: fixture.ChatId, ReplaceSourceId: sourceId));

        replacing.Queue.Select(item => item.Id).ShouldBe([replacementId]);
        var replacement = await fixture.NextCallAsync();
        AssertValidToolContext(replacement.Request.ContextMessages!, "Replacement");
        replacement.Answer.SetResult("Replacement reply");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Select(message => message.Content).ShouldBe(["Replacement", "Replacement reply"]);
    }

    [Fact]
    public async Task RemovingAQueuedMessageClaimedAfterToolBatchesShouldInterruptOnlyThatMessage()
    {
        await using var fixture = await Fixture.CreateAsync();
        var claimedId = await StartRunAfterTwoToolBatchesAsync(fixture);

        var removed = await fixture.Dispatcher.RemoveQueuedAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId,
            claimedId, CancellationToken.None, Guid.NewGuid());

        removed!.Queue.ShouldBeEmpty();
        removed.ActiveMessageId.ShouldBeNull();

        var nextId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), nextId, "Continue after removal"));
        var next = await fixture.NextCallAsync();
        AssertValidToolContext(next.Request.ContextMessages!, "Continue after removal");
        next.Answer.SetResult("Done");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    /// <summary>The scratch directory over the real file system, as the deletion tests assert on disk.</summary>
    private static ChatTemporaryDirectory NewTemporaryDirectory(MemoryFileSystem files) =>
        new(Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatTemporaryDirectory>.Instance,
            files, files.Path);

    private static async Task<Guid> StartRunAfterTwoToolBatchesAsync(Fixture fixture)
    {
        await fixture.SetPolicyAsync("Allow");
        var messageId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), messageId, "Use several tools"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls =
        [
            new ChatToolCall("batch-1-call-1", "mcp_built_in__process_run_sandboxed", "{}"),
            new ChatToolCall("batch-1-call-2", "mcp_built_in__process_run_sandboxed", "{}")
        ];
        first.Answer.SetResult("");
        var second = await fixture.NextCallAsync();
        second.ToolCalls =
        [
            new ChatToolCall("batch-2-call-1", "mcp_built_in__process_run_sandboxed", "{}"),
            new ChatToolCall("batch-2-call-2", "mcp_built_in__process_run_sandboxed", "{}")
        ];
        second.Answer.SetResult("");
        await fixture.NextCallAsync();
        fixture.Tools.CallCount.ShouldBe(4);
        return messageId;
    }

    /// <summary>A hidden instruction: leading the request, or in the guidance that follows the conversation.</summary>
    private static bool IsInstruction(ChatCompletionMessage message) =>
        message.Role == "system" || message.ForModel.Contains(ModelInstructionComposer.TrailingOpen, StringComparison.Ordinal);

    private static void AssertValidToolContext(IReadOnlyList<ChatCompletionMessage> context, string lastUserMessage)
    {
        var expectedResults = new Queue<string>();
        foreach (var message in context)
        {
            if (expectedResults.Count > 0)
            {
                message.Role.ShouldBe("tool");
                message.ToolCallId.ShouldBe(expectedResults.Dequeue());
            }
            else
            {
                message.Role.ShouldNotBe("tool");
            }

            foreach (var call in message.ToolCalls ?? []) expectedResults.Enqueue(call.Id);
        }

        expectedResults.ShouldBeEmpty();
        context[^1].Role.ShouldBe("user");
        context[^1].Content.ShouldBe(lastUserMessage);
    }

    [Fact]
    public async Task ClearingShouldRemoveWhatIsWaitingAndLeaveTheRunningMessageAlone()
    {
        await using var fixture = await Fixture.CreateAsync();
        var runningId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), runningId, "Running"));
        var call = await fixture.NextCallAsync();
        var waiting = await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Waiting one", ChatSubmitMode.Queue));
        // Queued behind a running turn, a message waits without stopping it.
        waiting.Status.ShouldBe(ChatRunStatus.Generating);
        waiting.Queue.Count.ShouldBe(2);

        var cleared = await fixture.Dispatcher.ClearAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());

        cleared!.Queue.ShouldHaveSingleItem().Id.ShouldBe(runningId);
        cleared.Queue[0].Stage.ShouldBe(QueuedMessageStage.UserCommitted);
        call.Answer.SetResult("Done");
    }

    [Fact]
    public async Task ClearingEverythingShouldStopTheRunAndEmptyTheQueue()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StreamPreludeAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Running"), "Partial");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Waiting"));

        var cleared = await fixture.Dispatcher.ClearAllAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());

        cleared!.Queue.ShouldBeEmpty();
        cleared.Status.ShouldBe(ChatRunStatus.Idle);
    }

    [Fact]
    public async Task DiscardingShouldDropTheStoppedCommandAndLetTheQueueContinue()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StreamPreludeAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Stuck"), "Partial");
        var nextId = Guid.NewGuid();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), nextId, "Next"));

        var discarded = await fixture.Dispatcher.DiscardAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());

        discarded!.Queue.ShouldHaveSingleItem().Id.ShouldBe(nextId);
        var next = await fixture.NextCallAsync();
        next.Request.Message.ShouldBe("Next");
        next.Answer.SetResult("Answered");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    [Fact]
    public async Task DeletingAChatMidGenerationShouldNotBeDefeatedByItsOwnShutdown()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StreamPreludeAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"), "Half an");
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);

        var result = await fixture.Dispatcher.DeleteChatAsync(fixture.ProjectId, fixture.ChatId, chat!.Revision, CancellationToken.None);

        // Stopping the run would otherwise commit its truncated answer and move the revision the
        // delete was checked against, turning the caller's own cleanup into a conflict.
        result.IsDeleted.ShouldBeTrue();
        (await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task InterruptedRunShouldResumeCleanlyAcrossRestart()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.StreamPreludeAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"), "Half an");
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused);
        await fixture.RestartAsync();

        // The unpublished provider fragment must not satisfy the "this command already has its
        // reply" check, or resuming would quietly close the command without generating anything.
        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());
        (await fixture.NextCallAsync()).Answer.SetResult("A whole answer");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Where(message => message.Role == "Assistant")
            .ShouldHaveSingleItem().Content.ShouldBe("A whole answer");
    }

    [Fact]
    public async Task HostShutdownDuringAToolCallShouldNameTheToolWhoseOutcomeIsUnknown()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SetPolicyAsync("Allow");
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run the build"));
        var first = await fixture.NextCallAsync();
        first.ToolCalls = [new ChatToolCall("call-1", "mcp_built_in__process_run_sandboxed", "{}")];
        fixture.Tools.HangNextCall = true;
        first.Answer.SetResult("");
        await fixture.WaitAsync(run => run.ActiveTools is { Count: > 0 });
        await fixture.RestartAsync();

        var interrupted = (await fixture.Dispatcher.GetSnapshotAsync(CancellationToken.None)).Single(run => run.BranchId == fixture.ChatId);
        interrupted.Status.ShouldBe(ChatRunStatus.Interrupted);
        // The call is closed as abandoned, but what it did before the shutdown is unknown, and the
        // run names it so the person can check before resuming.
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Single(message => message.ToolCallId == "call-1").Content.ShouldContain("Its effects may have occurred");
        // The unknown effect is an explicit marker on the stored answer, not a property of its wording:
        // a later run reads it back from history after the restart.
        chat.Messages.Single(message => message.ToolCallId == "call-1").EffectUnknown.ShouldBeTrue();
        interrupted.Interruption.ShouldNotBeNull().ToolName.ShouldBe("mcp_built_in__process_run_sandboxed");
    }

    [Fact]
    public async Task HostShutdownShouldInterruptTheRunAndUserStopShouldStayPaused()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Question"));
        await fixture.NextCallAsync();
        await fixture.RestartAsync();

        // The shutdown cancels the same token as Stop, but nobody pressed Stop: the run has to
        // come back as interrupted, not as paused by the user.
        var interrupted = (await fixture.Dispatcher.GetSnapshotAsync(CancellationToken.None))
            .Single(run => run.BranchId == fixture.ChatId);
        interrupted.Status.ShouldBe(ChatRunStatus.Interrupted);
        // It says the Host was closed, when, and when it came back; nothing else is left over.
        interrupted.Interruption.ShouldNotBeNull().Cause.ShouldBe(RunInterruptionCause.Shutdown);
        interrupted.Interruption.StoppedAt.ShouldNotBeNull().ShouldBeLessThanOrEqualTo(interrupted.Interruption.RecoveredAt);
        interrupted.Interruption.ToolName.ShouldBeNull();
        await fixture.Dispatcher.ResumeAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());
        (await fixture.NextCallAsync()).Answer.SetResult("Answer");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Another"));
        await fixture.NextCallAsync();
        await fixture.Dispatcher.StopAsync(fixture.ProjectId, fixture.ChatId, fixture.ChatId, CancellationToken.None, Guid.NewGuid());
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Paused);
        await fixture.RestartAsync();
        var paused = (await fixture.Dispatcher.GetSnapshotAsync(CancellationToken.None)).Single(run => run.BranchId == fixture.ChatId);
        paused.Status.ShouldBe(ChatRunStatus.Paused);
        paused.Interruption.ShouldBeNull();
    }

    [Fact]
    public async Task AnswersCutOffAtTheTokenLimitShouldBeContinuedIntoOneMessage()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Write at length"));

        var cut = await fixture.NextCallAsync();
        cut.FinishReason = "length";
        cut.Answer.SetResult("The first half");
        var rest = await fixture.NextCallAsync();
        rest.Answer.SetResult(" and the second half.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        // One answer, not two, and no seam where the ceiling fell.
        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Where(message => message.Role == "Assistant")
            .ShouldHaveSingleItem().Content.ShouldBe("The first half and the second half.");

        // The model was told to carry on, and the person was not: the instruction exists only in
        // the context the agent assembles, never in the chat it stores.
        rest.Request.ContextMessages!.Where(IsInstruction)
            .ShouldContain(message => message.ForModel.Contains("cut off at the output token limit", StringComparison.Ordinal));
        chat.Messages.ShouldAllBe(message => !message.Content.Contains("cut off at the output token limit"));
    }

    [Fact]
    public async Task AnswersThatEndNormallyShouldNotBeContinued()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Answer briefly"));

        var only = await fixture.NextCallAsync();
        only.FinishReason = "stop";
        only.Answer.SetResult("Short.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);

        var chat = await fixture.Chats.GetAsync(fixture.ProjectId, fixture.ChatId, CancellationToken.None);
        chat!.Messages.Where(message => message.Role == "Assistant")
            .ShouldHaveSingleItem().Content.ShouldBe("Short.");
    }

    private sealed record Call(ChatCompletionRequest Request, TaskCompletionSource<string> Answer)
    {
        public IReadOnlyList<ChatToolCall>? ToolCalls { get; set; }

        /// <summary>Text streamed before the call is answered, for tests that interrupt mid-answer.</summary>
        public string? Prelude { get; set; }

        /// <summary>Completes once <see cref="Prelude"/> has been yielded to the agent.</summary>
        public TaskCompletionSource<bool> PreludeStreamed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>What the stream reports as its reason for stopping; "length" for a cut-off answer.</summary>
        public string? FinishReason { get; set; }
    }
    private sealed class Completion : IChatCompletionClient
    {
        private TaskCompletionSource<bool>? _cancellationObserved;
        private TaskCompletionSource<bool>? _cancellationRelease;
        public Channel<Call> Calls { get; } = Channel.CreateUnbounded<Call>();

        /// <summary>Text the next call streams before it is answered; consumed once.</summary>
        public string? NextPrelude { get; set; }

        /// <summary>A tool the next call starts to call before it is answered; consumed once.</summary>
        public string? NextToolCallStart { get; set; }

        /// <summary>What the skill router answers; nowhere by default.</summary>
        public string RouteAnswer { get; set; } = "{}";
        public string RiskAnswer { get; set; } = "{\"decision\":\"ask\",\"risk\":\"medium\",\"reason\":\"Review this call.\"}";
        /// <summary>Completed when a risk assessment starts.</summary>
        public TaskCompletionSource? RiskStarted { get; set; }
        /// <summary>When set, a risk assessment waits for it before answering.</summary>
        public TaskCompletionSource? RiskRelease { get; set; }
        /// <summary>What a summary request is answered with; summaries fail when it is null.</summary>
        public string? SummaryAnswer { get; set; }
        public int SummaryRequests;
        public Task<ChatCompletionResponse> CompleteAsync(ChatCompletionRequest request, CancellationToken cancellationToken)
        {
            if (SummaryAnswer is null) throw new NotSupportedException();
            Interlocked.Increment(ref SummaryRequests);
            return Task.FromResult(new ChatCompletionResponse(SummaryAnswer, request.Model));
        }
        public async IAsyncEnumerable<ChatCompletionChunk> StreamAsync(ChatCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            // Skill routing asks the model once before a turn's first step. It routes nowhere here, so
            // every scenario scripts only the chat model's own steps.
            if (request.Message == "Route the request")
            {
                yield return new ChatCompletionChunk(RouteAnswer);
                yield break;
            }
            if (request.Message == "Assess a tool call")
            {
                RiskStarted?.TrySetResult();
                if (RiskRelease is { } release) await release.Task.WaitAsync(cancellationToken);
                yield return new ChatCompletionChunk(RiskAnswer);
                yield break;
            }
            var call = new Call(request, new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously));
            Calls.Writer.TryWrite(call);
            call.Prelude = NextPrelude;
            NextPrelude = null;
            if (call.Prelude is { Length: > 0 } prelude)
            {
                yield return new ChatCompletionChunk(prelude);
                call.PreludeStreamed.TrySetResult(true);
            }
            if (NextToolCallStart is { } starting)
            {
                NextToolCallStart = null;
                yield return new ChatCompletionChunk("", ToolCallsStarted: true, ToolCallName: starting);
            }
            string content;
            try
            {
                content = await call.Answer.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (_cancellationRelease is { } release)
            {
                _cancellationObserved!.TrySetResult(true);
                await release.Task;
                throw;
            }
            var toolCalls = call.ToolCalls;
            if (toolCalls is { Count: > 0 })
                yield return new ChatCompletionChunk("", ToolCallsStarted: true);
            yield return new ChatCompletionChunk(content, ToolCalls: toolCalls, FinishReason: call.FinishReason);
        }

        public Task<bool> DelayCancellation()
        {
            _cancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _cancellationRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _cancellationObserved.Task;
        }

        public void ReleaseCancellation() => _cancellationRelease?.TrySetResult(true);
    }

    /// <summary>A third-party stdio server whose tools the fake session offers next to the built-in ones.</summary>
    private static readonly AI.Contracts.Settings.McpServerSettings ExternalServer = new(
        Guid.Parse("4d1f2a7e-9c3b-4e5a-8f6d-2b1c0a9e8d7f"), "External", "Stdio", true, "Ask", null, "probe.exe",
        [], null, [], false);

    /// <summary>
    /// Text of at least the requested number of estimated tokens, in whole sentences.
    /// </summary>
    /// <remarks>
    /// A request is sized by tokens, not by characters: a vocabulary packs a long run of one repeated
    /// character into a single token, so padding by characters no longer fills a context window.
    /// The sentence is counted with the same offline vocabulary the server uses, and the model name
    /// is the one <see cref="Fixture.CreateAsync"/> configures.
    /// </remarks>
    private static string TextOfTokens(int tokens)
    {
        const string Model = "model";
        const string Sentence = "The quick brown fox jumps over the lazy dog while the report is read and the numbers are checked.";
        if (!new ContextTextTokenizer().TryCount(Model, Sentence, out var perSentence) || perSentence <= 0)
            return new string(' ', tokens * 2);
        var repetitions = (int)((tokens + perSentence - 1) / perSentence);
        return string.Join(' ', Enumerable.Repeat(Sentence, repetitions));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private ChatExecutionComposition _composition;
        public MemoryFileSystem FileSystem { get; } = new();
        public Completion Completion { get; } = new();
        public TestTools Tools { get; } = new();
        public IWorkspaceChangeTracker Workspace { get; }
        public IChatService Chats => _composition.Chats;
        public IChatRunDispatcher Dispatcher => _composition.Dispatcher;
        public IChatRunRepository RunRepository => _composition.RunRepository;
        public AI.Application.Tools.Commands.ICommandRuleService CommandRules => _composition.CommandRules;
        public IChatContextBuilder Context => _composition.Context;
        public AI.Application.Instructions.IStandingInstructions StandingInstructions =>
            _composition.Standing;
        public IUserPromptBroker Broker => _composition.Broker;
        public IToolResultCodec Codec => _composition.Codec;
        private IProjectService Projects => _composition.Projects;
        private IGlobalSettingsRepository Settings => _composition.Settings;
        private IChatRepository ChatRepository => _composition.ChatRepository;
        private IClock Clock => _composition.Clock;
        public Guid ProjectId { get; private set; }
        public Guid ChatId { get; private set; }
        private Fixture(IWorkspaceChangeTracker? workspace = null)
        {
            Workspace = workspace ?? new WorkspaceChangeTracker(new LineDiff(), Mock.Of<IWorkspaceUndoService>(),
                FileSystem, FileSystem.Path);
            _composition = NewComposition();
            Tools.Subtasks = _composition.Subtasks;
        }

        /// <summary>
        /// The shipped server graph over this fixture's memory. A new one over the same memory is
        /// what a restart of the Host amounts to.
        /// </summary>
        private ChatExecutionComposition NewComposition() => new(
            options: new ServerOptions("data", null, true),
            fileSystem: FileSystem,
            completion: Completion,
            tools: Tools,
            workspace: Workspace);

        public static async Task<Fixture> CreateAsync(IWorkspaceChangeTracker? workspace = null)
        {
            var fixture = new Fixture(workspace);
            // Naming and reply suggestions have their own tests. Keep their background requests
            // out of tests that read the scripted model's turn requests in order.
            await fixture.Settings.SaveAsync(new GlobalSettings([new ConnectionSettings(Guid.NewGuid(), "Test", "https://example.test/v1", "model", true, true, false)], [], [],
                new ChatAutomationSettings(AutoTitle: false, SuggestReplies: false)), CancellationToken.None);
            fixture.ProjectId = (await fixture.Projects.CreateAsync(new CreateProjectRequest("Test", ""), CancellationToken.None)).Id;
            fixture.ChatId = (await fixture.Chats.CreateAsync(fixture.ProjectId, new CreateChatRequest("Chat"), CancellationToken.None)).Id;
            await fixture.Dispatcher.WarmUpAsync(CancellationToken.None);
            return fixture;
        }
        public Task<ChatRunSnapshot> SubmitAsync(SubmitChatMessageRequest request) => Dispatcher.SubmitAsync(ProjectId, ChatId, request, CancellationToken.None);

        public async Task AddGrantAsync(string root)
        {
            var project = (await Projects.GetAsync(ProjectId, CancellationToken.None))!;
            var result = await Projects.AddDirectoryGrantAsync(ProjectId, project.Revision,
                new DirectoryGrantSettings(Guid.NewGuid(), "sample", root, true, ["read"]), CancellationToken.None);
            result.Status.ShouldBe(ProjectUpdateStatus.Updated);
        }

        public async Task AddGrantsAsync(IReadOnlyList<DirectoryGrantSettings> grants)
        {
            var project = (await Projects.GetAsync(ProjectId, CancellationToken.None))!;
            var result = await Projects.AddDirectoryGrantsAsync(ProjectId, project.Revision, grants, CancellationToken.None);
            result.Status.ShouldBe(ProjectUpdateStatus.Updated);
        }
        public async Task SetConnectionLimitsAsync(long contextWindowTokens, long reservedOutputTokens)
        {
            var current = await Settings.LoadAsync(CancellationToken.None);
            await Settings.SaveAsync(current with
            {
                Connections = current.Connections.Select(connection => connection with
                {
                    ContextWindowTokens = contextWindowTokens,
                    ReservedOutputTokens = reservedOutputTokens
                }).ToArray()
            }, CancellationToken.None);
        }
        public async Task<Guid> AddConnectionAsync(string name, string model)
        {
            var current = await Settings.LoadAsync(CancellationToken.None);
            var id = Guid.NewGuid();
            await Settings.SaveAsync(current with
            {
                Connections = [.. current.Connections,
                    new ConnectionSettings(id, name, "https://example.test/v1", model, true, false, false)]
            }, CancellationToken.None);
            return id;
        }
        public async Task AppendLegacyReplacementAsync(Guid sourceId, Guid replacementId, string content)
        {
            var stored = await ChatRepository.GetAsync(new Domain.Projects.ProjectId(ProjectId),
                new Domain.Chats.ChatId(ChatId), CancellationToken.None) ?? throw new InvalidOperationException("Chat not found.");
            var source = stored.Chat.Messages.Single(message => message.Id.Value == sourceId);
            stored.Chat.ReplaceInBranch(ChatId, source.Id,
                new Domain.Chats.ChatMessage(new Domain.Chats.ChatMessageId(replacementId), source.ParentId,
                    Domain.Chats.ChatMessageRole.User, content, Clock.UtcNow), Clock.UtcNow);
            var result = await ChatRepository.SaveAsync(stored.Chat, stored.Revision, CancellationToken.None);
            if (!result.IsSaved) throw new InvalidOperationException("Legacy replacement was not saved.");
        }
        /// <summary>Waits for the agent to finish writing tool answers, which outlives the status change.</summary>
        public async Task<IReadOnlyList<string?>> WaitForToolAnswersAsync(int expected)
        {
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
            while (true)
            {
                var chat = await Chats.GetAsync(ProjectId, ChatId, CancellationToken.None);
                var answers = chat!.Messages.Where(message => message.ToolCallId is not null)
                    .Select(message => message.ToolCallId).ToArray();
                if (answers.Length >= expected || DateTimeOffset.UtcNow > deadline) return answers;
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }

        public Task<ProjectDetails?> GetProjectAsync() => Projects.GetAsync(ProjectId, CancellationToken.None);
        public Task<GlobalSettings> GetGlobalAsync() => Settings.LoadAsync(CancellationToken.None);
        public async Task SetExternalServersAsync(Guid allowed, Guid disabled, Guid denied, Guid projectDisabled)
        {
            var global = await Settings.LoadAsync(CancellationToken.None);
            Contracts.Settings.McpServerSettings Server(Guid id, bool enabled = true, string policy = "Ask") =>
                new(id, "CSharp " + id, "Stdio", enabled, policy, null, "probe.exe", [], null, [], false);
            await Settings.SaveAsync(global with
            {
                McpServers = [DefaultMcpServer.Settings, Server(allowed), Server(disabled, false),
                    Server(denied, policy: "Deny"), Server(projectDisabled)]
            }, CancellationToken.None);
            var project = await Projects.GetAsync(ProjectId, CancellationToken.None);
            await Projects.UpdateSecurityAsync(ProjectId, new UpdateProjectSecurityRequest(project!.Revision, [],
                [new Contracts.Projects.McpServerSettings(projectDisabled, "CSharp", "Stdio", false)], []), CancellationToken.None);
        }
        public IChatReplySuggestions ReplySuggestions => _composition.ReplySuggestions;
        public AI.Application.Schedules.IChatScheduleService Schedules => _composition.Schedules;
        public AI.Application.Schedules.IScheduledChatPass SchedulePass => _composition.SchedulePass;
        public IGuideChats Guides => _composition.Guides;
        public async Task SetChatAutomationAsync(ChatAutomationSettings automation)
        {
            var global = await Settings.LoadAsync(CancellationToken.None);
            await Settings.SaveAsync(global with { ChatAutomation = automation }, CancellationToken.None);
        }
        public async Task SetGlobalPolicyAsync(string decision)
        {
            var global = await Settings.LoadAsync(CancellationToken.None);
            await Settings.SaveAsync(global with
            {
                McpServers = [DefaultMcpServer.Settings with { Policy = "Allow" }],
                ToolPolicies = [new McpToolPolicySettings(DefaultMcpServer.Id, "process_run_sandboxed", "schema", decision, 20, 120)]
            }, CancellationToken.None);
        }

        public async Task SetPolicyAsync(string decision, long? timeoutSeconds = McpToolPolicySettings.DefaultTimeoutSeconds,
            int maxCalls = 20, string toolName = "process_run_sandboxed")
        {
            var server = DefaultMcpServer.Settings;
            var global = await Settings.LoadAsync(CancellationToken.None);
            await Settings.SaveAsync(global with { McpServers = [server with { Policy = "Allow" }] }, CancellationToken.None);
            var project = await Projects.GetAsync(ProjectId, CancellationToken.None);
            await Projects.UpdateSecurityAsync(ProjectId, new UpdateProjectSecurityRequest(project!.Revision, [],
                [new Contracts.Projects.McpServerSettings(server.Id, server.Name, "Stdio", true)],
                [new ToolPolicySettings(server.Id, toolName, "schema", decision, maxCalls, timeoutSeconds)]), CancellationToken.None);
        }
        public async Task AllowToolSearchAsync()
        {
            var global = await Settings.LoadAsync(CancellationToken.None);
            await Settings.SaveAsync(global with { ToolPolicies = [.. global.ToolPolicies,
                new McpToolPolicySettings(AppMcpServer.Id, "tool_search", "schema", "Allow", 20, 120)] }, CancellationToken.None);
        }
        public Task AllowExternalReadAsync() => SetExternalReadPolicyAsync("Allow");
        public async Task SetExternalReadPolicyAsync(string decision)
        {
            var global = await Settings.LoadAsync(CancellationToken.None);
            await Settings.SaveAsync(global with
            {
                McpServers = [ExternalServer with { Policy = decision }]
            }, CancellationToken.None);
            var project = await Projects.GetAsync(ProjectId, CancellationToken.None);
            await Projects.UpdateSecurityAsync(ProjectId, new UpdateProjectSecurityRequest(project!.Revision, [],
                [new Contracts.Projects.McpServerSettings(ExternalServer.Id, ExternalServer.Name,
                    ExternalServer.Transport, true)],
                [new ToolPolicySettings(ExternalServer.Id, "inspect", "schema", decision, 20, 120)]), CancellationToken.None);
        }
        // Generous on purpose: some steps wait for a policy re-check every 2 s, and a CI runner that
        // runs every test module at once can take several of them. A passing test never waits it out.
        public async Task<Call> NextCallAsync() => await Completion.Calls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));

        /// <summary>
        /// Submits a message, lets its call stream <paramref name="text"/>, and leaves the call
        /// unanswered - the state an interruption has to cope with. Arming the prelude and
        /// submitting are one step because the worker can reach the endpoint immediately.
        /// </summary>
        public async Task<Call> StreamPreludeAsync(SubmitChatMessageRequest request, string text)
        {
            Completion.NextPrelude = text;
            await SubmitAsync(request);
            var call = await NextCallAsync();
            await call.PreludeStreamed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return call;
        }

        public async Task<ChatRunSnapshot> WaitAsync(Func<ChatRunSnapshot, bool> predicate, TimeSpan? wait = null)
        {
            using var timeout = new CancellationTokenSource(wait ?? TimeSpan.FromSeconds(5));
            try
            {
                await foreach (var snapshots in Dispatcher.SubscribeAsync(timeout.Token))
                    if (snapshots.FirstOrDefault(predicate) is { } snapshot) return snapshot;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                var current = await Dispatcher.GetSnapshotAsync(CancellationToken.None);
                var chat = await Chats.GetAsync(ProjectId, ChatId, CancellationToken.None);
                throw new TimeoutException("No matching run snapshot. Current state: " +
                    string.Join("; ", current.Select(run =>
                        $"{run.Status}, approval={run.PendingApproval is not null}, queue={run.Queue.Count}")) +
                    "; messages=" + string.Join(",", chat?.Messages.Select(message =>
                        $"{message.Role}:{message.ToolCalls?.Count ?? 0}:{message.ToolCallId}") ?? []));
            }
            throw new InvalidOperationException("No matching snapshot.");
        }
        public async Task RestartAsync()
        {
            await _composition.DisposeAsync();
            _composition = NewComposition();
            await Dispatcher.WarmUpAsync(CancellationToken.None);
        }
        public ValueTask DisposeAsync() => _composition.DisposeAsync();
    }

    [Fact]
    public async Task ACallThroughTheStandInShouldRunTheNamedToolAndLeaveTheToolListAsItWas()
    {
        // Adding a discovered tool to the list changes the request's start, and the provider's cache
        // misses on everything after it; the stand-in runs it with the list unchanged.
        await using var fixture = await Fixture.CreateAsync();
        fixture.Tools.OfferProcessRun = true;
        fixture.Tools.OfferCallTool = true;
        await fixture.SetPolicyAsync("Allow", toolName: "process_run");
        // The stand-in is offered only outside a compact window.
        await fixture.SetConnectionLimitsAsync(400_000, 10_000);
        await fixture.SubmitAsync(new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Run command"));
        var first = await fixture.NextCallAsync();
        first.Request.Tools!.ShouldContain(tool => tool.Name == ToolRef.CallToolName);
        first.ToolCalls = [new ChatToolCall("call-1", ToolRef.CallToolName,
            "{\"name\":\"process_run\",\"arguments\":{\"command\":\"git status\"}}")];
        first.Answer.SetResult("");

        var second = await fixture.NextCallAsync();

        JsonElement.Parse(fixture.Tools.LastExecutionArguments!).GetProperty("command").GetString().ShouldBe("git status");
        second.Request.Tools!.Select(tool => tool.Name).ShouldBe(first.Request.Tools!.Select(tool => tool.Name));
        second.Request.ContextMessages!.ShouldContain(message => message.ToolCalls != null
            && message.ToolCalls.Any(call => call.Id == "call-1" && call.Name == ToolRef.CallToolName));
        second.Request.ContextMessages!.Single(message => message.ToolCallId == "call-1").ForModel.ShouldNotContain("could not be called");
        second.Answer.SetResult("Done.");
        await fixture.WaitAsync(run => run.Status == ChatRunStatus.Completed);
    }

    private sealed class TestWorkspaceChangeTracker : IWorkspaceChangeTracker
    {
        private readonly Queue<WorkspaceChangeSet> _queued = new();
        private readonly Dictionary<WorkspaceRunKey, WorkspaceChangeSet> _current = new();

        public void Enqueue(WorkspaceChangeSet changes) => _queued.Enqueue(changes);

        public Task BeginRunAsync(WorkspaceRunKey run, IReadOnlyList<ToolDirectoryGrant> grants, WorkspaceRunKey? parent,
            CancellationToken cancellationToken)
        {
            if (!_current.ContainsKey(run))
                _current[run] = _queued.TryDequeue(out var changes) ? changes : WorkspaceChangeSet.Empty;
            return Task.CompletedTask;
        }

        public Task RecordIntentAsync(WorkspaceRunKey run, ToolDescriptor tool, string arguments, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task UpdateGrantsAsync(WorkspaceRunKey run, IReadOnlyList<ToolDirectoryGrant> grants, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task RecordEffectAsync(WorkspaceRunKey run, ToolDescriptor tool, string arguments, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<WorkspaceChangeSet> SnapshotAsync(WorkspaceRunKey run, CancellationToken cancellationToken) =>
            Task.FromResult(_current.GetValueOrDefault(run, WorkspaceChangeSet.Empty));

        public Task<Guid?> CaptureUndoAsync(WorkspaceRunKey run, WorkspaceChangeSet changes,
            CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task CompleteRunAsync(WorkspaceRunKey run, CancellationToken cancellationToken)
        {
            _current.Remove(run);
            return Task.CompletedTask;
        }
    }

    private sealed class TestTools : IToolSessionFactory, IToolSession
    {
        // A stand-in server answers in the stored result format, so it needs the codec itself.
        private readonly ToolResultCodec _codec = new(new ToolResultModelProjector());
        private int _callCount;
        private int _activeReads;
        private int _mostReadsAtOnce;
        private int _changingCallOverlappedRead;
        public int CallCount => _callCount;

        /// <summary>The most declared read-only calls that were in flight at the same moment.</summary>
        public int MostReadsAtOnce => _mostReadsAtOnce;
        public bool ChangingCallOverlappedRead => Volatile.Read(ref _changingCallOverlappedRead) != 0;

        /// <summary>Set to offer a built-in read-only tool, which may run alongside the other reads of its batch.</summary>
        public bool OfferReads { get; set; }

        private static readonly AgentTool ReadTextFile = new(
            new ChatToolDefinition("mcp_built_in__read_text_file", "Read", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_built_in__read_text_file", "read_text_file", "Read", JsonSerializer.Deserialize<JsonElement>("{}"))
                with { Annotations = new ToolAnnotations(null, true, false, true, false) },
            DefaultMcpServer.Id, "read_text_file", "schema");
        public int OpenCount { get; private set; }
        private static readonly AgentTool SandboxedProcess = new(
            new ChatToolDefinition("mcp_built_in__process_run_sandboxed", "Run", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_built_in__process_run_sandboxed", "process_run_sandboxed", "Run", JsonSerializer.Deserialize<JsonElement>("{}")),
            DefaultMcpServer.Id, "process_run_sandboxed", "schema");

        // The unsandboxed command runner: the built-in tool that still asks before every call.
        private static readonly AgentTool OrdinaryProcess = new(
            new ChatToolDefinition("mcp_built_in__process_run", "Run", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_built_in__process_run", "process_run", "Run", JsonSerializer.Deserialize<JsonElement>("{}")),
            DefaultMcpServer.Id, "process_run", "schema");

        private static readonly AgentTool ScriptRun = new(
            new ChatToolDefinition("mcp_built_in__cs_run", "Run script", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_built_in__cs_run", "cs_run", "Run script", JsonSerializer.Deserialize<JsonElement>("{}")),
            DefaultMcpServer.Id, "cs_run", "schema");

        private static readonly AgentTool ExternalRead = new(
            new ChatToolDefinition("mcp_external__inspect", "Inspect", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_external__inspect", "inspect", "Inspect", JsonSerializer.Deserialize<JsonElement>("{}"))
                with { Annotations = new ToolAnnotations(null, true, false, true, false) },
            ExternalServer.Id, "inspect", "schema");

        /// <summary>
        /// The output schema the real server declares for trigger_wait, not an empty stand-in. This
        /// turn writes an interrupted answer itself, so only the declared schema can say whether that
        /// answer is still the tool's result: a field added to the result later is required here and
        /// missing there.
        /// </summary>
        public static readonly JsonElement TriggerWaitSchema =
            new TriggerWaitTool(new NeverCalledWaiter(), new BuiltInToolReply()).Create().ProtocolTool.OutputSchema!.Value;

        /// <summary>The schema is read from the tool; no test ever reaches this waiter.</summary>
        private sealed class NeverCalledWaiter : ITriggerWaiter
        {
            public Task<TriggerWaitResult> WaitAsync(TriggerCondition[] conditions, int timeoutMs,
                IProgress<TriggerProgress>? progress, CancellationToken cancellationToken) =>
                throw new InvalidOperationException("Only the declared schema was wanted.");
        }

        private static readonly AgentTool TriggerWait = new(
            new ChatToolDefinition("mcp_built_in__trigger_wait", "Wait for trigger", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_built_in__trigger_wait", "trigger_wait", "Wait for trigger", JsonSerializer.Deserialize<JsonElement>("{}"))
                with { OutputSchema = TriggerWaitSchema },
            DefaultMcpServer.Id, "trigger_wait", "schema");

        public bool OfferProcessRun { get; set; }
        public bool OfferCSharp { get; set; }
        public bool OfferExternalReads { get; set; }
        public bool OfferTrigger { get; set; }
        public bool OfferProcessWait { get; set; }
        public bool OfferSubtasks { get; set; }
        public ISubtaskRuns? Subtasks { get; set; }
        public string? SubtaskId { get; private set; }
        public TaskCompletionSource SubtaskRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SubtaskWaitStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SubtaskStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SubtaskCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private static AgentTool SubtaskTool(string name, bool readOnly) => new(
            new ChatToolDefinition("mcp_app__" + name, name, JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_app__" + name, name, name, JsonSerializer.Deserialize<JsonElement>("{}"))
                with { Annotations = new ToolAnnotations(null, readOnly, false, readOnly, false) },
            AppMcpServer.Id, name, "schema");
        private static readonly AgentTool ProcessWait = new(
            new ChatToolDefinition("mcp_built_in__process_wait", "Wait for command", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_built_in__process_wait", "process_wait", "Wait", JsonSerializer.Deserialize<JsonElement>("{}"))
                with { Annotations = new ToolAnnotations(null, true, false, true, false) },
            DefaultMcpServer.Id, "process_wait", "schema");
        public string? LastExecutionArguments { get; private set; }

        /// <summary>
        /// Stands in for the real ask_user: same server, same name, and it reaches the person the
        /// same way — through the broker — so the run's side of a question is exercised here rather
        /// than only inside the tool that asks it. Offered only to a test that set a broker, so
        /// every other test still sees the one tool it was written against.
        /// </summary>
        private static readonly AgentTool AskUser = new(
            new ChatToolDefinition("mcp_app__ask_user", "Ask", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_app__ask_user", "ask_user", "Ask", JsonSerializer.Deserialize<JsonElement>("{}")),
            AppMcpServer.Id, "ask_user", "schema");

        /// <summary>Stands in for app_run_skill, offered only to a test that set <see cref="OfferRunSkill"/>.</summary>
        private static readonly AgentTool RunSkill = new(
            new ChatToolDefinition("mcp_app__run_skill", "Run a skill", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_app__run_skill", "run_skill", "Run a skill", JsonSerializer.Deserialize<JsonElement>("{}")),
            AppMcpServer.Id, "run_skill", "schema");

        public bool OfferRunSkill { get; set; }
        public bool OfferPlan { get; set; }

        /// <summary>Set to give the stand-in plan an unchecked criterion and steps already done.</summary>
        public bool PlanCriteria { get; set; }

        /// <summary>Stands in for plan_update, offered only to a test that set <see cref="OfferPlan"/>.</summary>
        private static readonly AgentTool PlanUpdate = new(
            new ChatToolDefinition("mcp_app__plan_update", "Plan", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic("mcp_app__plan_update", "plan_update", "Plan", JsonSerializer.Deserialize<JsonElement>("{}")),
            AppMcpServer.Id, "plan_update", "schema");
        public bool OfferToolSearch { get; set; }
        public bool OfferCallTool { get; set; }

        private static readonly AgentTool CallTool = new(
            new(ToolRef.CallToolName, "Call a discovered tool", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic(ToolRef.CallToolName, "call_tool", "Call a discovered tool", JsonSerializer.Deserialize<JsonElement>("{}")),
            AppMcpServer.Id, "call_tool", "schema");

        private static readonly AgentTool ToolSearch = new(
            new(ToolRef.ToolSearchName, "Discover permitted tools", JsonSerializer.Deserialize<JsonElement>("{}")),
            ToolDescriptor.Basic(ToolRef.ToolSearchName, "tool_search", "Discover permitted tools", JsonSerializer.Deserialize<JsonElement>("{}")),
            AppMcpServer.Id, "tool_search", "schema");

        /// <summary>The arguments of every run_skill call, in order.</summary>
        public List<string> SkillRuns { get; } = [];

        public IReadOnlyList<AgentTool> Tools =>
            [SandboxedProcess, .. OfferProcessRun ? [OrdinaryProcess] : Array.Empty<AgentTool>(), .. OfferCSharp ? [ScriptRun] : Array.Empty<AgentTool>(), .. OfferExternalReads ? [ExternalRead] : Array.Empty<AgentTool>(),
                .. OfferTrigger ? [TriggerWait] : Array.Empty<AgentTool>(),
                .. OfferProcessWait ? [ProcessWait] : Array.Empty<AgentTool>(),
                .. OfferSubtasks ? [SubtaskTool("spawn_subtask", false), SubtaskTool("subtask_wait", true), SubtaskTool("subtask_stop", false)] : Array.Empty<AgentTool>(),
                .. Broker is null ? Array.Empty<AgentTool>() : [AskUser], .. OfferRunSkill ? [RunSkill] : Array.Empty<AgentTool>(),
                .. OfferToolSearch ? [ToolSearch] : Array.Empty<AgentTool>(), .. OfferCallTool ? [CallTool] : Array.Empty<AgentTool>(), .. OfferPlan ? [PlanUpdate] : Array.Empty<AgentTool>(),
                .. OfferReads ? [ReadTextFile] : Array.Empty<AgentTool>()];

        /// <summary>Set to route an ask_user call to the run that is waiting on it.</summary>
        public IUserPromptBroker? Broker { get; set; }

        /// <summary>The last response a question came back with, for the test to inspect.</summary>
        public UserPromptResponse? LastResponse { get; private set; }
        public IReadOnlyList<ToolDirectoryGrant> Grants { get; private set; } = [];
        public IReadOnlySet<Guid> Servers { get; private set; } = new HashSet<Guid>();
        public ToolRunContext? Run { get; private set; }
        /// <summary>Servers the session reports as left out because they could not start.</summary>
        public IReadOnlyList<ToolServerFailure> Failures { get; set; } = [];

        /// <summary>Set to make opening the session fail, as a server start that times out once did.</summary>
        public Exception? OpenFailure { get; set; }

        public Task<IToolSession> OpenAsync(IReadOnlyList<ToolDirectoryGrant> directoryGrants, IReadOnlySet<Guid> servers,
            ToolRunContext run, CancellationToken cancellationToken)
        {
            if (OpenFailure is { } failure) return Task.FromException<IToolSession>(failure);
            OpenCount++;
            Grants = directoryGrants;
            Servers = servers;
            Run = run;
            return Task.FromResult<IToolSession>(this);
        }
        public string ValidateArguments(AgentTool tool, string arguments) => arguments;
        /// <summary>Set to make the next call hang until its own policy timeout cancels it.</summary>
        public bool HangNextCall { get; set; }

        /// <summary>Set to make the next call work — and say so — for this long before answering.</summary>
        public TimeSpan ReportNextCallFor { get; set; }

        public async Task<ToolCallResult> CallAsync(AgentTool tool, string arguments, IProgress<ToolProgress>? progress, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            if (OfferSubtasks && Subtasks is { } subtasks && Run is { } owner)
            {
                object? result = null;
                if (tool.OriginalName == "spawn_subtask")
                {
                    var handle = subtasks.Start(owner, "policy", async (_, token) =>
                    {
                        SubtaskStarted.TrySetResult();
                        try { await SubtaskRelease.Task.WaitAsync(token); }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            SubtaskCancelled.TrySetResult();
                            throw;
                        }
                        return new SubtaskCompletion(new("policy", "Verified policy", "Test", 1, 0, 0, true, null,
                            [], [new("focused check", "Passed")], []), []);
                    });
                    SubtaskId = handle.TaskId;
                    result = handle;
                }
                else if (tool.OriginalName is "subtask_wait" or "subtask_stop")
                {
                    var input = JsonSerializer.Deserialize<JsonElement>(arguments);
                    var ids = input.GetProperty("taskIds").EnumerateArray().Select(id => id.GetString()!).ToArray();
                    SubtaskWaitStarted.TrySetResult();
                    result = tool.OriginalName == "subtask_stop" ? await subtasks.StopAsync(owner, ids, cancellationToken)
                        : await subtasks.WaitAsync(owner, ids, true,
                            input.TryGetProperty("waitTimeoutMs", out var timeout) ? timeout.GetInt32() : 60000,
                            null, cancellationToken);
                }
                if (result is not null)
                    return _codec.Read(JsonSerializer.Serialize(new { structuredContent = result }, JsonSerializerOptions.Web));
            }
            if (tool.Descriptor.Annotations?.ReadOnlyHint == true && tool.OriginalName != "process_wait")
            {
                var active = Interlocked.Increment(ref _activeReads);
                for (var most = _mostReadsAtOnce; active > most; most = _mostReadsAtOnce)
                    Interlocked.CompareExchange(ref _mostReadsAtOnce, active, most);
                try
                {
                    var delay = JsonSerializer.Deserialize<JsonElement>(arguments).TryGetProperty("delayMs", out var value)
                        ? value.GetInt32()
                        : 300;
                    await Task.Delay(delay, cancellationToken);
                }
                finally
                {
                    Interlocked.Decrement(ref _activeReads);
                }
                return _codec.Read("{\"structuredContent\":{\"content\":\"text\"}}");
            }
            if (tool.OriginalName is "process_run_sandboxed" or "process_wait" && Volatile.Read(ref _activeReads) > 0)
                Interlocked.Exchange(ref _changingCallOverlappedRead, 1);
            if (tool.OriginalName is "process_run_sandboxed" or "process_run" or "process_wait" or "cs_run" or "trigger_wait") LastExecutionArguments = arguments;
            if (tool.OriginalName == "tool_search")
                return _codec.Read("{\"structuredContent\":{\"tools\":[{\"name\":\"mcp_built_in__process_run_sandboxed\","
                    + "\"description\":\"Read files through a shell command\"}],\"guidance\":\"Use an offered definition from the current request.\"}}");
            if (tool.OriginalName == "plan_update" && PlanCriteria)
                return _codec.Read("{\"structuredContent\":{\"plan\":{\"title\":\"Fix\",\"steps\":[{\"title\":\"Study\","
                    + "\"status\":\"Completed\",\"progress\":100}],\"updatedAt\":\"2026-10-15T09:00:00Z\","
                    + "\"criteria\":[{\"text\":\"The parser tests pass\"}]},\"percent\":100,\"completed\":1,\"total\":1,\"guidance\":\"\"}}");
            if (tool.OriginalName == "plan_update")
                return _codec.Read("{\"structuredContent\":{\"plan\":{\"title\":\"Fix\",\"steps\":[{\"title\":\"Study\","
                    + "\"weight\":2,\"status\":\"InProgress\",\"progress\":40},{\"title\":\"Build\",\"weight\":3}],"
                    + "\"updatedAt\":\"2026-10-15T09:00:00Z\"},\"percent\":16,\"completed\":0,\"total\":2,\"guidance\":\"\"}}");
            if (tool.OriginalName == "run_skill")
            {
                SkillRuns.Add(arguments);
                return _codec.Read("{\"structuredContent\":{\"status\":\"Completed\",\"output\":{\"kind\":\"playbook\","
                    + "\"instructions\":\"1. Summarize the chat.\"}}}");
            }
            if (tool.OriginalName == "ask_user" && Broker is { } broker && Run is { } run)
            {
                LastResponse = await broker.AskAsync(run,
                    new UserPromptRequest([new UserPromptQuestion("scope", "How far?", "Scope",
                        [new UserPromptOption("Narrow", null), new UserPromptOption("Wide", null)], false, true)]),
                    TimeSpan.FromSeconds(30), cancellationToken);
                return _codec.Read("{\"structuredContent\":{\"outcome\":\""
                    + LastResponse.Outcome.ToString().ToLowerInvariant() + "\"}}");
            }

            if (HangNextCall)
            {
                HangNextCall = false;
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (ReportNextCallFor > TimeSpan.Zero)
            {
                var until = Environment.TickCount64 + (long)ReportNextCallFor.TotalMilliseconds;
                ReportNextCallFor = TimeSpan.Zero;
                while (Environment.TickCount64 < until)
                {
                    await Task.Delay(100, cancellationToken);
                    progress?.Report(new ToolProgress(1, 4, "still working"));
                }
            }

            return _codec.Read("{\"structuredContent\":{\"exitCode\":0}}");
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
