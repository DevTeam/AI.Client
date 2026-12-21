namespace AI.Infrastructure.Chat;

using AI.Application.Chat;

public interface IChatCompletionSseParser
{
    /// <summary>
    /// Parses the server-sent events of a streamed completion. <paramref name="onStarted"/> is called
    /// once, as soon as the endpoint sends its first model event, which may be a reasoning or
    /// role-only delta that yields no chunk of its own.
    /// </summary>
    IAsyncEnumerable<ChatCompletionChunk> ParseAsync(Stream stream, CancellationToken cancellationToken,
        Action? onStarted = null);
}
