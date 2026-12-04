namespace AI.Contracts.Settings;

public sealed record BackgroundAssistantStatus(bool Enabled, IReadOnlyList<AssistantSuggestion> Suggestions,
    int? UserIdleSeconds = null);

public sealed record UserActivityReport(Guid ClientId, long Sequence, bool Active);

public sealed record AssistantSuggestion(Guid Id, string Title, string Message, AssistantSuggestionAction Action,
    Guid ProjectId, Guid? ChatId = null, Guid? BranchId = null, Guid? ConnectionId = null,
    Guid? ReminderId = null, Guid? PromptId = null);

public enum AssistantSuggestionAction { None, OpenChat, Resume, OpenConnection, OpenQuestion }
