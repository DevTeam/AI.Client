namespace AI.Contracts.Settings;

/// <summary>
/// Naming rules for connection names: shared by the Host (which duplicates a connection) and the
/// settings import (which adds or replaces one), so both produce the same "name (2)" kind of name.
/// </summary>
public interface IConnectionNames
{
    /// <summary><paramref name="name"/>, or "name (2)", "name (3)" … when it is taken.</summary>
    string UniqueName(string name, IEnumerable<string> taken);
}
