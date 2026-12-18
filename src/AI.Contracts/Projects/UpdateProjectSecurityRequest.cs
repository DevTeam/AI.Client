namespace AI.Contracts.Projects;

public sealed record UpdateProjectSecurityRequest(
    long Revision,
    IReadOnlyList<DirectoryGrantSettings> DirectoryGrants,
    IReadOnlyList<McpServerSettings> McpServers,
    IReadOnlyList<ToolPolicySettings> ToolPolicies,
    string? PrimaryDirectory = null,
    bool ClearPrimaryDirectory = false);
