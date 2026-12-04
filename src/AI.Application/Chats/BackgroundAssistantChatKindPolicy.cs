namespace AI.Application.Chats;

using System.Text.Json;
using AI.Application.Settings;
using AI.Application.Skills;
using AI.Contracts.Chats;
using AI.Contracts.Settings;
using AI.Domain.Chats;
using Pure.DI;

public sealed class BackgroundAssistantChatKindPolicy : IChatKindPolicy
{
    public static readonly ChatKind AssistantKind = new("background-assistant");
    public const string ReviewSkillId = "app-review-observations";
    private readonly Func<IBackgroundAssistant> _assistant;

    public BackgroundAssistantChatKindPolicy([Tag("built-in")] ISkillCatalog catalog, Func<IBackgroundAssistant> assistant)
    {
        _assistant = assistant;
        var skill = catalog.GetById(ReviewSkillId)
            ?? throw new InvalidOperationException("The background assistant's review skill is missing.");
        var conventions = catalog.GetById("app-assistant-conventions")
            ?? throw new InvalidOperationException("The background assistant's conventions are missing.");
        var pending = catalog.GetById("app-review-pending-work")
            ?? throw new InvalidOperationException("The background assistant's pending-work skill is missing.");
        var tools = new[] { conventions, skill, pending }.SelectMany(item => item.AllowedTools ?? []).Distinct().ToArray();
        Behavior = new ChatKindBehavior(
            Persistence: ChatPersistence.HostLifetime,
            ShowInChatList: false, ShowInMainRuns: false, AllowChatNavigation: false,
            InteractionSurface: AssistantKind.Value, SuggestReplies: false, IncludeStandingInstructions: false,
            RouteSkills: false, UseActiveSkills: false, AllowDirectoryGrants: false,
            ForceOverlayQuestions: true, FinishingInstruction: string.Join("\n\n",
                SkillMarkdown.Body(conventions.Content), SkillMarkdown.Body(skill.Content), SkillMarkdown.Body(pending.Content)),
            PinnedTools: tools, ContextTurns: skill.ContextTurns, FinishOnSuccess: skill.FinishOnSuccess);
    }

    public ChatKind Kind => AssistantKind;
    public ChatKindBehavior Behavior { get; }
    public void ValidateState(JsonElement? state, int version)
    {
        ConversationChatKindPolicy.RequireVersion(version);
        ConversationChatKindPolicy.RequireEmpty(state);
    }
    public Task<ChatDetails> InitializeAsync(ChatDetails chat, IChatService chats, CancellationToken token) =>
        Task.FromResult(chat);
    public string? NavigationMode(JsonElement? state) => null;
    public bool AllowsServer(Guid serverId) => serverId == AppMcpServer.Id;
    public bool AllowsTool(Guid serverId, string toolName) =>
        AllowsServer(serverId) && Behavior.PinnedTools?.Contains(toolName) == true;
    public Task<bool> ShouldCleanUpAsync(StoredChatSummary summary,
        Func<CancellationToken, Task<ChatDetails?>> loadChat, CancellationToken token) => Task.FromResult(false);
    public Task OnHostStartedAsync(CancellationToken token) => Task.CompletedTask;
    public Task OnHostStoppingAsync(CancellationToken token) => _assistant().StopAsync(token);
}
