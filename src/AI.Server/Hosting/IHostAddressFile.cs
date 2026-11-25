namespace AI.Server.Hosting;

using AI.Contracts;

/// <summary>
/// The <see cref="HostProtocol.AddressFileName"/> file of the data directory: written by the server
/// that holds the directory, read by local programs that need to reach it, such as the ACP adapter.
/// </summary>
public interface IHostAddressFile
{
    /// <summary>
    /// Publishes <paramref name="address"/> for this process. Disposing the result removes the file
    /// unless another process has published its own address since.
    /// </summary>
    Task<IAsyncDisposable> PublishAsync(Uri address, CancellationToken cancellationToken);

    /// <summary>The published host, or null when the file is missing or unreadable.</summary>
    Task<PublishedHost?> ReadAsync(CancellationToken cancellationToken);
}
