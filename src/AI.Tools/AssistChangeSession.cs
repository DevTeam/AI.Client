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

    private readonly ConcurrentQueue<string> _order = new();

    private readonly ConcurrentQueue<string> _used = new();
    private readonly ConcurrentQueue<string> _evicted = new();

    private static void Retire(ConcurrentQueue<string> ids, string id)
    {
        ids.Enqueue(id);
        while (ids.Count > 1024) ids.TryDequeue(out _);
    }

    private static ToolCallResult Refuse(string code, string reason, string nextAction)
    {
        var data = JsonSerializer.SerializeToElement(new { applied = false, code, reason, nextAction });
        return new ToolCallResult([new ToolContent(ToolContentKind.Text, reason, null, null, null)],
            data, null, true, data.GetRawText());
    }

    private void Remember(string key, Plan plan)
    {
        _plans[key] = plan;
        _order.Enqueue(key);
        while (_order.Count > 1024 && _order.TryDequeue(out var retired))
            if (_plans.TryRemove(retired, out _)) Retire(_evicted, retired);
    }

    public IReadOnlyList<AgentTool> Tools => inner.Tools;
    public ValueTask DisposeAsync() => inner.DisposeAsync();
    public string ValidateArguments(AgentTool tool, string arguments) => inner.ValidateArguments(tool, arguments);

    public async Task<ToolCallResult> CallAsync(AgentTool tool, string arguments, IProgress<ToolProgress>? progress,
        CancellationToken cancellationToken)
    {
        Plan? plan = null;
        string? id = null;
        if (tool.OriginalName == "apply_change")
        {
            id = JsonElement.Parse(arguments).GetProperty("planId").GetString();
            if (id is null || !_plans.TryGetValue(id, out plan))
            {
                if (id != null && _used.Contains(id))
                    return Refuse("plan_applied", "This plan was already applied.", "check_results");
                if (id != null && _evicted.Contains(id))
                    return Refuse("plan_evicted", "A newer preview displaced this plan.", "preview_again");
                return Refuse("plan_unknown", "Unknown plan. Preview the change in this session first.", "preview_again");
            }
            if (!await CanEditAsync(plan, cancellationToken))
            {
                return Refuse("write_denied", "Every target must be an existing file within a recursively editable project directory, without symbolic links or junctions.", "check_permissions");
            }
        }

        var result = await inner.CallAsync(tool, arguments, progress, cancellationToken);
        if (result.IsError || result.StructuredContent is not { ValueKind: JsonValueKind.Object } data) return result;

        if (id != null && data.TryGetProperty("applied", out var applied) && applied.ValueKind == JsonValueKind.True)
        {
            Retire(_used, id);
            _plans.TryRemove(id, out _);
        }

        if (tool.OriginalName is "rename_preview" or "format_preview" or "add_using_preview"
            or "move_type_preview" or "extract_method_preview" or "change_signature_preview" or "organize_usings_preview"
            && data.TryGetProperty("planId", out var preview) && preview.GetString() is { Length: > 0 } key
            && data.TryGetProperty("root", out var root) && root.GetString() is { } directory
            && data.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array)
        {
            var paths = edits.EnumerateArray().Select(edit => edit.GetProperty("file").GetString() ?? "").Distinct().ToArray();
            Remember(key, new Plan(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), paths));
        }
        else if (plan is not null && data.TryGetProperty("undoPlanId", out var undo) && undo.GetString() is { Length: > 0 } undoId)
        {
            Remember(undoId, plan);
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
