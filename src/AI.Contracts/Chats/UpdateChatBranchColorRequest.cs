namespace AI.Contracts.Chats;

/// <summary>
/// Paints a branch in an accent swatch of its own or takes that colour off. A branch never takes
/// the chat's colour, so clearing it leaves the branch drawn as an ordinary branch.
/// </summary>
/// <param name="Color">One of the accent swatches by name (<c>teal</c>, <c>amber</c>, …), or null.</param>
public sealed record UpdateChatBranchColorRequest(string? Color, long Revision);
