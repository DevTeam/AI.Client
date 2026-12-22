namespace AI.Contracts.Projects;

public sealed record ProjectDetails(
    Guid Id,
    string Name,
    string Description,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision,
    IReadOnlyList<DirectoryGrantSettings> DirectoryGrants,
    IReadOnlyList<McpServerSettings> McpServers,
    IReadOnlyList<ToolPolicySettings> ToolPolicies,
    Guid? ConnectionId = null,
    string? IdeWorkspaceRoot = null,
    string? PrimaryDirectory = null,
    string? Color = null)
{
    public DirectoryGrantSettings? GetContextDirectory() =>
        DirectoryGrants.FirstOrDefault(grant => grant.CanonicalRoot == PrimaryDirectory)
        ?? (DirectoryGrants.Count == 0 ? null : DirectoryGrants[0]);
}
