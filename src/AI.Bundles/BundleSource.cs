namespace AI.Bundles;

using System.Text.Json;

public sealed record BundleCandidate(string Name, string Version, string Url, string? Sha256, string Source);

public interface IBundleSource
{
    Task<byte[]> DownloadAsync(string url, CancellationToken token);
    Task<IReadOnlyList<BundleCandidate>> SearchAsync(string query, CancellationToken token);
}

/// <summary>Public release assets only. Never forward credentials, local URLs or arbitrary redirects.</summary>
public sealed class BundleSource(HttpMessageHandler handler) : IBundleSource, IDisposable
{
    private readonly HttpClient _client = new(handler) { Timeout = TimeSpan.FromSeconds(30) };

    public void Dispose() => _client.Dispose();

    public async Task<byte[]> DownloadAsync(string url, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort
            || uri.Host != "github.com" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || uri.AbsolutePath.Split('/') is not ["", _, _, "releases", "download", _, _]
            || !uri.AbsolutePath.EndsWith(".mcpb", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a versioned HTTPS GitHub release asset ending in .mcpb or select a local archive.");
        return await ReadAsync(uri, McpBundleReader.Limit, true, token);
    }

    private async Task<byte[]> ReadAsync(Uri uri, int limit, bool redirect, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("AI-Client/1.0");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (redirect && (int)response.StatusCode is >= 300 and < 400
            && response.Headers.Location is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true,
                Host: "release-assets.githubusercontent.com" or "objects.githubusercontent.com", UserInfo.Length: 0 } target)
            return await ReadAsync(target, limit, false, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Response exceeds size limit.");
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        while (await input.ReadAsync(buffer, timeout.Token) is var count && count > 0)
        {
            if (output.Length + count > limit) throw new InvalidDataException("Response exceeds size limit.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    public async Task<IReadOnlyList<BundleCandidate>> SearchAsync(string query, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 160) throw new ArgumentException("Supply a short query or owner/repo.");
        var results = new List<BundleCandidate>();
        if (query.Split('/') is [var owner, var repo] && owner.Length > 0 && repo.Length > 0
            && owner is not ("." or "..") && repo is not ("." or "..")
            && query.All(c => char.IsAsciiLetterOrDigit(c) || "-_./".Contains(c)))
        {
            var release = JsonElement.Parse(await ReadAsync(new Uri($"https://api.github.com/repos/{query}/releases/latest"), 2000000, false, token));
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var url = asset.GetProperty("browser_download_url").GetString()!;
                if (url.EndsWith(".mcpb", StringComparison.OrdinalIgnoreCase))
                    results.Add(new(query, release.GetProperty("tag_name").GetString()!, url,
                        asset.TryGetProperty("digest", out var hash) ? hash.GetString()?.Replace("sha256:", "") : null, "GitHub release"));
            }
            return results.Take(20).ToArray();
        }

        var term = Uri.EscapeDataString(query.Trim());
        var registry = new Uri($"https://registry.modelcontextprotocol.io/v0.1/servers?search={term}&version=latest&limit=20");
        var catalog = JsonElement.Parse(await ReadAsync(registry, 2000000, false, token));
        foreach (var item in catalog.GetProperty("servers").EnumerateArray())
        {
            var server = item.GetProperty("server");
            if (!server.TryGetProperty("packages", out var packages)) continue;
            foreach (var package in packages.EnumerateArray())
                if (package.GetProperty("registryType").GetString() == "mcpb")
                    results.Add(new(server.GetProperty("name").GetString()!, server.GetProperty("version").GetString()!,
                        package.GetProperty("identifier").GetString()!, package.TryGetProperty("fileSha256", out var hash)
                            ? hash.GetString() : null, "MCP Registry"));
        }
        if (results.Count > 0) return results.Take(20).ToArray();
        var search = new Uri($"https://api.github.com/search/repositories?q={term}+mcpb&per_page=10");
        var repos = JsonElement.Parse(await ReadAsync(search, 2000000, false, token));
        foreach (var item in repos.GetProperty("items").EnumerateArray())
            results.Add(new(item.GetProperty("full_name").GetString()!, "", item.GetProperty("html_url").GetString()!,
                null, "Repository candidate only. Search owner/repo for release assets."));
        return results;
    }
}
