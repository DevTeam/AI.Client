namespace AI.Server.Hosting;

using System.Net;
using System.Text.Json;
using AI.Contracts;
using AI.Contracts.FileSystem;
using Infrastructure.Storage;

public sealed class HostAddressFile(
    IInstanceStorageLocation location,
    IFileSystem files,
    IAtomicFileWriter atomic,
    IHostDescriptor host) : IHostAddressFile
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private string FilePath => Path.Combine(location.RootDirectory, HostProtocol.AddressFileName);

    public async Task<IAsyncDisposable> PublishAsync(Uri address, CancellationToken cancellationToken)
    {
        var published = new PublishedHost(Connectable(address), Environment.ProcessId, host.ProductName,
            HostProtocol.ApiVersion, host.Version);
        // Atomic, because a reader may look at any moment and must see either no file or a whole one.
        await atomic.WriteTextAsync(FilePath, JsonSerializer.Serialize(published, Json), cancellationToken);
        return new Publication(this, published.ProcessId);
    }

    public async Task<PublishedHost?> ReadAsync(CancellationToken cancellationToken)
    {
        string? content;
        try
        {
            content = await files.ReadTextAsync(FilePath, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Being replaced or removed right now; to a reader that is the same as not published.
            return null;
        }

        if (string.IsNullOrWhiteSpace(content)) return null;
        try
        {
            var published = JsonSerializer.Deserialize<PublishedHost>(content, Json);
            return published is { Address.IsAbsoluteUri: true, ProductName: not null } ? published : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Task DeleteAsync() => files.DeleteFileAsync(FilePath, CancellationToken.None);

    /// <summary>
    /// A server listening on every interface reports a wildcard such as <c>http://[::]:52173</c>,
    /// which no client can connect to; the loopback address on the same port reaches it.
    /// </summary>
    private static Uri Connectable(Uri address)
    {
        if (!IPAddress.TryParse(address.Host, out var ip)
            || !(ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)))
        {
            return address;
        }

        return new UriBuilder(address) { Host = IPAddress.Loopback.ToString() }.Uri;
    }

    private sealed class Publication(HostAddressFile owner, int processId) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            // The data directory lock makes another writer impossible while this server runs, but
            // the check keeps a late dispose from removing the address of whoever came next.
            var current = await owner.ReadAsync(CancellationToken.None);
            if (current is not null && current.ProcessId != processId) return;
            try
            {
                await owner.DeleteAsync();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A file left behind is harmless: readers check the address before they use it.
            }
        }
    }
}
