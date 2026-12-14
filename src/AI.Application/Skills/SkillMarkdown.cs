namespace AI.Application.Skills;

using System.Text.Json;
using AI.Contracts.Skills;
using Json.Schema;
using Schemas;

public static class SkillMarkdown
{
    public const int MaxLength = 48_000;
    public const int MaxNameLength = 120;
    // A description holds the phrasings routing matches a request against; the Agent Skills limit
    // is 1024, so this Host accepts exactly that much.
    public const int MaxDescriptionLength = 1_024;
    public const int MaxSummaryLength = 120;

    /// <summary>
    /// The parameters a skill receives when its document declares none: a file written for another
    /// client carries only a name and a description, and its inline text is the whole input.
    /// </summary>
    private static readonly JsonElement ArgumentsSchema = JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new { arguments = new { type = "string" } },
        additionalProperties = false,
    });

    public static SkillDefinition Parse(string content, string source, Guid? projectId = null)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > MaxLength)
            throw new ArgumentException($"SKILL.md must contain 1 to {MaxLength} characters.");
        var lines = content.ReplaceLineEndings("\n").Split('\n');
        if (lines.Length < 4 || lines[0] != "---") throw new ArgumentException("SKILL.md needs frontmatter.");
        var end = Array.IndexOf(lines, "---", 1);
        if (end < 2 || end == lines.Length - 1) throw new ArgumentException("SKILL.md has incomplete frontmatter.");
        // The format allows a `metadata` map of string values, which is where this Host keeps what
        // the format has no field for. A field on its own line still wins, so a file written before
        // the move keeps working.
        var metadata = Metadata(lines, 1, end);
        string? Field(string key) => lines.Skip(1).Take(end - 1)
            .Where(line => line.StartsWith(key + ": ", StringComparison.Ordinal))
            .Select(line => line[(key.Length + 2)..].Trim())
            .FirstOrDefault() ?? metadata.GetValueOrDefault(key);
        // The format requires `name` and a `description`. The name is the skill's directory name, so a
        // document of this format names itself with its id; a document written for another client may
        // still carry a readable title there, which is kept as the name it is shown by.
        var declaredName = Field("name") ?? throw new ArgumentException("SKILL.md needs name.");
        var id = Field("id") ?? Slug(declaredName);
        if (string.IsNullOrEmpty(id))
            throw new ArgumentException("SKILL.md needs an id, or a name to make one from.");
        if (!IsCommand(id))
            throw new ArgumentException("Skill id must be lowercase letters, digits and hyphens, starting with a letter.");
        var name = SkillNames.IsSlug(declaredName) ? SkillNames.Title(id) : declaredName;
        if (SkillNames.IsSlug(declaredName) && declaredName != id)
            throw new ArgumentException("A skill name spelled as its id must equal that id, which is its directory name.");
        var aliases = ListItems(Field("aliases")).ToArray();
        if (aliases.Length > 8 || aliases.Any(alias => !IsAlias(alias) || alias == id)
            || aliases.Distinct(StringComparer.Ordinal).Count() != aliases.Length)
            throw new ArgumentException("Skill aliases are up to 8 distinct commands spelled like an id, which may also start with a digit and end in #, and different from it.");
        var icon = Field("icon");
        if (icon is not null && !SkillIcons.IsValid(icon))
            throw new ArgumentException($"Skill icon must be one of: {string.Join(", ", SkillIcons.Names)}; "
                + $"or SVG path data on a 24x24 grid, starting with M, up to {SkillIcons.MaxPathLength} characters.");
        var description = Field("description") ?? throw new ArgumentException("SKILL.md needs description.");
        // The description is what routing matches a request against, so it has room for the
        // phrasings people use, not just a one-line summary.
        if (name.Length > MaxNameLength || description.Length > MaxDescriptionLength)
            throw new ArgumentException($"A skill name is up to {MaxNameLength} characters and a description up to {MaxDescriptionLength}.");
        // The brief catalog has 60 characters per skill, so a summary states the purpose in one short line;
        // a longer one would be cut there just like the description it replaces.
        var summary = Field("summary");
        if (summary is { Length: > MaxSummaryLength })
            throw new ArgumentException($"A skill summary is up to {MaxSummaryLength} characters.");
        var parameters = Field("parameters") is { } parametersText ? Schema(parametersText, "parameters") : ArgumentsSchema;
        // Agent Skills declares the tools on one `allowed-tools` line and keeps them either as a
        // space-separated list, as Claude Code writes them, or as a YAML/JSON array. The older `tools`
        // line of this Host is read as well, so a skill saved before the field was renamed still runs.
        var tools = ToolNames(Field("allowed-tools"), legacy: false)
            .Concat(ToolNames(Field("tools"), legacy: true)).Distinct(StringComparer.Ordinal).ToArray();
        // `allowed-tools` is the only tool declaration the format has, so a document that names tools
        // and no kind is the playbook the calling model follows; an empty list declares nothing.
        var kind = Field("kind") ?? (tools.Length > 0 ? SkillKinds.Playbook : SkillKinds.Generic);
        if (kind is not (SkillKinds.Generic or SkillKinds.Playbook or SkillKinds.Executor))
            throw new ArgumentException("Skill kind must be generic, playbook or executor.");
        if (kind == SkillKinds.Executor && source != "Built-in")
            throw new ArgumentException("Only bundled skills can be executors.");
        var result = Field("result") is { } resultText ? Schema(resultText, "result") : (JsonElement?)null;
        if (kind == SkillKinds.Playbook && result is not null)
            throw new ArgumentException("A playbook has no result schema; the calling model reports its outcome.");
        if (tools.Length > 0 && kind != SkillKinds.Playbook)
            throw new ArgumentException("Only playbooks declare tools; a generic skill receives its data in parameters.");
        var enabled = Field("enabled") is not { } enabledText || bool.Parse(enabledText);
        var revision = Field("revision") is { } revisionText
            ? long.Parse(revisionText, System.Globalization.CultureInfo.InvariantCulture) : 0;
        SkillTrigger? trigger = null;
        if (Field("trigger") is { } triggerText)
        {
            if (kind != SkillKinds.Playbook)
                throw new ArgumentException("Only playbooks may declare a trigger.");
            trigger = JsonSerializer.Deserialize<SkillTrigger>(triggerText, JsonSerializerOptions.Web);
            if (trigger is not { Event: SkillTrigger.UserActivityChanged, When: "active", IdleSeconds: >= 5 and <= 3_600,
                InactivityGraceSeconds: >= 0 and <= 60 })
                throw new ArgumentException("The user_activity_changed trigger requires when=active and idleSeconds from 5 to 3600.");
        }
        int? contextTurns = Field("context_turns") is { } contextTurnsText
            ? int.Parse(contextTurnsText, System.Globalization.CultureInfo.InvariantCulture) : null;
        var finishOnSuccess = Field("finish_on_success") is { } finishText ? JsonSerializer.Deserialize<string[]>(finishText) : null;
        if ((contextTurns is not null || finishOnSuccess is not null) && kind != SkillKinds.Playbook
            || contextTurns is < 1 or > 20
            || finishOnSuccess?.Any(tool => !tools.Contains(tool, StringComparer.Ordinal)) == true)
            throw new ArgumentException("A playbook may set context_turns from 1 to 20 and finish_on_success to tools it declares.");
        return new SkillDefinition(id, name, description, source, content, enabled, parameters, result,
            tools, projectId, revision, kind, aliases, icon, trigger, contextTurns, finishOnSuccess, summary,
            UserInvocable: Field("user-invocable") is not { } userInvocable || bool.Parse(userInvocable),
            DisableModelInvocation: Field("disable-model-invocation") is { } modelInvocation && bool.Parse(modelInvocation),
            ArgumentHint: Field("argument-hint"), Fork: Field("context") == "fork");
    }

    public static string WithMetadata(string content, long revision, bool enabled)
    {
        var lines = content.ReplaceLineEndings("\n").Split('\n').ToList();
        if (lines.Count < 2 || lines[0] != "---" || !lines.Skip(1).Contains("---"))
            throw new ArgumentException("SKILL.md needs frontmatter.");
        var end = lines.IndexOf("---", 1);
        // Revision and the switch are this Host's bookkeeping: the format has no field for them, so
        // they live in its `metadata` map and never on a line of their own.
        lines.RemoveAll(line => line.StartsWith("revision: ", StringComparison.Ordinal)
            || line.StartsWith("enabled: ", StringComparison.Ordinal));
        end = lines.IndexOf("---", 1);
        SetMetadata(lines, end, "revision", revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SetMetadata(lines, end, "enabled", enabled.ToString().ToLowerInvariant());
        return string.Join('\n', lines);
    }

    /// <summary>
    /// The string values of the <c>metadata</c> map: either one flow mapping on its line, as
    /// <c>metadata: { icon: eye, kind: playbook }</c>, or a block of <c>key: value</c> lines indented
    /// below it. Values are taken as written, which is what the format allows a map to hold.
    /// </summary>
    private static Dictionary<string, string> Metadata(string[] lines, int start, int end)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = start; index < end; index++)
        {
            var line = lines[index];
            if (!line.StartsWith("metadata:", StringComparison.Ordinal)) continue;
            var inline = line["metadata:".Length..].Trim();
            if (inline.StartsWith('{') && inline.EndsWith('}'))
            {
                foreach (var pair in inline[1..^1].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var separator = pair.IndexOf(':', StringComparison.Ordinal);
                    if (separator <= 0) continue;
                    var key = Unquote(pair[..separator].Trim());
                    if (key.Length > 0) values[key] = Unquote(pair[(separator + 1)..].Trim());
                }
            }
            for (var nested = index + 1; nested < end && lines[nested] is { Length: > 0 } item && item[0] is ' ' or '\t'; nested++)
            {
                var pair = item.Trim();
                var separator = pair.IndexOf(':', StringComparison.Ordinal);
                if (separator <= 0) continue;
                var key = Unquote(pair[..separator].Trim());
                if (key.Length > 0) values[key] = Unquote(pair[(separator + 1)..].Trim());
            }
        }
        return values;
    }

    /// <summary>Writes one value into the <c>metadata</c> block, adding the block or the key when absent.</summary>
    private static void SetMetadata(List<string> lines, int end, string key, string value)
    {
        var header = lines.FindIndex(1, end - 1, line => line.StartsWith("metadata:", StringComparison.Ordinal));
        if (header < 0)
        {
            lines.InsertRange(end, ["metadata:", $"  {key}: {value}"]);
            return;
        }
        var inline = lines[header]["metadata:".Length..].Trim();
        if (inline.StartsWith('{') && inline.EndsWith('}'))
        {
            var pairs = inline[1..^1].Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Trim()).Where(pair => pair.Length > 0).ToList();
            var existing = pairs.FindIndex(pair => pair.StartsWith(key + ":", StringComparison.Ordinal));
            if (existing >= 0) pairs[existing] = $"{key}: {value}";
            else pairs.Add($"{key}: {value}");
            lines[header] = $"metadata: {{ {string.Join(", ", pairs)} }}";
            return;
        }
        var last = header;
        while (last + 1 < end && lines[last + 1] is { Length: > 0 } nested && nested[0] is ' ' or '\t') last++;
        var keyLine = lines.FindIndex(header + 1, last - header, line => line.TrimStart().StartsWith(key + ":", StringComparison.Ordinal));
        if (keyLine >= 0) lines[keyLine] = $"  {key}: {value}";
        else if (last == header) lines.Insert(header + 1, $"  {key}: {value}");
        else lines.Insert(last + 1, $"  {key}: {value}");
    }

    /// <summary>
    /// A scalar without its YAML quoting. Double quotes make their escapes literal again, which is
    /// what a JSON schema written as <c>"{\"type\":\"object\"}"</c> needs to come back whole.
    /// </summary>
    private static string Unquote(string value) => value.Length >= 2 && value[0] == value[^1]
        ? value[0] == '"' ? Unescape(value[1..^1]) : value[1..^1]
        : value;

    private static string Unescape(string value)
    {
        if (!value.Contains('\\', StringComparison.Ordinal)) return value;
        var builder = new System.Text.StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != '\\' || index + 1 == value.Length)
            {
                builder.Append(value[index]);
                continue;
            }
            var escaped = value[++index];
            builder.Append(escaped switch { 'n' => '\n', 't' => '\t', 'r' => '\r', '0' => '\0', _ => escaped });
        }
        return builder.ToString();
    }

    /// <summary>The instructions after the frontmatter, which is what a playbook hands to the calling model.</summary>
    public static string Body(string content)
    {
        var lines = content.ReplaceLineEndings("\n").Split('\n');
        var end = Array.IndexOf(lines, "---", 1);
        return string.Join('\n', lines.Skip(end + 1)).Trim();
    }

    /// <summary>
    /// As <see cref="Body"/>, but cut to a number of characters a single tool result can carry. A later
    /// turn compacts an old tool result to its beginning and end, so a playbook the model returns for
    /// later steps has to fit that shape; the cut lands on a line break and the caller says where the
    /// rest is read.
    /// </summary>
    public static string Body(string content, int limit)
    {
        var body = Body(content);
        if (body.Length <= limit) return body;
        var lineBreak = body.LastIndexOf('\n', Math.Min(limit, body.Length - 1));
        return body[..(lineBreak > limit / 2 ? lineBreak : limit)].TrimEnd();
    }

    /// <summary>
    /// Tool names of an <c>allowed-tools</c> line, whose list may be space- or comma-separated or a
    /// JSON array, or of the older <c>tools</c> array. A skill written for another client names tools
    /// this Host does not have, such as <c>Bash(git:*)</c>, and those names are dropped instead of
    /// failing the save; a malformed name in this Host's own <c>tools</c> array is still an error.
    /// </summary>
    private static List<string> ToolNames(string? text, bool legacy)
    {
        // MCP servers name tools in any case (1C_EditMetadata), and a skill names them without the
        // per-installation mcp_<server id>__ prefix, so the name is kept as the server spells it.
        var kept = new List<string>();
        foreach (var name in ListItems(text))
        {
            if (IsToolName(name)) kept.Add(name);
            else if (legacy)
                throw new ArgumentException("Tool names must be letters, digits, underscores and hyphens, up to 64 characters.");
        }
        return kept;
    }

    /// <summary>
    /// The items of a one-line list: space-separated like the Agent Skills <c>allowed-tools</c> line,
    /// comma-separated as YAML writes a flow sequence, or a JSON array, which is how this Host wrote
    /// <c>aliases</c> and <c>tools</c> before both became the standard line.
    /// </summary>
    private static List<string> ListItems(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (text.TrimStart().StartsWith('[')) return JsonSerializer.Deserialize<string[]>(text)?.ToList() ?? [];
        return text.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private static bool IsToolName(string name) => name.Length is >= 1 and <= 64
        && name.All(character => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-');

    // An alias is only ever compared as text, so unlike an id it may start with a digit, as "1c-code" does.
    private static bool IsAlias(string text) =>
        IsCommand(text, true) || text.Length is >= 2 and <= 64 && text[^1] == '#' && IsCommand(text[..^1], true);

    private static bool IsCommand(string text, bool digitFirst = false) =>
        text.Length is >= 1 and <= 64 && (text[0] is >= 'a' and <= 'z' || digitFirst && text[0] is >= '0' and <= '9')
        && text[^1] != '-'
        && text.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    /// <summary>The id a document without one gets from its name: "JIRA issue review" is <c>jira-issue-review</c>.</summary>
    private static string Slug(string name)
    {
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var character in name.Trim().ToLowerInvariant())
        {
            if (character is >= 'a' and <= 'z' or >= '0' and <= '9') builder.Append(character);
            else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
        }
        return builder.ToString().Trim('-');
    }

    private static JsonElement Schema(string text, string field)
    {
        var element = JsonSerializer.Deserialize<JsonElement>(text);
        if (element.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("A skill schema must be a JSON object.");
        try { _ = JsonSchema.Build(element, JsonSchemas.Isolated()); }
        catch (JsonSchemaException error)
        {
            throw new ArgumentException($"SKILL.md {field} must be a valid JSON Schema. {error.Message} "
                + "For object inputs, use type: object and declare fields inside properties.", error);
        }
        return element;
    }
}
