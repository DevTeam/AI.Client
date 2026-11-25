namespace AI.Acp.Agent;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AI.Contracts.Projects;
using AI.Contracts.Settings;
using Host;
using JsonRpc;
using SettingsServer = AI.Contracts.Settings.McpServerSettings;

public sealed class ClientMcpServers : IClientMcpServers
{
    private const string BearerPrefix = "Bearer ";

    public async Task ApplyAsync(IHostApi api, Guid projectId, IReadOnlyList<JsonElement> servers, TextWriter log,
        CancellationToken cancellationToken)
    {
        if (servers.Count == 0) return;
        var requested = servers.Select(Parse).ToArray();
        var settings = await api.GetSettingsAsync(cancellationToken);
        foreach (var server in requested)
        {
            var stored = settings.McpServers.SingleOrDefault(item => item.Id == server.Id);
            var wanted = Settings(server, stored, settings.McpServers);
            // Environment values are secrets the Host cannot show back, so a server that has some is
            // saved every time; the editor may have a new token.
            if (stored is null || server.Environment.Count > 0 || !SameShape(stored, wanted))
                await api.UpsertMcpServerAsync(wanted, stored, cancellationToken);
            if (server.Transport == "StreamableHttp")
                await api.SetMcpCredentialAsync(server.Id, server.Credential, cancellationToken);
            foreach (var header in server.IgnoredHeaders)
                await log.WriteLineAsync($"ACP: header '{header}' of MCP server '{server.Name}' is not sent; only Authorization: Bearer is supported."
                    .AsMemory(), CancellationToken.None);
        }

        var project = await api.GetProjectAsync(projectId, cancellationToken);
        var missing = requested.Where(server => project.McpServers.All(binding => binding.Id != server.Id)).ToArray();
        if (missing.Length == 0) return;
        await api.UpdateSecurityAsync(projectId, new UpdateProjectSecurityRequest(
            project.Revision,
            project.DirectoryGrants,
            [.. project.McpServers, .. missing.Select(server => new AI.Contracts.Projects.McpServerSettings(server.Id, server.Name, server.Transport, true))],
            project.ToolPolicies), cancellationToken);
    }

    private static SettingsServer Settings(ClientServer server, SettingsServer? stored, IReadOnlyList<SettingsServer> all)
    {
        // Names are unique among the user's servers; another server already called this gets the
        // id appended rather than failing the session.
        var name = server.Name;
        if (all.Any(item => item.Id != server.Id && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
            name = $"{name} {server.Id.ToString("N")[..8]}";
        return new SettingsServer(
            server.Id,
            stored?.Name ?? name,
            server.Transport,
            // What the person decided for a server the editor passed before is theirs to keep.
            stored?.Enabled ?? true,
            stored?.Policy ?? "Ask",
            server.Url,
            server.Command,
            server.Arguments,
            null,
            server.Environment.Select(variable => new McpEnvironmentVariableSettings(variable.Key, variable.Value, true, false)).ToArray(),
            stored?.HasCredential ?? false,
            stored?.ModernProtocolOnly ?? false,
            ProjectOnly: true);
    }

    private static bool SameShape(SettingsServer stored, SettingsServer wanted) =>
        stored.Transport == wanted.Transport && stored.Url == wanted.Url && stored.Command == wanted.Command
        && stored.Arguments.SequenceEqual(wanted.Arguments) && stored.ProjectOnly
        && stored.EnvironmentVariables.Select(variable => variable.Name)
            .SequenceEqual(wanted.EnvironmentVariables.Select(variable => variable.Name));

    private static ClientServer Parse(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object || String(entry, "name") is not { Length: > 0 } name)
            throw Invalid("An MCP server needs a name.");
        var type = String(entry, "type") ?? "stdio";
        switch (type)
        {
            case "http":
                if (String(entry, "url") is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    || uri.Scheme is not ("http" or "https"))
                    throw Invalid($"MCP server '{name}' needs an http or https url.");
                string? credential = null;
                var ignored = new List<string>();
                foreach (var (header, value) in Pairs(entry, "headers"))
                {
                    if (string.Equals(header, "Authorization", StringComparison.OrdinalIgnoreCase)
                        && value.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
                        credential = value[BearerPrefix.Length..].Trim();
                    else
                        ignored.Add(header);
                }

                return new ClientServer(Id(name, uri.AbsoluteUri), $"{name} ({uri.Authority})", "StreamableHttp",
                    uri.AbsoluteUri, null, [], new Dictionary<string, string>(), credential, ignored);
            case "stdio":
                // A bare command name is looked up on the PATH by the Host, as for a server configured by hand.
                if (String(entry, "command") is not { Length: > 0 } command)
                    throw Invalid($"MCP server '{name}' needs a command.");
                var arguments = entry.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Array
                    ? args.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray()
                    : [];
                var environment = Pairs(entry, "env").ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                return new ClientServer(Id(name, command + "\n" + string.Join("\n", arguments)), $"{name} ({Path.GetFileName(command)})",
                    "Stdio", null, command, arguments, environment, null, []);
            default:
                throw Invalid($"MCP server '{name}' uses transport '{type}', which this agent does not take.");
        }
    }

    /// <summary>
    /// The same server passed again, in this session or a later one, gets the same id, so it keeps its
    /// cached tool list and the person's tool policies.
    /// </summary>
    private static Guid Id(string name, string location)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("acp-mcp\n" + name + "\n" + location));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static IEnumerable<KeyValuePair<string, string>> Pairs(JsonElement entry, string property)
    {
        if (!entry.TryGetProperty(property, out var list) || list.ValueKind != JsonValueKind.Array) yield break;
        foreach (var item in list.EnumerateArray())
        {
            if (String(item, "name") is { Length: > 0 } key) yield return new(key, String(item, "value") ?? string.Empty);
        }
    }

    private static string? String(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static JsonRpcException Invalid(string message) => new(JsonRpcException.InvalidParams, message);

    private sealed record ClientServer(
        Guid Id,
        string Name,
        string Transport,
        string? Url,
        string? Command,
        IReadOnlyList<string> Arguments,
        IReadOnlyDictionary<string, string> Environment,
        string? Credential,
        IReadOnlyList<string> IgnoredHeaders);
}
