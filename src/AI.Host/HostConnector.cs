namespace AI.Host;

using System.Diagnostics;
using System.Net.Http.Json;
using Acp.Host;
using AI.Contracts;

/// <summary>
/// Finds the server that holds a data directory by the address it published, and starts a Host
/// for the directory when none runs.
/// </summary>
internal sealed class HostConnector(string dataDirectory, IPublishedHostFile publishedHost, IHostProcess hostProcess, bool embeddedHost)
    : IHostConnector
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);

    public async Task<Uri> ConnectAsync(CancellationToken cancellationToken)
    {
        if (await FindAsync(cancellationToken) is { } running) return running;

        hostProcess.StartInBackground(!embeddedHost && IsShared(dataDirectory) ? null : dataDirectory);
        var waiting = Stopwatch.StartNew();
        while (waiting.Elapsed < StartTimeout)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            if (await FindAsync(cancellationToken) is { } started) return started;
        }

        throw new HostUnavailableException(
            $"AI Client did not start for the data directory '{dataDirectory}'. Start AI Client Host or AI Client Desktop and try again.");
    }

    private async Task<Uri?> FindAsync(CancellationToken cancellationToken)
    {
        if (await publishedHost.ReadAsync(dataDirectory, cancellationToken) is { } published
            && await IsLiveAsync(published.Address, cancellationToken))
        {
            return published.Address;
        }

        // An installed Host older than the address file still listens where it always has.
        var installed = new Uri(HostProtocol.PublicHostAddress);
        return !embeddedHost && IsShared(dataDirectory) && await IsLiveAsync(installed, cancellationToken) ? installed : null;
    }

    private static async Task<bool> IsLiveAsync(Uri address, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(2) };
        try
        {
            var health = await client.GetFromJsonAsync<Health>("api/health", cancellationToken);
            return health is { ProductName: HostProtocol.ProductName, ApiVersion: HostProtocol.ApiVersion };
        }
        // A timeout is a Host that does not answer; the caller's own cancellation is not.
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                      && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Whether this is the data directory the installed Host and Desktop use by default.</summary>
    private static bool IsShared(string directory)
    {
        var shared = Environment.GetEnvironmentVariable("AI_CLIENT_DATA_DIRECTORY")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI");
        return string.Equals(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(shared).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private sealed record Health(string? ProductName, int ApiVersion);
}
