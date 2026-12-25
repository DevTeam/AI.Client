namespace AI.Infrastructure.Tools;

using AI.FileSystem;
using Application.Tools;
using Contracts.Tools;
using System.Collections.Concurrent;
using System.Text.Json;

/// <summary>Only plans previewed in this session may edit files. Check every target again just before applying.</summary>
internal sealed class AssistChangeSession(IToolSession inner, IReadOnlySet<string> editable, IFileSystem files) : IToolSession
{
    private sealed record Plan(string Root, string[] Paths);
    private readonly ConcurrentDictionary<string, Plan> _plans = new(StringComparer.Ordinal);

    public IReadOnlyList<AgentTool> Tools => inner.Tools;
    public ValueTask DisposeAsync() => inner.DisposeAsync();
    public string ValidateArguments(AgentTool tool, string arguments) => inner.ValidateArguments(tool, arguments);

    public async Task<ToolCallResult> CallAsync(AgentTool tool, string arguments, IProgress<ToolProgress>? progress,
        CancellationToken cancellationToken)
    {
        Plan? plan = null;
        if (tool.OriginalName == "apply_change")
        {
            var id = JsonElement.Parse(arguments).GetProperty("planId").GetString();
            if (id is null || !_plans.TryGetValue(id, out plan) || !await CanEditAsync(plan, cancellationToken))
            {
                const string message = "Preview the change first. Every target must be an existing file within a recursively editable project directory, without symbolic links or junctions.";
                return new ToolCallResult([new ToolContent(ToolContentKind.Text, message, null, null, null)], null, null, true, message);
            }
        }

        var result = await inner.CallAsync(tool, arguments, progress, cancellationToken);
        if (result.IsError || result.StructuredContent is not { ValueKind: JsonValueKind.Object } data) return result;

        if (tool.OriginalName is "rename_preview" or "format_preview" or "add_using_preview"
            && data.TryGetProperty("planId", out var preview) && preview.GetString() is { Length: > 0 } key
            && data.TryGetProperty("root", out var root) && root.GetString() is { } directory
            && data.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array)
        {
            var paths = edits.EnumerateArray().Select(edit => edit.GetProperty("file").GetString() ?? "").Distinct().ToArray();
            _plans[key] = new Plan(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), paths);
        }
        else if (plan is not null && data.TryGetProperty("undoPlanId", out var undo) && undo.GetString() is { Length: > 0 } undoId)
        {
            _plans[undoId] = plan;
        }

        return result;
    }

    private async Task<bool> CanEditAsync(Plan plan, CancellationToken cancellationToken)
    {
        if (!editable.Contains(plan.Root) || plan.Paths.Length == 0) return false;
        try
        {
            foreach (var relative in plan.Paths)
            {
                if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return false;
                // Check lexical containment before touching the file system. AI.Assist uses
                // forward slashes on all platforms and does not resolve directory links.
                var parts = relative.Split(['/', '\\']);
                if (parts.Any(part => part is "" or "." or ".." || part.Contains(':'))) return false;
                var path = plan.Root;
                foreach (var part in parts)
                {
                    if ((await files.GetAttributesAsync(path, cancellationToken)).HasFlag(FileAttributes.ReparsePoint))
                        return false;
                    path = Path.Combine(path, part);
                }
                var attributes = await files.GetAttributesAsync(path, cancellationToken);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
