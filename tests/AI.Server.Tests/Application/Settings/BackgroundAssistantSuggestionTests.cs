namespace AI.Application.Tests.Settings;

using AI.Application.Chats;
using AI.Application.Notifications;
using AI.Application.Projects;
using AI.Application.Runs;
using AI.Application.Settings;
using AI.Application.Skills;
using AI.Application.Tools;
using AI.Application.Users;
using AI.Contracts.Chats;
using AI.Contracts.Runs;
using AI.Contracts.Settings;
using AI.Domain.Users;
using Moq;
using Shouldly;
using Xunit;

/// <summary>
/// The assistant's answer travels a long way before it becomes a card: an observation is published,
/// a run is submitted, its transcript is read, and the answer is interpreted. In this session every
/// step worked except the last, where an answer wrapped in a Markdown fence was read as raw JSON —
/// the assistant looked silent although it had recommended something. These tests drive the real
/// observation → review → status path with the answer of that session.
/// </summary>
public sealed class BackgroundAssistantSuggestionTests
{
    private static readonly Guid ProjectId = Guid.NewGuid();
    private static readonly Guid ChatId = Guid.NewGuid();
    private static readonly Guid AssistantChatId = Guid.NewGuid();
    private static readonly Guid AnswerId = Guid.NewGuid();
    private static readonly Guid ConnectionId = Guid.NewGuid();

    [Fact]
    public async Task AFencedAnswerBecomesAVisibleSuggestion()
    {
        var suggestion = await ReviewAsync(answer => "```json\n" + answer + "\n```");

        suggestion.Title.ShouldBe("Прерванный тест grep_files можно продолжить");
        suggestion.Action.ShouldBe(AssistantSuggestionAction.Resume);
        suggestion.ChatId.ShouldBe(ChatId);
        suggestion.BranchId.ShouldBe(ChatId);
    }

    [Fact]
    public async Task APlainAnswerBecomesTheSameSuggestion()
    {
        var suggestion = await ReviewAsync(answer => answer);

        suggestion.Title.ShouldBe("Прерванный тест grep_files можно продолжить");
        suggestion.Action.ShouldBe(AssistantSuggestionAction.Resume);
    }

    [Fact]
    public async Task AValidatedSubmissionTakesPrecedenceOverTheFinalText()
    {
        var suggestion = await ReviewAsync(_ => "Review complete.", (assistant, observationId) =>
        {
            var run = new ToolRunContext(ProjectId, AssistantChatId, AssistantChatId, true,
                BackgroundAssistantChatKindPolicy.AssistantKind);
            var proposal = new AssistantReviewProposal(observationId, "Resume the interrupted run", "A saved run is available.", "resume");
            assistant.StageSuggestions(run with { Kind = default }, [proposal]).Accepted.ShouldBeFalse();
            assistant.StageSuggestions(run, [proposal with { ObservationId = Guid.NewGuid() }])
                .Issues.ShouldHaveSingleItem().Reason.ShouldContain("current review");
            assistant.StageSuggestions(run, [proposal with { Action = "openConnection" }])
                .Issues.ShouldHaveSingleItem().Reason.ShouldContain("unavailable");
            assistant.StageSuggestions(run, [proposal]).Accepted.ShouldBeTrue();
        });

        suggestion.Title.ShouldBe("Resume the interrupted run");
        suggestion.Action.ShouldBe(AssistantSuggestionAction.Resume);
    }

    /// <summary>The answer of that session: one recommendation to resume an interrupted chat.</summary>
    private static string Answer(Guid observationId) =>
        "{\"suggestions\":[{\"observationId\":\"" + observationId + "\",\"title\":\"Прерванный тест grep_files можно продолжить\"," +
        "\"message\":\"Чат остановлен из-за завершения приложения, продолжение доступно.\",\"action\":\"resume\"}]}";

    /// <summary>
    /// Publishes one resumable interruption, waits for the review, and returns the suggestion the
    /// status then offers. The dispatcher and the transcript stand in for the Host; the batching, the
    /// parsing and the action checks in between are the real code. The answer names the observation
    /// the Host just made up, exactly as the model saw it in its own input.
    /// </summary>
    private static async Task<AssistantSuggestion> ReviewAsync(Func<string, string> format,
        Action<IBackgroundAssistant, Guid>? submit = null)
    {
        var users = new AmbientUserContext();
        var settings = new Mock<IGlobalSettingsRepository>();
        var connection = new ConnectionSettings(ConnectionId, "Test", "http://localhost", "model",
            Enabled: true, IsDefault: true, HasCredential: false);
        settings.Setup(repository => repository.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GlobalSettings([connection], [], []));

        string? answer = null;
        var chats = new Mock<IChatService>();
        // The assistant has no chat yet on a first review, so it creates one.
        chats.Setup(service => service.CreateAsync(ProjectId, It.IsAny<CreateChatRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Chat(answer ?? string.Empty));
        chats.Setup(service => service.GetTranscriptAsync(ProjectId, AssistantChatId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Chat(answer ?? string.Empty));

        var dispatcher = new Mock<IChatRunDispatcher>();
        using var scope = users.Enter(UserId.Local);
        var assistant = new BackgroundAssistant(settings.Object, users, users,
            Mock.Of<IAppDataChangeSignal>(), chats.Object, () => dispatcher.Object, new ConnectionChoice(),
            new FixedClock(), new BuiltInSkillCatalog(), new AssistantReviewAnswer());
        dispatcher.Setup(item => item.GetSnapshotAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ChatRunSnapshot>());
        dispatcher.Setup(item => item.SubmitAsync(ProjectId, AssistantChatId,
                It.IsAny<SubmitChatMessageRequest>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid, SubmitChatMessageRequest, CancellationToken>((_, _, request, _) =>
            {
                // The model answers the observations it was given, so their id comes from this input.
                using var input = System.Text.Json.JsonDocument.Parse(request.Content);
                var observationId = input.RootElement.GetProperty("observations")[0].GetProperty("id").GetGuid();
                answer = format(Answer(observationId));
                submit?.Invoke(assistant, observationId);
            })
            .ReturnsAsync(Completed());
        dispatcher.Setup(item => item.SubscribeAsync(It.IsAny<CancellationToken>()))
            .Returns(() => Frames(Completed()));

        try
        {
            assistant.ObserveRun(null, Interrupted(), Chat(answer ?? string.Empty));
            (await assistant.GetAsync(CancellationToken.None)).Suggestions.ShouldBeEmpty();
            assistant.ReportUserActivity(new UserActivityReport(Guid.NewGuid(), 1, true));
            // The worker holds a batch for a moment before it reviews, so the status is polled.
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var status = await assistant.GetAsync(CancellationToken.None);
                if (status.Suggestions.Count > 0) return status.Suggestions.ShouldHaveSingleItem();
                await Task.Delay(100);
            }
            throw new ShouldAssertException("The review produced no suggestion.");
        }
        finally
        {
            await assistant.StopAsync(CancellationToken.None);
        }
    }

    private static async IAsyncEnumerable<IReadOnlyList<ChatRunSnapshot>> Frames(ChatRunSnapshot snapshot)
    {
        await Task.Yield();
        yield return [snapshot];
    }

    private static ChatRunSnapshot Completed() => new(ProjectId, AssistantChatId, AssistantChatId,
        ChatRunStatus.Completed, string.Empty, [], true, null, 2, HeadMessageId: AnswerId);

    private static ChatRunSnapshot Interrupted() => new(ProjectId, ChatId, ChatId, ChatRunStatus.Interrupted,
        string.Empty, [], false, "Interrupted", 1, RecoveryActions: [RunRecoveryAction.Resume]);

    // The assistant chat holds the answer the model gave; its head is that answer.
    private static ChatDetails Chat(string answer)
    {
        var messages = new List<ChatMessageView>
        {
            new(Guid.NewGuid(), null, "User", "{\"observations\":[]}", DateTimeOffset.UnixEpoch),
            new(AnswerId, null, "Assistant", answer, DateTimeOffset.UnixEpoch)
        };
        return new ChatDetails(AssistantChatId, ProjectId, "Background assistant", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, 3, ConnectionId, messages,
            [new ChatBranchView(AssistantChatId, AnswerId, "Main")]);
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 4, 9, 43, 0, TimeSpan.Zero);
    }
}
