namespace AI.Acp.Host;

/// <summary>
/// Finds the Host that owns the data directory, starting the installed one when none runs. The
/// executable that hosts the adapter implements it, because only it knows how to start a Host.
/// </summary>
public interface IHostConnector
{
    /// <summary>The address of a live Host.</summary>
    /// <exception cref="HostUnavailableException">No Host runs and none could be started.</exception>
    Task<Uri> ConnectAsync(CancellationToken cancellationToken);
}
