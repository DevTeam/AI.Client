namespace AI.Acp.Tests;

using AI.Acp.Host;
using AI.Contracts.Chats;
using AI.Contracts.Projects;
using AI.Contracts.Runs;

/// <summary>The project part of the Host API in memory; the rest is not needed by the tests that use it.</summary>
internal sealed class FakeHostApi : IHostApi
{
    public Dictionary<Guid, ProjectDetails> Projects { get; } = [];

    public List<Guid> Created { get; } = [];

    public List<AI.Contracts.Settings.McpServerSettings> McpServers { get; } = [];

    public Dictionary<Guid, AI.Contracts.Settings.AcpMcpHeaders> AcpHeaders { get; } = [];

    public int Upserts { get; private set; }

    public Guid Add(string name, string root)
    {
        var id = Guid.NewGuid();
        Projects[id] = Project(id, name, [new DirectoryGrantSettings(Guid.NewGuid(), name, root, true, ["read"])]);
        return id;
    }

    public Task<IReadOnlyList<ProjectSummary>> ListProjectsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectSummary>>(Projects.Values
            .Select(project => new ProjectSummary(project.Id, project.Name, project.Description, project.UpdatedAt, project.Revision))
            .ToArray());

    public Task<ProjectDetails> GetProjectAsync(Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Projects[projectId]);

    public Task<ProjectDetails> CreateProjectAsync(CreateProjectRequest request, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        Created.Add(id);
        Projects[id] = Project(id, request.Name, []);
        return Task.FromResult(Projects[id]);
    }

    public Task<ProjectDetails> OpenIdeWorkspaceAsync(OpenIdeWorkspaceRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ProjectDetails> UpdateSecurityAsync(Guid projectId, UpdateProjectSecurityRequest request, CancellationToken cancellationToken)
    {
        Projects[projectId] = Projects[projectId] with
        {
            DirectoryGrants = request.DirectoryGrants, McpServers = request.McpServers, Revision = request.Revision + 1
        };
        return Task.FromResult(Projects[projectId]);
    }

    public Task<AI.Contracts.Settings.GlobalSettings> GetSettingsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new AI.Contracts.Settings.GlobalSettings([], [.. McpServers], []));

    public Task UpsertMcpServerAsync(AI.Contracts.Settings.McpServerSettings server, AI.Contracts.Settings.McpServerSettings? expected,
        CancellationToken cancellationToken)
    {
        Upserts++;
        McpServers.RemoveAll(item => item.Id == server.Id);
        McpServers.Add(server);
        return Task.CompletedTask;
    }

    public Task SetAcpMcpHeadersAsync(Guid serverId, AI.Contracts.Settings.AcpMcpHeaders request, CancellationToken cancellationToken)
    {
        AcpHeaders[serverId] = request;
        return Task.CompletedTask;
    }

    public List<(string Name, byte[] Data)> Uploads { get; } = [];

    public Task<AI.Contracts.Resources.ChatResource> CreateResourceAsync(Guid projectId, AI.Contracts.Resources.ChatResourceKind kind,
        string path, CancellationToken cancellationToken) =>
        Task.FromResult(new AI.Contracts.Resources.ChatResource(Guid.NewGuid(), kind, path));

    public Task<AI.Contracts.Resources.ChatResource> UploadAssetAsync(Guid projectId, byte[] data, string name, CancellationToken cancellationToken)
    {
        Uploads.Add((name, data));
        var image = name.StartsWith("image.", StringComparison.Ordinal);
        return Task.FromResult(new AI.Contracts.Resources.ChatResource(Guid.NewGuid(),
            image ? AI.Contracts.Resources.ChatResourceKind.Image : AI.Contracts.Resources.ChatResourceKind.File, name, name,
            Source: AI.Contracts.Resources.ChatResourceSource.Upload, AssetId: "asset-" + Uploads.Count, Size: data.Length));
    }

    public List<AI.Contracts.Skills.SkillDefinition> Skills { get; } = [];

    public Task<IReadOnlyList<AI.Contracts.Skills.SkillDefinition>> ListSkillsAsync(Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AI.Contracts.Skills.SkillDefinition>>([.. Skills]);

    public Task<ChatDetails?> GetChatAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task SetConnectionAsync(Guid projectId, Guid chatId, Guid? connectionId, long revision, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task SetReasoningEffortAsync(Guid projectId, Guid chatId, string? effort, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task SetApprovalModeAsync(Guid projectId, Guid chatId, ToolApprovalMode mode, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ChatDetails> CreateChatAsync(Guid projectId, CreateChatRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ChatRunSnapshot> SubmitAsync(Guid projectId, Guid chatId, SubmitChatMessageRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task StopAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<ChatDetails> GetTranscriptAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<ChatRunSnapshot>> GetRunsAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public IAsyncEnumerable<ChatRunSnapshotUpdate> SubscribeRunsAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<string?> GetMessageContentAsync(Guid projectId, Guid chatId, Guid messageId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> DecideToolAsync(Guid projectId, Guid chatId, Guid branchId, ToolApprovalDecision decision, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> AnswerPromptAsync(Guid projectId, Guid chatId, Guid branchId, UserPromptResponse response, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Dispose()
    {
    }

    private static ProjectDetails Project(Guid id, string name, IReadOnlyList<DirectoryGrantSettings> grants) =>
        new(id, name, string.Empty, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1, grants, [], []);
}
