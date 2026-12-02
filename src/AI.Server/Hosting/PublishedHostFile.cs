namespace AI.Server.Hosting;

using System.Text.Json;
using AI.Contracts;
using AI.FileSystem;

/// <summary>
/// Shared by the server that writes <see cref="HostProtocol.AddressFileName"/> and by the programs
/// that look for it, so both read the file the same way.
/// </summary>
public sealed class PublishedHostFile(IFileSystem files) : IPublishedHostFile
{
    public async Task<PublishedHost?> ReadAsync(string dataDirectory, CancellationToken cancellationToken)
    {
        string? content;
        try
        {
            content = await files.ReadTextAsync(Path.Combine(dataDirectory, HostProtocol.AddressFileName), cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Being replaced or removed right now; to a reader that is the same as not published.
            return null;
        }

        if (string.IsNullOrWhiteSpace(content)) return null;
        try
        {
            var published = JsonSerializer.Deserialize<PublishedHost>(content, JsonSerializerOptions.Web);
            return published is { Address.IsAbsoluteUri: true, ProductName: not null } ? published : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
