namespace AI.Infrastructure.Tools;

using AI.FileSystem;
using Application.Tools;
using Contracts.Tools;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>Only plans previewed in this session may edit files. Check every target again just before applying.</summary>
internal sealed class AssistChangeSession(IToolSession inner, IReadOnlySet<string> editable, IFileSystem files, IPath pathService) : IToolSession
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
        var data = JsonSerializer.SerializeToElement(new
        {
            status = "refused", tier = "refused", generation = 0, stale = false,
            applied = false, valid = false, code, reason, nextAction
        });
        return new ToolCallResult([ToolContent.OfText(data.GetRawText())], data, null, true, data.GetRawText());
    }

    // Older CLI packages returned either an object without status or a plain MCP error.
    // Keep the same JSON visible to the caller, the model and the history in both cases.
    private static ToolCallResult Normalize(ToolCallResult result)
    {
        var structured = result.StructuredContent;
        if (structured is { ValueKind: JsonValueKind.Object } current && current.TryGetProperty("status", out _))
            return result with { ModelContent = current.GetRawText() };

        var body = structured is { ValueKind: JsonValueKind.Object } legacy
            ? JsonNode.Parse(legacy.GetRawText())!.AsObject() : new JsonObject();
        var status = result.IsError ? "error" :
            body["tier"]?.GetValue<string>() == "refused" || body["valid"]?.GetValue<bool>() == false ? "refused" :
            body["stale"]?.GetValue<bool>() == true ? "partial" : "ok";
        body["status"] = status;
        body["tier"] ??= result.IsError ? "refused" : "session";
        body["generation"] ??= 0;
        body["stale"] ??= false;
        body["code"] ??= result.IsError ? "request_failed" : string.Empty;
        body["reason"] ??= body["error"]?.ToString() ?? (result.IsError
            ? string.Join("\n", result.Content.Select(block => block.Text)) : string.Empty);
        body["nextAction"] ??= result.IsError ? "review_reason" : string.Empty;
        var data = JsonSerializer.SerializeToElement(body);
        return result with
        {
            StructuredContent = data, Content = [ToolContent.OfText(data.GetRawText())], ModelContent = data.GetRawText()
        };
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
            var input = JsonElement.Parse(arguments);
            if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("planId", out var planId)
                || planId.ValueKind != JsonValueKind.String)
                return Refuse("invalid_arguments", "A string planId is required.", "check_arguments");
            id = planId.GetString();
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

        var result = Normalize(await inner.CallAsync(tool, arguments, progress, cancellationToken));
        if (editable.Count == 0 || result.IsError || result.StructuredContent is not { ValueKind: JsonValueKind.Object } data) return result;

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
            Remember(key, new Plan(pathService.TrimEndingDirectorySeparator(pathService.GetFullPath(directory)), paths));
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
                if (string.IsNullOrWhiteSpace(relative) || pathService.IsRooted(relative)) return false;
                // Check lexical containment before touching the file system. AI.Assist uses
                // forward slashes on all platforms and does not resolve directory links.
                var parts = relative.Split(['/', '\\']);
                if (parts.Any(part => part is "" or "." or ".." || part.Contains(':'))) return false;
                var path = plan.Root;
                foreach (var part in parts)
                {
                    if ((await files.GetAttributesAsync(path, cancellationToken)).HasFlag(FileAttributes.ReparsePoint))
                        return false;
                    path = pathService.Combine(path, part);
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
