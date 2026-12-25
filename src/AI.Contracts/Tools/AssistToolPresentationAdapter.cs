namespace AI.Contracts.Tools;

using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;

public sealed record AssistToolInfo(string Title, string Group, string Icon)
{
    public static readonly FrozenDictionary<string, AssistToolInfo> Catalog =
        new Dictionary<string, AssistToolInfo>(StringComparer.Ordinal)
        {
            ["sessions_list"] = new("List C# sessions", "Sessions", "server"),
            ["session_status"] = new("Inspect C# session", "Sessions", "server"),
            ["session_load"] = new("Load .NET projects", "Sessions", "server"),
            ["find_symbol"] = new("Find symbol", "Navigation", "map"),
            ["get_symbol"] = new("Inspect symbol", "Navigation", "map"),
            ["symbol_at"] = new("Find enclosing declaration", "Navigation", "map"),
            ["outline"] = new("Outline C# file", "Navigation", "map"),
            ["find_references"] = new("Find references", "Navigation", "map"),
            ["type_hierarchy"] = new("Explore type hierarchy", "Navigation", "map"),
            ["impact"] = new("Assess change impact", "Analysis", "network"),
            ["resolve_at"] = new("Resolve expression", "Analysis", "network"),
            ["infer_type"] = new("Infer type", "Analysis", "network"),
            ["members"] = new("List members", "Analysis", "network"),
            ["data_flow"] = new("Analyze data flow", "Analysis", "network"),
            ["usings"] = new("Inspect imports", "Analysis", "network"),
            ["call_graph"] = new("Trace calls", "Analysis", "network"),
            ["overrides"] = new("Find implementations and overrides", "Analysis", "network"),
            ["diagnostics"] = new("Check diagnostics", "Diagnostics", "activity"),
            ["check_code"] = new("Check C# snippet", "Diagnostics", "activity"),
            ["validate_change"] = new("Validate C# change", "Refactoring", "diff"),
            ["find_unused_symbols"] = new("Find unused private members", "Analysis", "network"),
            ["extract_method_preview"] = new("Preview local function extraction", "Refactoring", "diff"),
            ["move_type_preview"] = new("Preview type move", "Refactoring", "diff"),
            ["change_signature_preview"] = new("Preview optional parameter", "Refactoring", "diff"),
            ["organize_usings_preview"] = new("Preview import cleanup", "Refactoring", "diff"),
            ["rename_preview"] = new("Preview rename", "Refactoring", "diff"),
            ["format_preview"] = new("Preview formatting", "Refactoring", "diff"),
            ["add_using_preview"] = new("Preview import", "Refactoring", "diff"),
            ["apply_change"] = new("Apply C# change", "Refactoring", "diff"),
        }.ToFrozenDictionary(StringComparer.Ordinal);
}

public sealed class AssistToolPresentationAdapter : BuiltInToolPresentationAdapter
{
    protected override IReadOnlySet<string> Names { get; } = AssistToolInfo.Catalog.Keys.ToFrozenSet(StringComparer.Ordinal);

    public override ToolCallPresentation DescribeCall(ToolRef tool, JsonElement? arguments)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var detail = Argument(arguments, "file") ?? Argument(arguments, "id") ?? Argument(arguments, "project")
            ?? Argument(arguments, "query") ?? Argument(arguments, "session");
        return new ToolCallPresentation(AssistToolInfo.Catalog[tool.Name].Title, detail, tool.Name switch
        {
            "apply_change" => ToolSafety.Mutating,
            "session_load" => ToolSafety.Destructive,
            _ => ToolSafety.ReadOnly
        });
    }

    protected override ToolResultPresentation Describe(ToolRef tool, JsonElement? arguments,
        JsonElement? structured, ToolCallResult result)
    {
        var facts = new List<ToolFact>();
        if (Text(structured, "tier") is { } tier) facts.Add(new("Source", tier));
        foreach (var key in new[] { "generation", "count", "errors", "files", "edits" })
            if (Number(structured, key) is { } n) facts.Add(new(key, n.ToString(CultureInfo.InvariantCulture)));
        if (ArgumentArray(structured, "projects") is { } projects)
            facts.Add(new("Projects", projects.GetArrayLength().ToString(CultureInfo.InvariantCulture)));
        var stale = Flag(structured, "stale");
        var refused = Text(structured, "tier") == "refused" || tool.Name == "apply_change" && !Flag(structured, "applied");
        var warning = tool.Name == "validate_change" && !Flag(structured, "valid") || stale || refused || Number(structured, "errors") > 0 || Flag(structured, "truncated");
        var summary = stale ? "Sources changed. Reload the C# session." : refused ? Text(structured, "reason") ?? "Change refused"
            : AssistToolInfo.Catalog[tool.Name].Title;
        var severity = warning ? ToolResultSeverity.Warning : ToolResultSeverity.Ok;
        if (ArgumentArray(structured, "edits") is { } edits && edits.GetArrayLength() > 0)
        {
            var diff = new StringBuilder();
            foreach (var edit in edits.EnumerateArray())
            {
                if (edit.ValueKind != JsonValueKind.Object) continue;
                diff.Append("@@ ").Append(Text(edit, "file")).Append(' ').Append(Text(edit, "span")).AppendLine(" @@");
                foreach (var (field, prefix) in new[] { ("before", "-"), ("after", "+") })
                    if (Text(edit, field) is { Length: > 0 } text)
                        foreach (var line in text.ReplaceLineEndings("\n").Split('\n')) diff.Append(prefix).AppendLine(line);
            }
            return new(summary, severity, facts, diff.ToString(), ToolBodyFormat.Diff);
        }

        return new(summary, severity, facts, FirstText(result));
    }
}
