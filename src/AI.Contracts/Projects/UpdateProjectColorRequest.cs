namespace AI.Contracts.Projects;

/// <summary>
/// Paints a project in an accent swatch or takes the colour off, leaving its name, description and
/// connection alone.
/// </summary>
/// <param name="Color">One of the accent swatches by name (<c>teal</c>, <c>amber</c>, …), or null
/// for no colour of its own.</param>
public sealed record UpdateProjectColorRequest(string? Color, long Revision);
