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
        ["mcp"] = "MCP", ["nuget"] = "NuGet", ["pr"] = "PR", ["qa"] = "QA", ["rls"] = "RLS",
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

    /// <summary>Whether a value is the one form the format allows for a name: lowercase words joined by single hyphens.</summary>
    public static bool IsSlug(string name) => name.Length is >= 1 and <= 64
        && name[0] != '-' && name[^1] != '-'
        && !name.Contains("--", StringComparison.Ordinal)
        && name.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
}
