namespace AI.Contracts.Skills;

/// <summary>
/// The words a skill is shown by. The Agent Skills format requires the <c>name</c> line to be the
/// skill's directory name, which is its id, so the readable title is made from the id here instead
/// of being stored in the file: <c>jira-issue-review</c> is "JIRA issue review".
/// </summary>
public static class SkillNames
{
    /// <summary>An abbreviation keeps its official spelling, as docs/27-skills.md asks.</summary>
    private static readonly Dictionary<string, string> Abbreviations = new(StringComparer.Ordinal)
    {
        ["1c"] = "1C", ["ai"] = "AI", ["api"] = "API", ["bsl"] = "BSL", ["ci"] = "CI", ["cli"] = "CLI",
        ["confluence"] = "Confluence", ["cs"] = "C#", ["csharp"] = "C#", ["dcs"] = "DCS",
        ["devops"] = "DevOps", ["dotnet"] = ".NET", ["e2e"] = "E2E", ["edt"] = "EDT",
        ["er"] = "ER", ["http"] = "HTTP", ["ide"] = "IDE", ["jira"] = "JIRA", ["json"] = "JSON",
        ["mcp"] = "MCP", ["mcpb"] = "MCPB", ["nuget"] = "NuGet", ["pr"] = "PR", ["qa"] = "QA", ["rls"] = "RLS",
        ["svg"] = "SVG", ["ui"] = "UI", ["wsl"] = "WSL", ["xml"] = "XML",
    };

    /// <summary>The id as words with its first letter capitalized, so the slash list groups by domain.</summary>
    public static string Title(string id)
    {
        if (string.IsNullOrEmpty(id)) return id;
        var words = id.Split('-').Select(word => Abbreviations.TryGetValue(word, out var spelling) ? spelling : word).ToArray();
        words[0] = char.ToUpperInvariant(words[0][0]) + words[0][1..];
        return string.Join(' ', words);
    }

    /// <summary>
    /// The id a name stands for. The format has no id field, so this is where every document's id
    /// comes from: a name that is already one keeps it, and a readable title is turned into it, so
    /// "PDF tools" is <c>pdf-tools</c> and "Release notes (2)" is <c>release-notes-2</c>.
    /// </summary>
    public static string IdFromName(string name)
    {
        if (IsSlug(name)) return name;
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var character in name.Trim().ToLowerInvariant())
        {
            if (character is >= 'a' and <= 'z' or >= '0' and <= '9') builder.Append(character);
            else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
        }

        var slug = builder.ToString().Trim('-');
        // The Agent Skills format allows a name to start with a digit, so "1C code" is "1c-code".
        return slug.Length <= 64 ? slug : slug[..64].TrimEnd('-');
    }

    /// <summary>
    /// Whether a value is a skill name in the Agent Skills form: 1 to 64 lowercase letters, digits
    /// and hyphens, with no hyphen at either end and no two in a row. A digit may come first, as
    /// "1c-code" does.
    /// </summary>
    public static bool IsSlug(string name) => name.Length is >= 1 and <= 64
        && name[0] != '-' && name[^1] != '-'
        && !name.Contains("--", StringComparison.Ordinal)
        && name.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
}
