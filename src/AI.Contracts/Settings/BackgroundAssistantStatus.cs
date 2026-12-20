namespace AI.Contracts.Settings;

public sealed record BackgroundAssistantStatus(bool Enabled, IReadOnlyList<AssistantSuggestion> Suggestions,
    int? UserIdleSeconds = null, AssistantDigest? Digest = null);

/// <summary>
/// What quiet work happened while nobody was at the app: one element instead of a card per run.
/// The person sees the whole digest at once when they come back, and closes it with its id.
/// </summary>
public sealed record AssistantDigest(Guid Id, IReadOnlyList<AssistantDigestItem> Items, DateTimeOffset StartedAt);

/// <summary>One finished task in the away digest, with what it left behind.</summary>
public sealed record AssistantDigestItem(Guid ProjectId, string Title, int ChangedFiles, DateTimeOffset At,
    Guid? ChatId = null, Guid? BranchId = null, string? BranchName = null);

/// <summary>Closes the digest this client has just read; a later away period starts a new one.</summary>
public sealed record AssistantDigestAck(Guid Id);

public sealed record UserActivityReport(Guid ClientId, long Sequence, bool Active);

public sealed record AssistantSuggestion(Guid Id, string Title, string Message, AssistantSuggestionAction Action,
    Guid ProjectId, Guid? ChatId = null, Guid? BranchId = null, Guid? ConnectionId = null,
    Guid? ReminderId = null, Guid? PromptId = null);

public enum AssistantSuggestionAction { None, OpenChat, Resume, OpenConnection, OpenQuestion }
