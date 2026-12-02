namespace AI.Server.Hosting;

using AI.Contracts;

/// <summary>Reads the <see cref="PublishedHost"/> a running server left in its data directory.</summary>
public interface IPublishedHostFile
{
    /// <summary>
    /// The host published in <paramref name="dataDirectory"/>, or null when the file is missing,
    /// being replaced, or unreadable. The result is a hint: check the address before relying on it.
    /// </summary>
    Task<PublishedHost?> ReadAsync(string dataDirectory, CancellationToken cancellationToken);
}
