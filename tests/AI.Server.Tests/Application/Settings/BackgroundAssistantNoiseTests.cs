namespace AI.Application.Tests.Settings;

using System.Net;
using System.Text.Json;
using AI.Application.Chats;
using AI.Application.Notifications;
using AI.Application.Projects;
using AI.Application.Runs;
using AI.Application.Settings;
using AI.Application.Skills;
using AI.Application.Tools;
using AI.Application.Users;
using AI.Contracts.Chats;
using AI.Contracts.Plans;
using AI.Contracts.Runs;
using AI.Contracts.Settings;
using AI.Contracts.Workspace;
using AI.Domain.Users;
using Moq;
using Shouldly;
using Xunit;

/// <summary>
/// The background assistant should stay quiet about ordinary work. These tests prove the noise
/// filter: a completed run that only changed files never reaches the model, a single transient
/// connection failure is not reviewed until it repeats, an incident already judged is not
/// reviewed again, and an explicit "none" action produces no card.
/// </summary>
public sealed class BackgroundAssistantNoiseTests
{
    private static readonly Guid ProjectId = Guid.NewGuid();
    private static readonly Guid ChatId = Guid.NewGuid();
    private static readonly Guid AssistantChatId = Guid.NewGuid();
    private static readonly Guid AnswerId = Guid.NewGuid();
    private static readonly Guid ConnectionId = Guid.NewGuid();

    [Fact]
    public async Task QuietCompletedRunsWhileNobodyIsActiveBecomeOneAwayDigest()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            session.Assistant.ObserveRun(Generating(), Completed(Changes(2)), session.Chat());
            var status = await session.Assistant.GetAsync(TestContext.Current.CancellationToken);

            var digest = status.Digest.ShouldNotBeNull();
            var item = digest.Items.ShouldHaveSingleItem();
            item.ChangedFiles.ShouldBe(2);
            item.ChatId.ShouldBe(ChatId);
            item.BranchId.ShouldBe(ChatId);
            item.Title.ShouldBe("Background assistant");
            session.Submissions.ShouldBe(0);
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task QuietCompletedRunsWhileThePersonIsActiveStayOutOfTheDigest()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            session.Assistant.ReportUserActivity(new UserActivityReport(Guid.NewGuid(), 1, true));
            session.Assistant.ObserveRun(Generating(), Completed(Changes(2)), session.Chat());

            var status = await session.Assistant.GetAsync(TestContext.Current.CancellationToken);
            status.Digest.ShouldBeNull();
            session.Submissions.ShouldBe(0);
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ARunRecoveredAtStartupIsNotAddedToTheDigest()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            // No previous snapshot means the run was recovered when the Host started.
            session.Assistant.ObserveRun(null, Completed(Changes(2)), session.Chat());

            var status = await session.Assistant.GetAsync(TestContext.Current.CancellationToken);
            status.Digest.ShouldBeNull();
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ASecondCompletionOnTheSameBranchUpdatesItsDigestLine()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            session.Assistant.ObserveRun(Generating(), Completed(Changes(1)), session.Chat());
            session.Assistant.ObserveRun(Generating(), Completed(Changes(3)), session.Chat());

            var status = await session.Assistant.GetAsync(TestContext.Current.CancellationToken);
            var digest = status.Digest.ShouldNotBeNull();
            digest.Items.ShouldHaveSingleItem().ChangedFiles.ShouldBe(3);
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ClosingTheDigestRemovesItAndALaterAwayPeriodStartsANewOne()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            session.Assistant.ObserveRun(Generating(), Completed(Changes(1)), session.Chat());
            var first = (await session.Assistant.GetAsync(TestContext.Current.CancellationToken)).Digest.ShouldNotBeNull();

            session.Assistant.AcknowledgeDigest(first.Id).ShouldBeTrue();
            session.Assistant.AcknowledgeDigest(first.Id).ShouldBeFalse();
            (await session.Assistant.GetAsync(TestContext.Current.CancellationToken)).Digest.ShouldBeNull();

            session.Assistant.ObserveRun(Generating(), Completed(Changes(1)), session.Chat());
            var second = (await session.Assistant.GetAsync(TestContext.Current.CancellationToken)).Digest.ShouldNotBeNull();
            second.Id.ShouldNotBe(first.Id);
            second.Items.ShouldHaveSingleItem();
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ACompletedRunThatOnlyChangedFilesIsNotReviewed()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            session.Assistant.ObserveRun(null, Completed(new WorkspaceChangeSet(
                [new FileChange(ChangedPath("Program.cs"), FileChangeKind.Modified, 1, 1)], 1, 1)), session.Chat());
            session.Assistant.ReportUserActivity(new UserActivityReport(Guid.NewGuid(), 1, true));
            await Task.Delay(1_500, TestContext.Current.CancellationToken);

            session.Submissions.ShouldBe(0);
            (await session.Assistant.GetAsync(TestContext.Current.CancellationToken)).Suggestions.ShouldBeEmpty();
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ACompletedRunWithAnOpenPlanIsReviewed()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            var headId = Guid.NewGuid();
            var plan = new ChatPlan("Plan", [new ChatPlanStep("Step", Status: ChatPlanStepStatus.Pending)],
                DateTimeOffset.UnixEpoch);
            var chat = session.Chat(headId, plan);
            session.Assistant.ObserveRun(null, Completed(headMessageId: headId), chat);
            session.Assistant.ReportUserActivity(new UserActivityReport(Guid.NewGuid(), 1, true));

            await session.WaitForSubmissionsAsync(1);
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ASingleTransientConnectionFailureIsNotReviewed()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            var observation = session.Assistant.Observe();
            session.Assistant.Record(session.Connection, observation, ProjectId, ChatId,
                new HttpRequestException("Unavailable", null, HttpStatusCode.ServiceUnavailable));
            session.Assistant.ReportUserActivity(new UserActivityReport(Guid.NewGuid(), 1, true));
            await Task.Delay(1_500, TestContext.Current.CancellationToken);

            session.Submissions.ShouldBe(0);
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ARepeatedConnectionFailureIsReviewed()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            var observation = session.Assistant.Observe();
            session.Assistant.ReportUserActivity(new UserActivityReport(Guid.NewGuid(), 1, true));
            for (var attempt = 0; attempt < 3; attempt++)
                session.Assistant.Record(session.Connection, observation, ProjectId, ChatId,
                    new HttpRequestException("Unavailable", null, HttpStatusCode.ServiceUnavailable));

            await session.WaitForSubmissionsAsync(1);
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task AnAuthenticationRefusalIsReviewedAtOnce()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            var observation = session.Assistant.Observe();
            session.Assistant.ReportUserActivity(new UserActivityReport(Guid.NewGuid(), 1, true));
            session.Assistant.Record(session.Connection, observation, ProjectId, ChatId,
                new HttpRequestException("Unauthorized", null, HttpStatusCode.Unauthorized));

            await session.WaitForSubmissionsAsync(1);
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task TheSameInterruptionIsReviewedOnlyOnce()
    {
        var session = new Session(answerByObservation: true);
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            session.Assistant.ObserveRun(null, Interrupted(), session.Chat());
            session.Assistant.ReportUserActivity(new UserActivityReport(Guid.NewGuid(), 1, true));
            await session.WaitForSuggestionsAsync(1);

            session.Assistant.ObserveRun(null, Interrupted(), session.Chat());
            await Task.Delay(1_500, TestContext.Current.CancellationToken);

            session.Submissions.ShouldBe(1);
            (await session.Assistant.GetAsync(TestContext.Current.CancellationToken)).Suggestions.ShouldHaveSingleItem();
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ANoneActionProducesNoCardAndNoValidationIssue()
    {
        var session = new Session();
        using var scope = session.Users.Enter(UserId.Local);
        try
        {
            session.Submit = (assistant, observationId) =>
            {
                var run = new ToolRunContext(ProjectId, AssistantChatId, AssistantChatId, true,
                    BackgroundAssistantChatKindPolicy.AssistantKind);
                // The review is only active while the submission callback runs: the worker clears
                // it as soon as SubmitAsync returns. Stage the proposal right there, so the test
                // never depends on that window.
                var submission = assistant.StageSuggestions(run,
                [
                    new AssistantReviewProposal(observationId, "Nothing to report", "Ordinary result.", "none")
                ]);
                session.Staged.SetResult(submission);
            };
            session.Assistant.ObserveRun(null, Interrupted(), session.Chat());
            session.Assistant.ReportUserActivity(new UserActivityReport(Guid.NewGuid(), 1, true));

            var staged = await session.Staged.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            staged.Accepted.ShouldBeTrue();
            staged.Count.ShouldBe(0);
            staged.Issues.ShouldBeEmpty();
            await session.WaitForSuggestionsAsync(0);
        }
        finally { await session.Assistant.StopAsync(CancellationToken.None); }
    }

    private static ChatRunSnapshot Generating() =>
        new(ProjectId, ChatId, ChatId, ChatRunStatus.Generating, string.Empty, [], false, null, 0);

    // The Host keeps changed paths that are absolute on the running platform, so the fixture must
    // be built the way the platform spells one: C:\repo\... on Windows, /repo/... on Unix.
    private static string ChangedPath(string name) => Path.Combine(Path.GetTempPath(), "repo", name);

    private static WorkspaceChangeSet Changes(int files) =>
        new(Enumerable.Range(0, files).Select(index => new FileChange(ChangedPath($"File{index}.cs"), FileChangeKind.Modified, 1, 1)).ToArray(),
            files, files);

    private static ChatRunSnapshot Completed(WorkspaceChangeSet? changes = null, Guid? headMessageId = null) =>
        new(ProjectId, ChatId, ChatId, ChatRunStatus.Completed, string.Empty, [], true, null, 1,
            HeadMessageId: headMessageId, WorkspaceChanges: changes);

    private static ChatRunSnapshot Interrupted() => new(ProjectId, ChatId, ChatId, ChatRunStatus.Interrupted,
        string.Empty, [], false, "Interrupted", 1, RecoveryActions: [RunRecoveryAction.Resume]);

    private sealed class Session
    {
        private string? _answer;

        public Session(bool answerByObservation = false)
        {
            var settings = new Mock<IGlobalSettingsRepository>();
            settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new GlobalSettings([Connection], [], []));
            var chats = new Mock<IChatService>();
            chats.Setup(service => service.CreateAsync(ProjectId, It.IsAny<CreateChatRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Chat());
            chats.Setup(service => service.GetTranscriptAsync(ProjectId, AssistantChatId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Chat());

            Assistant = new BackgroundAssistant(settings.Object, Users, Users,
                Mock.Of<IAppDataChangeSignal>(), chats.Object, () => Dispatcher.Object, new ConnectionChoice(),
                new FixedClock(), new BuiltInSkillCatalog(), new AssistantReviewAnswer());

            Dispatcher.Setup(item => item.GetSnapshotAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<ChatRunSnapshot>());
            Dispatcher.Setup(item => item.SubscribeAsync(It.IsAny<CancellationToken>()))
                .Returns(() => Frames(AssistantCompleted()));
            Dispatcher.Setup(item => item.SubmitAsync(ProjectId, AssistantChatId,
                    It.IsAny<SubmitChatMessageRequest>(), It.IsAny<CancellationToken>()))
                .Callback<Guid, Guid, SubmitChatMessageRequest, CancellationToken>((_, _, request, _) =>
                {
                    Interlocked.Increment(ref _submissions);
                    using var input = JsonDocument.Parse(request.Content);
                    var observationId = input.RootElement.GetProperty("observations")[0].GetProperty("id").GetGuid();
                    _answer = answerByObservation
                        ? $"{{\"suggestions\":[{{\"observationId\":\"{observationId}\",\"title\":\"Resume\",\"message\":\"A saved run is available.\",\"action\":\"resume\"}}]}}"
                        : "{\"suggestions\":[]}";
                    Submit?.Invoke(Assistant, observationId);
                })
                .ReturnsAsync(AssistantCompleted());
        }

        private int _submissions;
        public int Submissions => Volatile.Read(ref _submissions);
        public TaskCompletionSource<AssistantSuggestionSubmission> Staged { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public AmbientUserContext Users { get; } = new();
        public Mock<IChatRunDispatcher> Dispatcher { get; } = new();
        public ConnectionSettings Connection { get; } = new(ConnectionId, "Test", "http://localhost", "model",
            Enabled: true, IsDefault: true, HasCredential: false);
        public Action<IBackgroundAssistant, Guid>? Submit { get; set; }
        public BackgroundAssistant Assistant { get; }

        public ChatDetails Chat(Guid? headMessageId = null, ChatPlan? plan = null)
        {
            var messages = new List<ChatMessageView>
            {
                new(Guid.NewGuid(), null, "User", "Do the task", DateTimeOffset.UnixEpoch),
                new(AnswerId, null, "Assistant", _answer ?? "Review complete.", DateTimeOffset.UnixEpoch)
            };
            if (headMessageId is { } id && plan is not null)
                messages.Add(new ChatMessageView(id, messages[^1].Id, "Tool", "{}", DateTimeOffset.UnixEpoch, Plan: plan));
            return new ChatDetails(AssistantChatId, ProjectId, "Background assistant", DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch, 3, ConnectionId, messages,
                [new ChatBranchView(AssistantChatId, messages[^1].Id, "Main")]);
        }

        public async Task WaitForSubmissionsAsync(int expected)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (Submissions >= expected) return;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            throw new ShouldAssertException($"Expected at least {expected} submission(s), saw {Submissions}.");
        }

        public async Task WaitForSuggestionsAsync(int expected)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var status = await Assistant.GetAsync(TestContext.Current.CancellationToken);
                if (status.Suggestions.Count >= expected) return;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            var last = await Assistant.GetAsync(TestContext.Current.CancellationToken);
            throw new ShouldAssertException($"Expected at least {expected} suggestion(s), saw {last.Suggestions.Count}.");
        }

        private static async IAsyncEnumerable<IReadOnlyList<ChatRunSnapshot>> Frames(ChatRunSnapshot snapshot)
        {
            await Task.Yield();
            yield return [snapshot];
        }

        private static ChatRunSnapshot AssistantCompleted() => new(ProjectId, AssistantChatId, AssistantChatId,
            ChatRunStatus.Completed, string.Empty, [], true, null, 2, HeadMessageId: AnswerId);
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 4, 9, 43, 0, TimeSpan.Zero);
    }
}
