namespace AI.Host;

using System.ComponentModel;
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
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(500);

    public async Task<Uri> ConnectAsync(CancellationToken cancellationToken)
    {
        if (await FindAsync(cancellationToken) is { } running) return running;

        var waiting = Stopwatch.StartNew();
        using var startup = await ClaimStartupAsync(waiting, cancellationToken);
        if (await FindAsync(cancellationToken) is { } ready) return ready;
        if (startup is not null)
        {
            try
            {
                hostProcess.StartInBackground(!embeddedHost && IsShared(dataDirectory) ? null : dataDirectory);
            }
            catch (Win32Exception error)
            {
                throw new HostUnavailableException($"Could not start AI Client for '{dataDirectory}': {error.Message}", error);
            }
        }

        while (waiting.Elapsed < StartTimeout)
        {
            await Task.Delay(RetryInterval, cancellationToken);
            if (await FindAsync(cancellationToken) is { } started) return started;
        }

        throw new HostUnavailableException(
            $"No compatible AI Client Host became ready for '{dataDirectory}'. Check the running Host and its logs, then try again.");
    }

    private async Task<FileStream?> ClaimStartupAsync(Stopwatch waiting, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(dataDirectory);
            var path = Path.Combine(dataDirectory, ".host-startup.lock");
            while (waiting.Elapsed < StartTimeout)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // Keep the file so every launcher locks the same inode on Unix. The server
                    // independently holds the data-directory lock for the lifetime of the store.
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    await Task.Delay(RetryInterval, cancellationToken);
                }
            }

            return null;
        }
        catch (UnauthorizedAccessException error)
        {
            throw new HostUnavailableException($"Cannot access the AI Client data directory '{dataDirectory}'.", error);
        }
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
            if (health is not { ProductName: HostProtocol.ProductName }) return false;
            if (health.ApiVersion != HostProtocol.ApiVersion)
                throw new HostUnavailableException(
                    $"AI Client Host at {address} uses API version {health.ApiVersion}. This ACP adapter requires version {HostProtocol.ApiVersion}.");
            return true;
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
