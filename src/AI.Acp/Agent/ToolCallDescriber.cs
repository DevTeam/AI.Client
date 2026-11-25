namespace AI.Acp.Agent;

using System.Text;
using System.Text.Json;
using AI.Contracts.Chats;
using AI.Contracts.Tools;
using Protocol;

public sealed class ToolCallDescriber(IToolPresentations presentations, IToolResultCodec codec) : IToolCallDescriber
{
    // A client shows the result next to the call; the full output stays in the chat.
    private const int MaxBodyLength = 16_000;

    private static readonly string[] PathArguments = ["path", "source", "destination", "file", "directory"];

    public ToolCallView DescribeCall(string name, string? arguments)
    {
        var call = presentations.DescribeCall(name, arguments);
        var input = Parse(arguments);
        return new ToolCallView(
            call.Detail is { Length: > 0 } detail ? $"{call.Title}: {detail}" : call.Title,
            Kind(ToolRef.Parse(name).Name),
            Locations(input),
            input);
    }

    public ToolResultView DescribeResult(string name, string? arguments, ChatMessageView result, string? content)
    {
        var stored = codec.TryRead(content ?? (result.ContentOmitted ? null : result.Content));
        var failed = result.ToolResultIsError ?? stored?.IsError ?? false;
        var text = new StringBuilder();
        if (stored is not null)
        {
            var presented = presentations.DescribeResult(name, arguments, stored);
            text.Append(presented.Summary);
            if (presented.Body is { Length: > 0 } body)
            {
                text.Append("\n\n").Append(presented.BodyFormat == ToolBodyFormat.Diff ? Fenced("diff", body) : Truncate(body));
            }
        }
        else if (!result.ContentOmitted && !string.IsNullOrWhiteSpace(result.Content))
        {
            text.Append(Truncate(result.Content));
        }

        var locations = new List<ToolCallLocation>();
        foreach (var file in result.WorkspaceChanges?.Files ?? [])
        {
            locations.Add(new ToolCallLocation(file.Path));
            if (file.Diff is { Length: > 0 } diff)
            {
                if (text.Length > 0) text.Append("\n\n");
                text.Append(Fenced("diff", diff));
            }
        }

        IReadOnlyList<ToolCallContent> blocks = text.Length == 0 ? [] : [new ToolCallContent(new TextContent(text.ToString()))];
        return new ToolResultView(failed, blocks, locations);
    }

    /// <summary>The ACP kind of a tool by its unprefixed name; a client picks an icon by it.</summary>
    private static string Kind(string tool) => tool switch
    {
        "read_text_file" or "read_multiple_files" or "read_image_file" or "list_directory" or "directory_tree"
            or "get_file_info" or "list_allowed_directories" or "zip_list" or "zip_read" => AcpToolKind.Read,
        "write_file" or "edit_file" or "create_directory" or "zip_create" or "zip_extract" => AcpToolKind.Edit,
        "delete_file" or "delete_directory" => AcpToolKind.Delete,
        "move_file" => AcpToolKind.Move,
        "search_files" or "grep_files" or "tool_search" => AcpToolKind.Search,
        "process_run" or "process_run_sandboxed" or "process_wait" or "process_stop" or "cs_run" => AcpToolKind.Execute,
        "fetch" or "web_search" => AcpToolKind.Fetch,
        _ => AcpToolKind.Other
    };

    private static JsonElement? Parse(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return null;
        try
        {
            return JsonElement.Parse(arguments);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<ToolCallLocation> Locations(JsonElement? input)
    {
        if (input is not { ValueKind: JsonValueKind.Object } arguments) return [];
        var locations = new List<ToolCallLocation>();
        foreach (var name in PathArguments)
        {
            if (arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && Path.IsPathFullyQualified(value.GetString()!))
            {
                locations.Add(new ToolCallLocation(value.GetString()!));
            }
        }

        if (arguments.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Array)
        {
            locations.AddRange(paths.EnumerateArray()
                .Where(path => path.ValueKind == JsonValueKind.String && Path.IsPathFullyQualified(path.GetString()!))
                .Select(path => new ToolCallLocation(path.GetString()!)));
        }

        return locations;
    }

    private static string Truncate(string text) =>
        text.Length <= MaxBodyLength ? text : text[..MaxBodyLength] + "\n…";

    private static string Fenced(string language, string body) => $"```{language}\n{Truncate(body).TrimEnd()}\n```";
}
