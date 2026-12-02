namespace AI.Server.Hosting;

/// <summary>Starts the HTTP server with the standard server composition.</summary>
public static class ServerHost
{
    /// <summary>Starts listening and returns a handle that owns the server and its service graph.</summary>
    public static async Task<IRunningServer> StartAsync(ServerOptions options, CancellationToken cancellationToken)
    {
        var composition = new ServerComposition(options);
        try
        {
            var server = await composition.Server.StartAsync(composition, cancellationToken).ConfigureAwait(false);
            return new ComposedServer(server, composition);
        }
        catch
        {
            composition.Dispose();
            throw;
        }
    }

    private sealed class ComposedServer(IRunningServer server, IDisposable composition) : IRunningServer
    {
        public Uri Address => server.Address;

        public Task WaitForShutdownAsync(CancellationToken cancellationToken) => server.WaitForShutdownAsync(cancellationToken);

        public async ValueTask DisposeAsync()
        {
            try
            {
                await server.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                composition.Dispose();
            }
        }
    }
}
