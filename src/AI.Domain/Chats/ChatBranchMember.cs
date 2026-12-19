namespace AI.Domain.Chats;

/// <summary>
/// The teammate a branch belongs to in team work: a short name unique in the team, its role, and
/// the colour every place that shows it draws it in. One identity, so the branch title, the message
/// headers and the transcript name the teammate the same way; see docs/34-asides-and-team-messages.md.
/// </summary>
public sealed record ChatBranchMember(string Name, string Role, string Color)
{
    /// <summary>
    /// The accent swatches a teammate is given, in the order they are handed out. Blue, the default
    /// accent, comes last so the first teammates stand apart from the application's own accent.
    /// </summary>
    public static readonly IReadOnlyList<string> Colors = ["teal", "amber", "purple", "green", "pink", "orange", "indigo", "blue"];

    /// <summary>
    /// The colour a teammate accepted now is given: the first one none of the colours already worn
    /// is, or past the last colour one that repeats. Called where the fork is accepted, so the
    /// colour belongs to the submission rather than to the order the branches happen to be written
    /// in — the domain keeps it as long as it is still free.
    /// </summary>
    public static string Next(IEnumerable<string> worn) =>
        Colors.FirstOrDefault(item => !worn.Contains(item))
        ?? Colors[worn.Count() % Colors.Count];

    public string Label => $"{Name} · {Role}";
}
