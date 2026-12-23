namespace AI.Domain.Chats;

/// <summary>
/// The teammate a branch belongs to in team work: a short name unique in the team, its role, and
/// the colour every place that shows it draws it in. One identity, so the branch title, the message
/// headers and the transcript name the teammate the same way; see docs/34-asides-and-team-messages.md.
/// </summary>
public sealed record ChatBranchMember(string Name, string Role, string Color)
{
    public static readonly IReadOnlyList<string> Colors = Common.AccentSwatch.All;

    /// <summary>Maximise the distance to the nearest occupied hue. Keep the original
    /// teal start and rotate through the palette once all colours are in use.</summary>
    public static string Next(IEnumerable<string> worn)
    {
        var palette = AI.Shared.AccentCatalog.Coordinates;
        var used = worn.Where(palette.ContainsKey).ToArray();
        if (used.Length == 0) return "teal";
        return Colors.Where(name => !used.Contains(name))
            .MaxBy(name => used.Min(other =>
            {
                var (a, b) = palette[name];
                var (x, y) = palette[other];
                return (a - x) * (a - x) + (b - y) * (b - y);
            })) ?? Colors[used.Length % Colors.Count];
    }

    public string Label => $"{Name} · {Role}";
}
