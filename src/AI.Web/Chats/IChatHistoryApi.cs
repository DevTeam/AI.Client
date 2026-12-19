namespace AI.Web.Chats;

using AI.Contracts.Chats;

public interface IChatHistoryApi
{
    Task<IReadOnlyList<ChatSummary>> ListAsync(Guid projectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ChatSummary>> ListRecentAsync(int limit, CancellationToken cancellationToken);
    Task<ChatSearchResult> SearchAsync(string query, Guid? projectId, CancellationToken cancellationToken, bool includeArchived = false);
    Task<ChatArchivePreview> PreviewArchiveAsync(Guid projectId, ChatArchivePreviewRequest request, CancellationToken token);
    Task<ChatArchiveResult> ArchiveAsync(Guid projectId, ChatArchiveRequest request, CancellationToken token);
    Task<ChatArchiveResult> UndoArchiveAsync(Guid projectId, Guid operationId, CancellationToken token);
    Task<ChatArchiveResult> DeleteArchivedAsync(Guid projectId, ChatArchiveDeleteRequest request, CancellationToken token);
    Task<ChatDetails?> GetAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken);
    Task<ChatDetails?> GetTranscriptAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken);
    Task<ChatTurnActivity?> GetTurnActivityAsync(Guid projectId, Guid chatId, Guid turnId, Guid branchLeafId, CancellationToken cancellationToken);
    Task<ChatMessageContent?> GetMessageContentAsync(Guid projectId, Guid chatId, Guid messageId, CancellationToken cancellationToken);
    Task<ChatDetails> CreateAsync(Guid projectId, CreateChatRequest request, CancellationToken cancellationToken);
    Task<ChatDetails?> UpdateEndpointAsync(Guid projectId, Guid chatId, UpdateChatEndpointRequest request, CancellationToken cancellationToken);
    Task<ChatDetails?> UpdateApprovalModeAsync(Guid projectId, Guid chatId, UpdateChatApprovalModeRequest request, CancellationToken cancellationToken);
    Task<ChatDetails?> UpdateReasoningEffortAsync(Guid projectId, Guid chatId, UpdateChatReasoningEffortRequest request, CancellationToken cancellationToken);
    Task<ChatDetails?> RenameAsync(Guid projectId, Guid chatId, RenameChatRequest request, CancellationToken cancellationToken);

    /// <summary>Paints the chat in an accent swatch, or takes the colour off.</summary>
    Task<ChatDetails?> UpdateColorAsync(Guid projectId, Guid chatId, UpdateChatColorRequest request, CancellationToken cancellationToken);
    Task<ChatSummary?> PinAsync(Guid projectId, Guid chatId, PinChatRequest request, CancellationToken cancellationToken);
    Task<ChatDetails?> RenameBranchAsync(Guid projectId, Guid chatId, Guid branchId, RenameChatBranchRequest request, CancellationToken cancellationToken);

    /// <summary>Paints one branch in an accent swatch of its own, or takes that colour off.</summary>
    Task<ChatDetails?> UpdateBranchColorAsync(Guid projectId, Guid chatId, Guid branchId, UpdateChatBranchColorRequest request, CancellationToken cancellationToken);
    Task<AI.Contracts.Skills.SkillRunRecord?> SuggestBranchTitleAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken);
    Task<ChatDetails?> UpdateBranchSettingsAsync(Guid projectId, Guid chatId, Guid branchId,
        UpdateBranchSettingsRequest request, CancellationToken cancellationToken);
    Task<ChatBranchDeleteResult> DeleteBranchAsync(Guid projectId, Guid chatId, Guid branchId, long revision, CancellationToken cancellationToken);
    Task<ChatDeleteResult> DeleteAsync(Guid projectId, Guid chatId, long revision, CancellationToken cancellationToken);
    Task<ChatDetails?> SetToolPolicyAsync(Guid projectId, Guid chatId, AI.Contracts.Projects.ToolPolicySettings policy, CancellationToken cancellationToken);
    Task<ChatDetails?> RemoveToolPolicyAsync(Guid projectId, Guid chatId, Guid serverId, string name, string schemaHash, CancellationToken cancellationToken);
}
