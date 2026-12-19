// ReSharper disable NotAccessedPositionalProperty.Global

namespace AI.Contracts.Projects;

public sealed record ProjectSummary(Guid Id, string Name, string Description, DateTimeOffset UpdatedAt, long Revision,
    Guid? ConnectionId = null, bool IsPinned = false, bool IsIdeWorkspace = false, string? PrimaryDirectory = null,
    string? Color = null);
