namespace AI.Web.Settings;

using AI.Contracts.Settings;
using System.Net.Http.Json;
using System.Text.Json;

public sealed class GlobalSettingsApi(HttpClient httpClient) : IGlobalSettingsApi
{
    private const string Bundles = "api/settings/mcp-bundles";

    public async Task<McpBundleInfo[]> BundlesAsync() =>
        await httpClient.GetFromJsonAsync<McpBundleInfo[]>(Bundles) ?? [];

    public async Task<McpBundleInfo> ImportBundleAsync(byte[] data, string? digest, string? root)
    {
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new("application/octet-stream");
        if (digest != null) content.Headers.Add("X-Mcpb-Sha256", digest);
        using var response = await httpClient.PostAsync(Bundles + "?root=" + Uri.EscapeDataString(root ?? ""), content);
        await CheckBundleAsync(response);
        return await response.Content.ReadFromJsonAsync<McpBundleInfo>() ?? throw new InvalidOperationException("Missing bundle details.");
    }

    public async Task RemoveBundleAsync(Guid id)
    {
        using var response = await httpClient.DeleteAsync($"{Bundles}/{id}");
        await CheckBundleAsync(response);
    }

    private static async Task CheckBundleAsync(HttpResponseMessage response)
    {
        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
            throw new InvalidOperationException(await response.Content.ReadFromJsonAsync<string>());
        response.EnsureSuccessStatusCode();
    }

    public async Task<LocalModelStatus> GetLocalModelStatusAsync(CancellationToken cancellationToken) =>
        await httpClient.GetFromJsonAsync<LocalModelStatus>("api/settings/local-ai", cancellationToken)
        ?? throw new InvalidOperationException("Local AI status response is empty.");
    public async Task<LocalModelStatus> RetryLocalModelAsync(CancellationToken cancellationToken)
    {
        // 409 means it could not be retried (it was no longer failed); the body is still the status.
        using var response = await httpClient.PostAsync("api/settings/local-ai/retry", null, cancellationToken);
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.Conflict)
            response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<LocalModelStatus>(cancellationToken)
               ?? throw new InvalidOperationException("Local AI status response is empty.");
    }
    public async Task<IReadOnlyList<McpToolInfo>> GetDefaultToolsAsync(CancellationToken cancellationToken) =>
        await httpClient.GetFromJsonAsync<McpToolInfo[]>("api/mcp/default/tools", cancellationToken) ?? [];

    public async Task<IReadOnlyList<McpToolInfo>> DiscoverMcpToolsAsync(
        DiscoverMcpToolsRequest request, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync("api/mcp/tools/discover", request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            await ThrowRefusalAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<McpToolInfo[]>(cancellationToken) ?? [];
    }
    public async Task<GlobalSettings> GetAsync(CancellationToken cancellationToken) =>
        await httpClient.GetFromJsonAsync<GlobalSettings>("api/settings", cancellationToken)
        ?? new GlobalSettings([], [], []);

    public async Task<BackgroundAssistantStatus> GetBackgroundAssistantAsync(CancellationToken cancellationToken) =>
        await httpClient.GetFromJsonAsync<BackgroundAssistantStatus>("api/settings/background-assistant", cancellationToken)
        ?? new BackgroundAssistantStatus(false, []);

    public async Task ReportUserActivityAsync(UserActivityReport activity, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync("api/settings/background-assistant/activity", activity, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task AcknowledgeAssistantDigestAsync(Guid digestId, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync("api/settings/background-assistant/digest/ack",
            new AssistantDigestAck(digestId), cancellationToken);
        // A digest the Host no longer holds is already closed, which is the outcome asked for.
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
            response.EnsureSuccessStatusCode();
    }

    public Task<GlobalSettings> UpsertConnectionAsync(ConnectionSettings item, ConnectionSettings? expected,
        CancellationToken cancellationToken) => PutSettingsItemAsync($"api/settings/connections/{item.Id}",
        new SettingsItemChange<ConnectionSettings>(item, expected), cancellationToken);

    public Task<GlobalSettings> RemoveConnectionAsync(Guid id, ConnectionSettings expected,
        CancellationToken cancellationToken) => PostSettingsItemAsync($"api/settings/connections/{id}/remove",
        new SettingsItemRemoval<ConnectionSettings>(expected), cancellationToken);

    public async Task<GlobalSettings> DuplicateConnectionAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsync($"api/settings/connections/{id}/duplicate", null, cancellationToken);
        return await ReadSettingsItemResponseAsync(response, cancellationToken);
    }

    public Task<GlobalSettings> UpsertMcpServerAsync(McpServerSettings item, McpServerSettings? expected,
        CancellationToken cancellationToken) => PutSettingsItemAsync($"api/settings/mcp/{item.Id}",
        new SettingsItemChange<McpServerSettings>(item, expected), cancellationToken);

    public Task<GlobalSettings> RemoveMcpServerAsync(Guid id, McpServerSettings expected,
        CancellationToken cancellationToken) => PostSettingsItemAsync($"api/settings/mcp/{id}/remove",
        new SettingsItemRemoval<McpServerSettings>(expected), cancellationToken);

    public Task<GlobalSettings> SetToolPolicyAsync(McpToolPolicySettings policy, CancellationToken cancellationToken) =>
        PutSettingsItemAsync($"api/settings/mcp/{policy.ServerId}/tool-policies", policy, cancellationToken);

    private async Task<GlobalSettings> PutSettingsItemAsync<T>(string url, T request, CancellationToken token)
    {
        using var response = await httpClient.PutAsJsonAsync(url, request, token);
        return await ReadSettingsItemResponseAsync(response, token);
    }

    private async Task<GlobalSettings> PostSettingsItemAsync<T>(string url, T request, CancellationToken token)
    {
        using var response = await httpClient.PostAsJsonAsync(url, request, token);
        return await ReadSettingsItemResponseAsync(response, token);
    }

    private static async Task<GlobalSettings> ReadSettingsItemResponseAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (!response.IsSuccessStatusCode)
            await ThrowRefusalAsync(response, token);
        return await response.Content.ReadFromJsonAsync<GlobalSettings>(token)
            ?? throw new InvalidOperationException("Global settings response is empty.");
    }

    public async Task<GlobalSettings> SetChatAutomationAsync(ChatAutomationSettings automation, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PutAsJsonAsync("api/settings/chat-automation", automation, cancellationToken);
        if (!response.IsSuccessStatusCode) await ThrowRefusalAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<GlobalSettings>(cancellationToken)
               ?? throw new InvalidOperationException("Global settings response is empty.");
    }

    public async Task<IReadOnlyList<CommandRule>> GetCommandRulesAsync(Guid? projectId, Guid? chatId,
        CancellationToken cancellationToken)
    {
        var query = string.Join('&', new[]
        {
            projectId is { } project ? $"projectId={project}" : null,
            chatId is { } chat ? $"chatId={chat}" : null
        }.OfType<string>());
        var url = query.Length == 0 ? "api/settings/command-rules" : $"api/settings/command-rules?{query}";
        return await httpClient.GetFromJsonAsync<CommandRule[]>(url, cancellationToken) ?? [];
    }

    public async Task<CommandRule> AddCommandRuleAsync(CreateCommandRuleRequest request, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync("api/settings/command-rules", request, cancellationToken);
        if (!response.IsSuccessStatusCode) await ThrowRefusalAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<CommandRule>(cancellationToken)
            ?? throw new InvalidOperationException("Command rule response is empty.");
    }

    public async Task RemoveCommandRuleAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await httpClient.DeleteAsync($"api/settings/command-rules/{id}", cancellationToken);
        // Already gone is what the caller wanted.
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
            await ThrowRefusalAsync(response, cancellationToken);
    }

    public Task SetConnectionCredentialAsync(Guid id, string? value, CancellationToken cancellationToken) =>
        SetSecretAsync($"api/settings/connections/{id}/credential", value, cancellationToken);

    public Task SetMcpCredentialAsync(Guid id, string? value, CancellationToken cancellationToken) =>
        SetSecretAsync($"api/settings/mcp/{id}/credential", value, cancellationToken);

    public async Task<GlobalSettings> RemoveToolPolicyAsync(Guid serverId, string name, string schemaHash, CancellationToken cancellationToken)
    {
        var url = $"api/settings/mcp/{serverId}/tool-policies?name={Uri.EscapeDataString(name)}&schemaHash={Uri.EscapeDataString(schemaHash)}";
        using var response = await httpClient.DeleteAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode) await ThrowRefusalAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<GlobalSettings>(cancellationToken)
            ?? throw new InvalidOperationException("Global settings response is empty.");
    }

    public async Task<IReadOnlyList<ResolvedModelInfo>> GetConnectionModelsAsync(
        Guid id, ResolveConnectionModelsRequest request, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync($"api/settings/connections/{id}/models", request, cancellationToken);
        if (!response.IsSuccessStatusCode) await ThrowRefusalAsync(response, cancellationToken);

        return await response.Content.ReadFromJsonAsync<ResolvedModelInfo[]>(cancellationToken) ?? [];
    }

    public async Task<ImageProbeResult> TestConnectionImageAsync(Guid id, ImageProbeRequest request,
        CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync($"api/settings/connections/{id}/image-test", request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            await ThrowRefusalAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ImageProbeResult>(cancellationToken)
            ?? throw new InvalidOperationException("The image test returned no result.");
    }

    // The Host explains a refusal in the problem's detail ("Could not reach ...", "The endpoint
    // returned 401 ..."); the bare status line would hide the part the user can act on.
    private static async Task ThrowRefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        throw new SettingsRequestException(await ReadProblemDetailAsync(response, cancellationToken), response.StatusCode);

    private static async Task<string> ReadProblemDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var fallback = $"The Host returned {(int)response.StatusCode} ({response.ReasonPhrase}).";
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemBody>(cancellationToken);
            return string.IsNullOrWhiteSpace(problem?.Detail) ? fallback : problem.Detail;
        }
        catch (JsonException)
        {
            return fallback;
        }
        catch (NotSupportedException)
        {
            // Not JSON at all (an HTML error page from something in between).
            return fallback;
        }
    }

    private sealed record ProblemBody(string? Detail);

    private async Task SetSecretAsync(string url, string? value, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PutAsJsonAsync(url, new UpdateSecretRequest(value), cancellationToken);
        if (!response.IsSuccessStatusCode) await ThrowRefusalAsync(response, cancellationToken);
    }
}
