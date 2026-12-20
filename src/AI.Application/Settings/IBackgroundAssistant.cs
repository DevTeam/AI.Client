namespace AI.Application.Settings;

using Contracts.Settings;
using Contracts.Runs;
using Contracts.Chats;
using Tools;

public interface IBackgroundAssistant
{
    Task<BackgroundAssistantStatus> GetAsync(CancellationToken cancellationToken);
    void ReportUserActivity(UserActivityReport activity);
    /// <summary>Closes the away digest the client has read; true when it was still the current one.</summary>
    bool AcknowledgeDigest(Guid digestId);
    bool IsUserAvailableForReview();
    AssistantSuggestionSubmission StageSuggestions(ToolRunContext run, IReadOnlyList<AssistantReviewProposal?> suggestions);
    long Observe();
    void Record(ConnectionSettings connection, long observation, Guid projectId, Guid chatId, HttpRequestException? failure);
    void ObserveRun(ChatRunSnapshot? previous, ChatRunSnapshot current, ChatDetails? chat);
    void SettingsChanged(bool enabled);
    Task StopAsync(CancellationToken cancellationToken);
}

public sealed record AssistantSuggestionSubmission(bool Accepted, int Count, IReadOnlyList<AssistantSuggestionIssue> Issues);
public sealed record AssistantSuggestionIssue(int? Index, Guid? ObservationId, string Reason);
