namespace AI.Application.Skills;

using System.Text.Json;

/// <summary>Workspace paths used by this turn, shared by its agent and application tools.</summary>
public sealed class WorkspaceSkillPaths
{
    private const int Limit = 64;
    private readonly HashSet<string> _paths = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public IReadOnlyList<string> Snapshot()
    {
        lock (_gate) return _paths.ToArray();
    }

    public bool Observe(string tool, string arguments)
    {
        if (tool is not ("read_text_file" or "read_multiple_files" or "read_image_file" or "list_directory"
            or "write_file" or "edit_file" or "get_file_info" or "grep_files" or "search_files" or "directory_tree"))
            return false;
        using var document = JsonDocument.Parse(arguments);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
        var obj = document.RootElement;
        if (obj.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Array)
        {
            var added = false;
            foreach (var path in paths.EnumerateArray()) added |= Add(path);
            return added;
        }
        return obj.TryGetProperty("path", out var value) && Add(value);
    }

    private bool Add(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } path
            || !Path.IsPathFullyQualified(path)) return false;
        lock (_gate) return _paths.Count < Limit && _paths.Add(path);
    }
}
