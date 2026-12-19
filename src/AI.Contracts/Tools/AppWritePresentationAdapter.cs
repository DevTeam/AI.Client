using System.Globalization;
using System.Text.Json;

namespace AI.Contracts.Tools;

/// <summary>
/// Describes a change to the application's own data. The tools report their effect in words as
/// part of the result, so the row says what actually happened — including when nothing did,
/// because the call was a dry run, lost a revision race, or repeated one that had already landed.
/// </summary>
public sealed class AppWritePresentationAdapter : BuiltInToolPresentationAdapter
{
    protected override IReadOnlySet<string> Names { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "app_chats", "app_runs", "app_resources", "app_projects", "app_security", "app_memory", "app_instructions", "app_skills", "app_schedule",
    };

    protected override string Prefix => ToolRef.AppPrefix;

    public override ToolCallPresentation DescribeCall(ToolRef tool, JsonElement? arguments)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var operation = Argument(arguments, "operation");
        var detail = Argument(arguments, "title") ?? Argument(arguments, "name") ?? Argument(arguments, "content");
        return new ToolCallPresentation(
            operation is { Length: > 0 } ? AppReadPresentationAdapter.Spaced(operation)
                : tool.Name == "app_instructions" ? "Update instructions" : tool.FallbackLabel,
            detail is { Length: > 0 } ? Trim(detail) : null,
            (tool.Name, operation) switch
            {
                ("app_schedule", "Get") or ("app_security", "TestImageInput") => ToolSafety.ReadOnly,
                ("app_runs", "ClearAll" or "Discard" or "SendQueuedNow" or "ClearQueue" or "RemoveQueued") =>
                    ToolSafety.Destructive,
                ("app_resources", "Create" or "CreateReview" or "UpdateReview") => ToolSafety.Mutating,
                ("app_chats", "Color" or "ColorBranch") => ToolSafety.Mutating,
                ("app_projects", "Pin" or "Reorder" or "Color") => ToolSafety.Mutating,
                ("app_runs" or "app_schedule", _) or ("app_memory", not "Delete") => ToolSafety.Mutating,
                _ => ToolSafety.Destructive
            });
    }

    public override ToolResultPresentation DescribeResult(ToolRef tool, JsonElement? arguments, ToolCallResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var structured = result.StructuredContent is { ValueKind: JsonValueKind.Object } value ? value : (JsonElement?)null;
        var effect = Text(structured, "effect");
        var status = Text(structured, "status");
        var error = Text(structured, "error");
        var facts = new List<ToolFact>();
        if (status is { Length: > 0 }) facts.Add(new ToolFact("Status", status));
        if (Size(structured, "revision") is { } revision and > 0)
            facts.Add(new ToolFact("Revision", revision.ToString(CultureInfo.InvariantCulture)));
        foreach (var name in new[] { "projectId", "chatId", "branchId", "messageId" })
            if (Text(structured, name) is { Length: > 0 } id)
                facts.Add(new ToolFact(AppReadPresentationAdapter.Spaced(name), id));
        if (Flag(structured, "replayed"))
            facts.Add(new ToolFact("Replayed", "this operation id had already been processed"));

        // A conflict and a dry run both leave the data untouched, which the user should notice
        // without it reading as a failure of the tool itself.
        if (error is { Length: > 0 })
            return new ToolResultPresentation(error, status == "Conflict" ? ToolResultSeverity.Warning : ToolResultSeverity.Error,
                facts, effect);
        if (result.IsError)
            return new ToolResultPresentation("Failed", ToolResultSeverity.Error, facts, FirstText(result));
        return new ToolResultPresentation(
            effect is { Length: > 0 } ? effect : tool.FallbackLabel,
            Flag(structured, "dryRun") ? ToolResultSeverity.Warning : ToolResultSeverity.Ok,
            facts,
            null);
    }

    protected override ToolResultPresentation Describe(
        ToolRef tool, JsonElement? arguments, JsonElement? structured, ToolCallResult result) =>
        throw new NotSupportedException("This adapter describes results itself.");

    private static string Trim(string value) => value.Length <= 80 ? value : value[..79] + "…";
}
