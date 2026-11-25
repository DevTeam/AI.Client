namespace AI.Acp;

/// <summary>Serves one ACP client over a pair of streams, typically the process's stdin and stdout.</summary>
public interface IAcpServer
{
    /// <summary>
    /// Runs until the client closes <paramref name="input"/>, reaching the Host through
    /// <paramref name="connector"/>. Diagnostics go to <paramref name="log"/>.
    /// </summary>
    Task RunAsync(Host.IHostConnector connector, Stream input, Stream output, TextWriter log, CancellationToken cancellationToken);
}
