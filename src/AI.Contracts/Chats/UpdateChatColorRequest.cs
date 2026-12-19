namespace AI.Contracts.Chats;

/// <summary>
/// Paints a chat in an accent swatch or takes the colour off, leaving its title and its order alone.
/// </summary>
/// <param name="Color">One of the accent swatches by name (<c>teal</c>, <c>amber</c>, …), or null
/// for no colour of its own.</param>
public sealed record UpdateChatColorRequest(string? Color, long Revision);
