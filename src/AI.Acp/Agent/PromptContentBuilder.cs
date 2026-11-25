namespace AI.Acp.Agent;

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AI.Contracts.FileSystem;
using AI.Contracts.Resources;
using Host;
using JsonRpc;

public sealed partial class PromptContentBuilder(IFileSystem files, ISkillCommands commands) : IPromptContentBuilder
{
    public async Task<PromptContent> BuildAsync(IHostApi api, Guid projectId, IReadOnlyList<JsonElement> prompt,
        CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var resources = new List<ChatResource>();
        foreach (var block in prompt)
        {
            switch (String(block, "type"))
            {
                case "text":
                    if (String(block, "text") is { Length: > 0 } value)
                    {
                        if (text.Length > 0) text.Append("\n\n");
                        text.Append(value);
                    }

                    break;
                case "resource_link":
                    var uri = String(block, "uri") ?? throw Invalid("A resource_link block needs a uri.");
                    resources.Add(await WorkspaceAsync(api, projectId, uri, String(block, "name"), cancellationToken) ?? throw Invalid(
                        $"The resource {uri} is not a file on this computer; send its content as an embedded resource."));
                    break;
                case "resource":
                    resources.Add(await EmbeddedAsync(api, projectId, block, cancellationToken));
                    break;
                case "image":
                    var data = Base64(block, "data") ?? throw Invalid("An image block needs base64 data.");
                    var mediaType = String(block, "mimeType") ?? "image/png";
                    resources.Add(await api.UploadAssetAsync(projectId, data, "image." + Extension(mediaType), cancellationToken));
                    break;
                case var type:
                    throw Invalid($"Content of type '{type ?? "(none)"}' is not supported by this agent.");
            }
        }

        // A prompt that starts with a skill's command runs that skill with the rest as its text.
        var message = text.ToString();
        if (await commands.ResolveAsync(api, projectId, message, cancellationToken) is var (skill, rest))
        {
            message = rest;
            resources.Insert(0, skill);
        }

        if (message.Length == 0 && resources.Count == 0) throw Invalid("The prompt is empty.");
        return new PromptContent(message, resources);
    }

    /// <summary>
    /// A file or directory on this computer, read by the Host when the message is sent; null for a URI
    /// that names none. A line range comes from the fragment: <c>#L12</c>, <c>#L12-40</c> or <c>#L12-L40</c>.
    /// </summary>
    private async Task<ChatResource?> WorkspaceAsync(IHostApi api, Guid projectId, string uri, string? name, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile) return null;
        var path = parsed.LocalPath;
        var kind = await files.DirectoryExistsAsync(path, cancellationToken) ? ChatResourceKind.Directory
            : await files.FileExistsAsync(path, cancellationToken) ? ChatResourceKind.File
            : (ChatResourceKind?)null;
        if (kind is not { } found) return null;
        // The catalog entry carries the id and canonical path the message must use; the Host refuses a
        // path outside the project's read grants here, with a message the client shows.
        var entry = await api.CreateResourceAsync(projectId, found, path, cancellationToken);
        if (found == ChatResourceKind.Directory) return entry with { Name = name ?? entry.Name };
        var lines = Range(parsed.Fragment);
        // Without a range the Host keeps the whole file as it is when the message is sent.
        return entry with { Name = name ?? entry.Name, Lines = lines, IncludeContent = lines is null };
    }

    /// <summary>
    /// An embedded resource of a file on this computer is that file, as for a link: the Host reads it
    /// itself, so what the model sees is what its tools will find. Anything else is uploaded as sent.
    /// </summary>
    private async Task<ChatResource> EmbeddedAsync(IHostApi api, Guid projectId, JsonElement block, CancellationToken cancellationToken)
    {
        if (!block.TryGetProperty("resource", out var resource) || resource.ValueKind != JsonValueKind.Object)
            throw Invalid("A resource block needs a resource.");
        var uri = String(resource, "uri") ?? string.Empty;
        if (await WorkspaceAsync(api, projectId, uri, null, cancellationToken) is { } file) return file;
        var data = String(resource, "text") is { } text ? Encoding.UTF8.GetBytes(text)
            : Base64(resource, "blob") ?? throw Invalid($"The resource {uri} has neither text nor a blob.");
        // The Host tells the kind of an upload by its name, so a name without an extension gets one.
        var extension = Extension(String(resource, "mimeType") ?? "text/plain");
        var leaf = Uri.TryCreate(uri, UriKind.Absolute, out var parsed) ? Uri.UnescapeDataString(Path.GetFileName(parsed.AbsolutePath)) : string.Empty;
        var name = leaf.Length == 0 ? "resource." + extension : Path.HasExtension(leaf) ? leaf : leaf + "." + extension;
        return await api.UploadAssetAsync(projectId, data, name, cancellationToken);
    }

    private static ChatLineRange? Range(string fragment)
    {
        var match = LineRange().Match(fragment);
        if (!match.Success) return null;
        var start = int.Parse(match.Groups["start"].Value, CultureInfo.InvariantCulture);
        var end = match.Groups["end"].Success ? int.Parse(match.Groups["end"].Value, CultureInfo.InvariantCulture) : start;
        return start >= 1 && end >= start ? new ChatLineRange(start, end) : null;
    }

    private static string Extension(string mediaType) => mediaType.ToLowerInvariant() switch
    {
        "image/png" => "png",
        "image/jpeg" => "jpg",
        "image/gif" => "gif",
        "image/webp" => "webp",
        "text/markdown" => "md",
        "application/json" => "json",
        _ => mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ? "txt" : "bin"
    };

    private static byte[]? Base64(JsonElement element, string property)
    {
        if (String(element, property) is not { } value) return null;
        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            throw Invalid($"The {property} is not valid base64.");
        }
    }

    private static string? String(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static JsonRpcException Invalid(string message) => new(JsonRpcException.InvalidParams, message);

    [GeneratedRegex(@"^#L(?<start>\d+)(?:-L?(?<end>\d+))?$")]
    private static partial Regex LineRange();
}
