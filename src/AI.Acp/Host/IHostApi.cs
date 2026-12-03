namespace AI.Acp.Host;

using AI.Contracts.Chats;
using AI.Contracts.Projects;
using AI.Contracts.Runs;

/// <summary>The part of the Host's HTTP API the ACP adapter uses.</summary>
public interface IHostApi : IDisposable
{
    Task<IReadOnlyList<ProjectSummary>> ListProjectsAsync(CancellationToken cancellationToken);

    Task<ProjectDetails> GetProjectAsync(Guid projectId, CancellationToken cancellationToken);

    Task<ProjectDetails> CreateProjectAsync(CreateProjectRequest request, CancellationToken cancellationToken);
    Task<ProjectDetails> OpenIdeWorkspaceAsync(OpenIdeWorkspaceRequest request, CancellationToken cancellationToken);

    Task<ProjectDetails> UpdateSecurityAsync(Guid projectId, UpdateProjectSecurityRequest request, CancellationToken cancellationToken);

    Task<AI.Contracts.Settings.GlobalSettings> GetSettingsAsync(CancellationToken cancellationToken);

    /// <summary>Adds or replaces a user-level MCP server; <paramref name="expected"/> is the copy read before, null for a new one.</summary>
    Task UpsertMcpServerAsync(AI.Contracts.Settings.McpServerSettings server, AI.Contracts.Settings.McpServerSettings? expected,
        CancellationToken cancellationToken);

    /// <summary>Sets the headers the Host sends to an ACP-provisioned Streamable HTTP MCP server.</summary>
    Task SetAcpMcpHeadersAsync(Guid serverId, AI.Contracts.Settings.AcpMcpHeaders request, CancellationToken cancellationToken);

    /// <summary>The chat, or null when the project has no such chat.</summary>
    /// <summary>The skills of this user and, with <paramref name="projectId"/>, of that project.</summary>
    Task<IReadOnlyList<AI.Contracts.Skills.SkillDefinition>> ListSkillsAsync(Guid projectId, CancellationToken cancellationToken);

    Task<ChatDetails?> GetChatAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken);

    /// <summary>Sets the chat's connection; null returns it to the project's or the user's default.</summary>
    Task SetConnectionAsync(Guid projectId, Guid chatId, Guid? connectionId, long revision, CancellationToken cancellationToken);

    /// <summary>Sets the chat's reasoning effort; null returns it to the connection's own.</summary>
    Task SetReasoningEffortAsync(Guid projectId, Guid chatId, string? effort, CancellationToken cancellationToken);

    Task SetApprovalModeAsync(Guid projectId, Guid chatId, ToolApprovalMode mode, CancellationToken cancellationToken);

    Task<ChatDetails> CreateChatAsync(Guid projectId, CreateChatRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Registers a file or directory in the project's resource catalog, or finds it there; a message
    /// names workspace paths only through catalog entries.
    /// </summary>
    Task<AI.Contracts.Resources.ChatResource> CreateResourceAsync(Guid projectId, AI.Contracts.Resources.ChatResourceKind kind, string path,
        CancellationToken cancellationToken);

    /// <summary>Stores bytes in the project's asset store and returns the resource that names them.</summary>
    Task<AI.Contracts.Resources.ChatResource> UploadAssetAsync(Guid projectId, byte[] data, string name, CancellationToken cancellationToken);

    Task<ChatRunSnapshot> SubmitAsync(Guid projectId, Guid chatId, SubmitChatMessageRequest request, CancellationToken cancellationToken);

    Task StopAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken);

    Task<ChatDetails> GetTranscriptAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ChatRunSnapshot>> GetRunsAsync(CancellationToken cancellationToken);

    /// <summary>The stored content of one message, which a compact transcript leaves out of tool results.</summary>
    Task<string?> GetMessageContentAsync(Guid projectId, Guid chatId, Guid messageId, CancellationToken cancellationToken);

    /// <summary>Answers a tool approval; false when the run no longer waits for it.</summary>
    Task<bool> DecideToolAsync(Guid projectId, Guid chatId, Guid branchId, ToolApprovalDecision decision, CancellationToken cancellationToken);

    /// <summary>Answers an <c>ask_user</c> prompt; false when the run no longer waits for it.</summary>
    Task<bool> AnswerPromptAsync(Guid projectId, Guid chatId, Guid branchId, UserPromptResponse response, CancellationToken cancellationToken);

    /// <summary>
    /// The run events stream (<c>/api/runs/events</c>), from its first, full snapshot on. It ends when
    /// the Host closes the stream.
    /// </summary>
    IAsyncEnumerable<ChatRunSnapshotUpdate> SubscribeRunsAsync(CancellationToken cancellationToken);
}
