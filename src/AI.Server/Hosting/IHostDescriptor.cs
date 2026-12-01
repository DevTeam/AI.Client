namespace AI.Server.Hosting;

/// <summary>What this server is, as it introduces itself to a client that looks for one.</summary>
public interface IHostDescriptor
{
    string ProductName { get; }

    string Version { get; }

    /// <summary>
    /// The build this server runs, from the files beside its executable (see
    /// <see cref="AI.Contracts.HostBuildId"/>). A client that bundles its own Host uses it to tell a
    /// running server of another build from its own.
    /// </summary>
    string? BuildId { get; }
}
