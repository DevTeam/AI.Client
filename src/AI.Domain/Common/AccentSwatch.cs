namespace AI.Domain.Common;

/// <summary>
/// The accent swatches a person may paint something in: the same eight hues Settings offers as the
/// accent colour of the application. The name is what is stored and what every place that draws the
/// colour hands to the stylesheet as <c>var(--accent-swatch-&lt;name&gt;)</c>; anything else is
/// refused, so a stored document can never paint a colour the palette does not have.
/// </summary>
public static class AccentSwatch
{
    public static readonly IReadOnlyList<string> All =
        ["blue", "teal", "green", "amber", "orange", "pink", "purple", "indigo"];

    /// <summary>The swatch a person asked for, in the palette's spelling, or null to take the colour off.</summary>
    /// <exception cref="DomainException">The colour is not one of <see cref="All"/>.</exception>
    public static string? Normalize(string? swatch)
    {
        if (swatch is null) return null;
        var trimmed = swatch.Trim();
        if (trimmed.Length == 0) return null;
        if (All.FirstOrDefault(item => string.Equals(item, trimmed, StringComparison.OrdinalIgnoreCase)) is { } known)
            return known;
        throw new DomainException(
            $"'{swatch}' is not an accent swatch. Use one of: {string.Join(", ", All)}.");
    }
}
