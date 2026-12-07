namespace AI.Application.Chat;

using System.Text.Json;
using AI.Domain.Chats;

public sealed record ChatCompletionRequest(
    string BaseUrl,
    string Model,
    string? ApiKey,
    string Message,
    Guid? CredentialProfileId = null,
    IReadOnlyList<ChatCompletionMessage>? ContextMessages = null,
    IReadOnlyList<ChatToolDefinition>? Tools = null, ChatKind Kind = default, JsonElement? KindState = null,
    int KindStateVersion = 1, Guid? ProjectId = null,
    // The team's state as the turn starts, for a team lead's run; see docs/34-asides-and-team-messages.md.
    string? TeamStatus = null,
    string? ReasoningEffort = null,
    // Groups requests whose prefixes overlap, so a provider routes them to the same prompt cache;
    // see docs/39-subtask-context-inheritance.md.
    string? PromptCacheKey = null,
    string? InvokedSkillId = null,
    IReadOnlyList<string>? SkillTargetPaths = null,
    string? InvokedSkillArguments = null);
