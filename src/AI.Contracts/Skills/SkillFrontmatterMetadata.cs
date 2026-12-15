namespace AI.Contracts.Skills;

using System.Text.RegularExpressions;

/// <summary>String values in the metadata map of a skill document.</summary>
public static class SkillFrontmatterMetadata
{
    /// <summary>
    /// The string values of the <c>metadata</c> map: either one flow mapping on its line, as
    /// <c>metadata: { icon: eye, kind: playbook }</c>, or a block of <c>key: value</c> lines indented
    /// below it. Values are taken as written, which is what the format allows a map to hold.
    /// </summary>
    public static Dictionary<string, string> Read(IReadOnlyList<string> lines, int end)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 1; index < end; index++)
        {
            var line = lines[index];
            if (!line.StartsWith("metadata:", StringComparison.Ordinal)) continue;
            var inline = line["metadata:".Length..].Trim();
            if (inline.StartsWith('{') && inline.EndsWith('}'))
            {
                foreach (var pair in FlowFields(inline[1..^1]))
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

    /// <summary>Sets a YAML scalar in the <c>metadata</c> map, or removes the field when the value is null.</summary>
    public static void Set(List<string> lines, int end, string key, string? value)
    {
        var header = lines.FindIndex(1, end - 1, line => line.StartsWith("metadata:", StringComparison.Ordinal));
        if (header < 0)
        {
            if (value is not null) lines.InsertRange(end, ["metadata:", $"  {key}: {value}"]);
            return;
        }
        var inline = lines[header]["metadata:".Length..].Trim();
        if (inline.StartsWith('{') && inline.EndsWith('}'))
        {
            var pairs = FlowFields(inline[1..^1]).Where(pair => !MatchesKey(pair, key)).ToList();
            if (value is not null) pairs.Add($"{key}: {value}");
            if (pairs.Count == 0) lines.RemoveAt(header);
            else lines[header] = $"metadata: {{ {string.Join(", ", pairs)} }}";
            return;
        }

        var last = header;
        while (last + 1 < end && lines[last + 1] is { Length: > 0 } nested && nested[0] is ' ' or '\t') last++;
        var keyLine = lines.FindIndex(header + 1, last - header, line => MatchesKey(line, key));
        if (value is null)
        {
            if (keyLine >= 0) lines.RemoveAt(keyLine);
            if (keyLine >= 0 && last == header + 1 && inline.Length == 0) lines.RemoveAt(header);
        }
        else if (keyLine >= 0)
        {
            var line = lines[keyLine];
            lines[keyLine] = $"{line[..(line.Length - line.TrimStart().Length)]}{key}: {value}";
        }
        else
        {
            var indent = last == header ? "  " : lines[last][..(lines[last].Length - lines[last].TrimStart().Length)];
            lines.Insert(last + 1, $"{indent}{key}: {value}");
        }
    }

    private static bool MatchesKey(string pair, string key)
    {
        var separator = pair.IndexOf(':');
        return separator > 0 && Unquote(pair[..separator].Trim()) == key;
    }

    private static IEnumerable<string> FlowFields(string text)
    {
        var start = 0;
        foreach (Match match in Regex.Matches(text, """'(?:''|[^'])*'|"(?:\\.|[^"\\])*"|,"""))
        {
            if (match.Value != ",") continue;
            if (text[start..match.Index].Trim() is { Length: > 0 } pair) yield return pair;
            start = match.Index + 1;
        }
        if (text[start..].Trim() is { Length: > 0 } last) yield return last;
    }

    /// <summary>
    /// A scalar without its YAML quoting. Double quotes make their escapes literal again, which is
    /// what a JSON schema written as <c>"{\"type\":\"object\"}"</c> needs to come back whole.
    /// </summary>
    public static string Unquote(string value) => value.Length >= 2 && value[0] == value[^1]
        ? value[0] switch { '"' => Unescape(value[1..^1]), '\'' => value[1..^1].Replace("''", "'"), _ => value }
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
}
