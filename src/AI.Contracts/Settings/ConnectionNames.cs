namespace AI.Contracts.Settings;

/// <summary>
/// Naming rules shared by the Host (which duplicates a connection) and the settings import
/// (which adds or replaces one), so both produce the same "name (2)" kind of unique name.
/// </summary>
public sealed class ConnectionNames : IConnectionNames
{
    /// <summary><paramref name="name"/>, or "name (2)", "name (3)" … when it is taken.</summary>
    public string UniqueName(string name, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = name;
        for (var index = 2; names.Contains(candidate); index++) candidate = $"{name} ({index})";
        return candidate;
    }
}
