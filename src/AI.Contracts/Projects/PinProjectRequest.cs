namespace AI.Contracts.Projects;

/// <summary>Pins or unpins a project in the sidebar.</summary>
public sealed record PinProjectRequest(bool IsPinned);
