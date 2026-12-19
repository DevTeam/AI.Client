namespace AI.Domain.Projects;

using Common;

public sealed class Project
{
    private readonly Dictionary<DirectoryGrantId, DirectoryGrant> _directoryGrants = [];
    private readonly Dictionary<McpServerId, McpServerBinding> _mcpServers = [];
    private readonly Dictionary<ToolIdentity, ToolPolicy> _toolPolicies = [];

    public Project(
        ProjectId id,
        string name,
        string? description,
        DateTimeOffset createdAt,
        string? ideWorkspaceRoot = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("Project name cannot be empty.");
        }

        Id = id;
        Name = name.Trim();
        Description = description?.Trim() ?? string.Empty;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
        IdeWorkspaceRoot = ideWorkspaceRoot;
    }

    public ProjectId Id { get; }

    public string Name { get; private set; }

    public string Description { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public DateTimeOffset UpdatedAt { get; private set; }
    public string? IdeWorkspaceRoot { get; private set; }

    public void BindIdeWorkspace(string root) => IdeWorkspaceRoot ??= root;

    public string? PrimaryDirectory { get; private set; }

    /// <summary>
    /// The accent swatch the project is painted in, or null for no colour of its own. It only
    /// changes how the project is drawn: nothing is decided by it, so it takes no part in any rule.
    /// </summary>
    public string? Color { get; private set; }

    public void SetColor(string? color, DateTimeOffset updatedAt)
    {
        EnsureTimestampDoesNotMoveBackwards(updatedAt);
        Color = AccentSwatch.Normalize(color);
        UpdatedAt = updatedAt;
    }

    /// <summary>Restores a colour written by an older build without touching the project's timestamp.</summary>
    public void RestoreColor(string? color) => Color = AccentSwatch.Normalize(color);

    public void SetPrimaryDirectory(string? root, DateTimeOffset updatedAt)
    {
        if (root is not null) ArgumentException.ThrowIfNullOrWhiteSpace(root);
        EnsureTimestampDoesNotMoveBackwards(updatedAt);
        PrimaryDirectory = ValidatePrimary(root, _directoryGrants.Values);
        UpdatedAt = updatedAt;
    }

    public void RestorePrimaryDirectory(string? root, bool cleared = false)
    {
        PrimaryDirectory = !cleared && root is null && _directoryGrants.Count == 1
            ? _directoryGrants.Values.Single().CanonicalRoot
            : ValidatePrimary(root, _directoryGrants.Values);
    }

    private static string? ValidatePrimary(string? root, IReadOnlyCollection<DirectoryGrant> grants)
    {
        if (root is null) return null;
        if (grants.FirstOrDefault(grant => grant.MatchesRoot(root)) is { } match) return match.CanonicalRoot;
        var choices = grants.Count == 0 ? "none" : string.Join(", ", grants.Select(grant => $"'{grant.CanonicalRoot}'"));
        throw new DomainException($"The primary directory must be a project directory. Allowed canonicalRoot values: {choices}.");
    }

    public IReadOnlyCollection<DirectoryGrant> DirectoryGrants => _directoryGrants.Values;

    public IReadOnlyCollection<McpServerBinding> McpServers => _mcpServers.Values;

    public IReadOnlyCollection<ToolPolicy> ToolPolicies => _toolPolicies.Values;



    public ConnectionId? ConnectionId { get; private set; }

    public void SetConnection(ConnectionId? connectionId, DateTimeOffset updatedAt)
    {
        EnsureTimestampDoesNotMoveBackwards(updatedAt);
        ConnectionId = connectionId;
        UpdatedAt = updatedAt;
    }





    public void UpdateDetails(string name, string? description, DateTimeOffset updatedAt)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("Project name cannot be empty.");
        }

        EnsureTimestampDoesNotMoveBackwards(updatedAt);
        Name = name.Trim();
        Description = description?.Trim() ?? string.Empty;
        UpdatedAt = updatedAt;
    }

    public void AddDirectoryGrant(DirectoryGrant grant, DateTimeOffset updatedAt)
    {
        ArgumentNullException.ThrowIfNull(grant);
        EnsureTimestampDoesNotMoveBackwards(updatedAt);

        if (_directoryGrants.ContainsKey(grant.Id))
        {
            throw new DomainException($"Directory grant '{grant.Id}' already exists.");
        }

        EnsureRootIsFree(_directoryGrants.Values, grant);
        _directoryGrants.Add(grant.Id, grant);
        if (_directoryGrants.Count == 1) PrimaryDirectory = grant.CanonicalRoot;
        UpdatedAt = updatedAt;
    }

    public void RemoveDirectoryGrant(DirectoryGrantId id, DateTimeOffset updatedAt)
    {
        EnsureTimestampDoesNotMoveBackwards(updatedAt);

        if (!_directoryGrants.Remove(id, out var removed))
        {
            throw new DomainException($"Directory grant '{id}' does not exist.");
        }

        if (PrimaryDirectory is null || removed.CanonicalRoot == PrimaryDirectory) RestorePrimaryDirectory(null);
        UpdatedAt = updatedAt;
    }

    /// <summary>Adds a validated batch without replacing existing grants or partially applying it.</summary>
    public void AddDirectoryGrants(IEnumerable<DirectoryGrant> grants, DateTimeOffset updatedAt)
    {
        ArgumentNullException.ThrowIfNull(grants);
        EnsureTimestampDoesNotMoveBackwards(updatedAt);
        var pending = new Dictionary<DirectoryGrantId, DirectoryGrant>(_directoryGrants);
        var requested = new Dictionary<DirectoryGrantId, DirectoryGrant>();
        foreach (var grant in grants)
        {
            ArgumentNullException.ThrowIfNull(grant);
            if (requested.TryGetValue(grant.Id, out var previous) && !SameAccess(previous, grant))
                throw new DomainException($"Directory grant '{grant.Id}' is repeated with different access.");
            requested.TryAdd(grant.Id, grant);
            if (pending.TryGetValue(grant.Id, out var existing))
            {
                if (!SameAccess(existing, grant))
                    throw new DomainException($"Directory grant '{grant.Id}' already exists with different access.");
                continue;
            }

            // The same access asked for again is already in force; another access over a granted
            // root would be a second row for one directory, so it is refused like a single add.
            if (pending.Values.Any(item => SameAccess(item, grant))) continue;
            EnsureRootIsFree(pending.Values, grant);
            pending.Add(grant.Id, grant);
        }

        if (_directoryGrants.Count == 0) PrimaryDirectory = pending.Values.FirstOrDefault()?.CanonicalRoot;
        foreach (var grant in pending.Values)
            _directoryGrants.TryAdd(grant.Id, grant);
        UpdatedAt = updatedAt;
    }

    private static bool SameAccess(DirectoryGrant left, DirectoryGrant right) =>
        left.HasSameRoot(right) && left.Recursive == right.Recursive && left.ToolNames.SetEquals(right.ToolNames);

    /// <summary>
    /// One directory has one grant: two would show as two rows, and revoking the one you see would
    /// leave the other in force.
    /// </summary>
    private static void EnsureRootIsFree(IEnumerable<DirectoryGrant> existing, DirectoryGrant grant)
    {
        if (existing.FirstOrDefault(item => item.Id != grant.Id && item.HasSameRoot(grant)) is { } granted)
        {
            throw new DomainException(
                $"Directory '{grant.CanonicalRoot}' is already granted as '{granted.Id}'; change that grant instead of adding another.");
        }
    }

    /// <summary>
    /// Folds grants over one directory into one with the widest access. Projects saved before roots
    /// were unique may hold such pairs, and refusing them would leave the project unloadable.
    /// </summary>
    public static IReadOnlyList<DirectoryGrant> MergeGrantsWithSameRoot(IEnumerable<DirectoryGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);
        var merged = new List<DirectoryGrant>();
        foreach (var grant in grants)
        {
            var index = merged.FindIndex(item => item.HasSameRoot(grant));
            if (index < 0) merged.Add(grant);
            else merged[index] = merged[index].MergedWith(grant);
        }
        return merged;
    }

    public void AddMcpServer(McpServerBinding server, DateTimeOffset updatedAt)
    {
        ArgumentNullException.ThrowIfNull(server);
        EnsureTimestampDoesNotMoveBackwards(updatedAt);

        if (!_mcpServers.TryAdd(server.Id, server))
        {
            throw new DomainException($"MCP server '{server.Id}' already exists.");
        }

        UpdatedAt = updatedAt;
    }

    public void SetToolPolicy(ToolPolicy policy, DateTimeOffset updatedAt)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureTimestampDoesNotMoveBackwards(updatedAt);

        if (!_mcpServers.ContainsKey(policy.Tool.ServerId))
        {
            throw new DomainException(
                $"MCP server '{policy.Tool.ServerId}' must be connected before a tool policy is configured.");
        }

        foreach (var staleIdentity in _toolPolicies.Keys
                     .Where(i => i.ServerId == policy.Tool.ServerId
                                 && string.Equals(i.Name, policy.Tool.Name, StringComparison.Ordinal)
                                 && !string.Equals(i.SchemaHash, policy.Tool.SchemaHash, StringComparison.Ordinal))
                     .ToArray())
        {
            _toolPolicies.Remove(staleIdentity);
        }

        _toolPolicies[policy.Tool] = policy;
        UpdatedAt = updatedAt;
    }

    public void RemoveToolPolicy(ToolIdentity tool, DateTimeOffset updatedAt)
    {
        EnsureTimestampDoesNotMoveBackwards(updatedAt);
        _toolPolicies.Remove(tool);
        UpdatedAt = updatedAt;
    }

    public void ReplaceSecuritySettings(
        IEnumerable<DirectoryGrant> directoryGrants,
        IEnumerable<McpServerBinding> mcpServers,
        IEnumerable<ToolPolicy> toolPolicies,
        DateTimeOffset updatedAt,
        string? primaryDirectory = null,
        bool clearPrimaryDirectory = false)
    {
        ArgumentNullException.ThrowIfNull(directoryGrants);
        ArgumentNullException.ThrowIfNull(mcpServers);
        ArgumentNullException.ThrowIfNull(toolPolicies);
        EnsureTimestampDoesNotMoveBackwards(updatedAt);

        var grants = directoryGrants.ToDictionary(grant => grant.Id);
        var checkedGrants = new List<DirectoryGrant>();
        foreach (var grant in grants.Values)
        {
            EnsureRootIsFree(checkedGrants, grant);
            checkedGrants.Add(grant);
        }
        var servers = mcpServers.ToDictionary(server => server.Id);
        var policies = toolPolicies.ToDictionary(policy => policy.Tool);
        // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
        foreach (var policy in policies.Values)
        {
            if (!servers.ContainsKey(policy.Tool.ServerId))
            {
                throw new DomainException(
                    $"MCP server '{policy.Tool.ServerId}' must be connected before a tool policy is configured.");
            }
        }

        if (clearPrimaryDirectory && primaryDirectory is not null)
            throw new DomainException("Cannot set and clear the primary directory together.");
        // An access edit on the same sole grant must preserve an explicitly cleared primary.
        var keepUnselected = PrimaryDirectory is null && _directoryGrants.Count == 1
            && checkedGrants.Count == 1 && _directoryGrants.Values.Single().HasSameRoot(checkedGrants[0]);
        var selectDefault = _directoryGrants.Count == 0 || (checkedGrants.Count == 1 && !keepUnselected);
        PrimaryDirectory = clearPrimaryDirectory ? null : ValidatePrimary(primaryDirectory, checkedGrants)
            ?? checkedGrants.FirstOrDefault(grant => PrimaryDirectory is not null && grant.MatchesRoot(PrimaryDirectory))?.CanonicalRoot
            ?? (selectDefault ? checkedGrants.FirstOrDefault()?.CanonicalRoot : null);
        _directoryGrants.Clear();
        _mcpServers.Clear();
        _toolPolicies.Clear();
        foreach (var grant in grants)
        {
            _directoryGrants.Add(grant.Key, grant.Value);
        }

        foreach (var server in servers)
        {
            _mcpServers.Add(server.Key, server.Value);
        }

        foreach (var policy in policies)
        {
            _toolPolicies.Add(policy.Key, policy.Value);
        }

        UpdatedAt = updatedAt;
    }

    private void EnsureTimestampDoesNotMoveBackwards(DateTimeOffset updatedAt)
    {
        if (updatedAt < UpdatedAt)
        {
            throw new DomainException("Project update timestamp cannot move backwards.");
        }
    }
}
