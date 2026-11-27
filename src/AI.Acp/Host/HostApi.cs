namespace AI.Acp.Host;

using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AI.Contracts.Chats;
using AI.Contracts.Projects;
using AI.Contracts.Runs;

/// <summary>
/// The Host API over loopback HTTP. Requests carry no <c>Origin</c>, so the Host treats them as a
/// local program's, as it does the Desktop app's.
/// </summary>
public sealed class HostApi(HttpClient http) : IHostApi
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public async Task<IReadOnlyList<ProjectSummary>> ListProjectsAsync(CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<ProjectSummary[]>("api/projects", Json, cancellationToken) ?? [];

    public Task<ProjectDetails> GetProjectAsync(Guid projectId, CancellationToken cancellationToken) =>
        GetAsync<ProjectDetails>($"api/projects/{projectId}", cancellationToken);

    public Task<ProjectDetails> CreateProjectAsync(CreateProjectRequest request, CancellationToken cancellationToken) =>
        SendAsync<ProjectDetails>(HttpMethod.Post, "api/projects", request, cancellationToken);

    public async Task<ProjectDetails> OpenIdeWorkspaceAsync(OpenIdeWorkspaceRequest request, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("api/projects/ide-workspace", request, Json, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new HostApiException("The running Host does not support IDE workspaces. Update or stop it, then reopen AI Client.");
        return await ReadAsync<ProjectDetails>(response, cancellationToken);
    }

    public Task<ProjectDetails> UpdateSecurityAsync(Guid projectId, UpdateProjectSecurityRequest request, CancellationToken cancellationToken) =>
        SendAsync<ProjectDetails>(HttpMethod.Put, $"api/projects/{projectId}/security", request, cancellationToken);

    public Task<AI.Contracts.Settings.GlobalSettings> GetSettingsAsync(CancellationToken cancellationToken) =>
        GetAsync<AI.Contracts.Settings.GlobalSettings>("api/settings", cancellationToken);

    public async Task UpsertMcpServerAsync(AI.Contracts.Settings.McpServerSettings server, AI.Contracts.Settings.McpServerSettings? expected,
        CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync($"api/settings/mcp/{server.Id}",
            new AI.Contracts.Settings.SettingsItemChange<AI.Contracts.Settings.McpServerSettings>(server, expected), Json, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task SetMcpCredentialAsync(Guid serverId, string? value, CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync($"api/settings/mcp/{serverId}/credential",
            new AI.Contracts.Settings.UpdateSecretRequest(value), Json, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<AI.Contracts.Skills.SkillDefinition>> ListSkillsAsync(Guid projectId,
        CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<AI.Contracts.Skills.SkillDefinition[]>($"api/skills?projectId={projectId}", Json, cancellationToken) ?? [];

    public async Task<ChatDetails?> GetChatAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync($"api/projects/{projectId}/chats/{chatId}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        return await ReadAsync<ChatDetails>(response, cancellationToken);
    }

    public async Task SetConnectionAsync(Guid projectId, Guid chatId, Guid? connectionId, long revision,
        CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync($"api/projects/{projectId}/chats/{chatId}/endpoint",
            new UpdateChatEndpointRequest(connectionId, revision), Json, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task SetReasoningEffortAsync(Guid projectId, Guid chatId, string? effort, CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync($"api/projects/{projectId}/chats/{chatId}/reasoning-effort",
            new UpdateChatReasoningEffortRequest(effort), Json, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task SetApprovalModeAsync(Guid projectId, Guid chatId, ToolApprovalMode mode, CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync($"api/projects/{projectId}/chats/{chatId}/approval-mode",
            new UpdateChatApprovalModeRequest(mode), Json, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public Task<ChatDetails> CreateChatAsync(Guid projectId, CreateChatRequest request, CancellationToken cancellationToken) =>
        SendAsync<ChatDetails>(HttpMethod.Post, $"api/projects/{projectId}/chats", request, cancellationToken);

    public Task<AI.Contracts.Resources.ChatResource> CreateResourceAsync(Guid projectId, AI.Contracts.Resources.ChatResourceKind kind,
        string path, CancellationToken cancellationToken) =>
        SendAsync<AI.Contracts.Resources.ChatResource>(HttpMethod.Post, $"api/projects/{projectId}/resources",
            new AI.Contracts.Resources.CreateResourceRequest(kind, path), cancellationToken);

    public async Task<AI.Contracts.Resources.ChatResource> UploadAssetAsync(Guid projectId, byte[] data, string name,
        CancellationToken cancellationToken)
    {
        using var content = new ByteArrayContent(data);
        using var response = await http.PostAsync($"api/projects/{projectId}/assets?name={Uri.EscapeDataString(name)}", content,
            cancellationToken);
        return await ReadAsync<AI.Contracts.Resources.ChatResource>(response, cancellationToken);
    }

    public Task<ChatRunSnapshot> SubmitAsync(Guid projectId, Guid chatId, SubmitChatMessageRequest request, CancellationToken cancellationToken) =>
        SendAsync<ChatRunSnapshot>(HttpMethod.Post, $"api/projects/{projectId}/chats/{chatId}/submit", request, cancellationToken);

    public async Task StopAsync(Guid projectId, Guid chatId, Guid branchId, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync(
            $"api/projects/{projectId}/chats/{chatId}/stop?branchId={branchId}&operationId={Guid.CreateVersion7()}",
            content: null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public Task<ChatDetails> GetTranscriptAsync(Guid projectId, Guid chatId, CancellationToken cancellationToken) =>
        GetAsync<ChatDetails>($"api/projects/{projectId}/chats/{chatId}/transcript", cancellationToken);

    public async Task<IReadOnlyList<ChatRunSnapshot>> GetRunsAsync(CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<ChatRunSnapshot[]>("api/runs", Json, cancellationToken) ?? [];

    public async Task<string?> GetMessageContentAsync(Guid projectId, Guid chatId, Guid messageId, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync($"api/projects/{projectId}/chats/{chatId}/messages/{messageId}/content", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        return (await ReadAsync<ChatMessageContent>(response, cancellationToken)).Content;
    }

    public Task<bool> DecideToolAsync(Guid projectId, Guid chatId, Guid branchId, ToolApprovalDecision decision, CancellationToken cancellationToken) =>
        PostAnswerAsync($"api/projects/{projectId}/chats/{chatId}/tools/decision?branchId={branchId}", decision, cancellationToken);

    public Task<bool> AnswerPromptAsync(Guid projectId, Guid chatId, Guid branchId, UserPromptResponse response, CancellationToken cancellationToken) =>
        PostAnswerAsync($"api/projects/{projectId}/chats/{chatId}/prompts/answer?branchId={branchId}", response, cancellationToken);

    public async IAsyncEnumerable<ChatRunSnapshotUpdate> SubscribeRunsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/runs/events");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        string? eventName = null;
        var data = new System.Text.StringBuilder();
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (line.Length == 0)
            {
                // A blank line ends an event. Only run snapshots matter here; the stream's other
                // events (data-changed, navigate) are for windows that show lists.
                if (eventName == "snapshot" && data.Length > 0
                    && JsonSerializer.Deserialize<ChatRunSnapshotUpdate>(data.ToString(), Json) is { } update)
                {
                    yield return update;
                }

                eventName = null;
                data.Clear();
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = line["event:".Length..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line.AsSpan("data:".Length).TrimStart());
            }
        }
    }

    public void Dispose() => http.Dispose();

    // Conflict is the Host saying the run no longer waits: answered elsewhere, expired, or stopped.
    private async Task<bool> PostAnswerAsync(string path, object body, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(path, body, Json, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict) return false;
        await EnsureSuccessAsync(response, cancellationToken);
        return true;
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(path, cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, options: Json) };
        using var response = await http.SendAsync(request, cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken)
            ?? throw new HostApiException($"The Host answered {response.RequestMessage?.RequestUri?.AbsolutePath} with no content.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new HostApiException(
            $"The Host answered {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath} with "
            + $"{(int)response.StatusCode}{(string.IsNullOrWhiteSpace(body) ? "." : ": " + body.Trim())}");
    }
}
