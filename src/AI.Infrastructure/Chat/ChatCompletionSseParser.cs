namespace AI.Infrastructure.Chat;

using AI.Application.Chat;
using AI.Application.Tools;
using AI.Contracts.Chat;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text;

public sealed class ChatCompletionSseParser(IChatCompletionUsageReader usageReader, IChatTransportPolicy policy)
    : IChatCompletionSseParser
{
    // Once the model has started streaming, a gap of the policy's idle timeout between lines means
    // the connection has stalled. Waiting for the very first chunk is a different situation — the
    // endpoint may legitimately spend a while "thinking" (a large tool-result context, a slow
    // provider, a reasoning model) before sending anything at all. That wait is bounded by the
    // caller's token, which allows for the size of the request; a fixed limit here would cut a
    // long prompt off before the caller's allowance ran out.
    /// <summary>How many tool calls one assistant message may carry before the stream is rejected as malformed.</summary>
    private const int MaxParallelToolCalls = 1024;

    /// <summary>
    /// How long the stream is read past its finish reason for the usage report. Endpoints asked for
    /// usage send it in one more chunk right after the finish and then close; one that never does
    /// must not hold the run for longer than a blink.
    /// </summary>
    private static readonly TimeSpan UsageWait = TimeSpan.FromSeconds(2);

    public async IAsyncEnumerable<ChatCompletionChunk> ParseAsync(
        Stream stream,
        [EnumeratorCancellation] CancellationToken cancellationToken,
        Action? onStarted = null)
    {
        using var reader = new StreamReader(stream);
        var started = false;
        var calls = new SortedDictionary<int, (StringBuilder Id, StringBuilder Name, StringBuilder Arguments)>();
        var contentIdleTimer = new Stopwatch();
        var toolNameAnnounced = false;
        // Past the finish reason the answer is complete and only the usage report may still come.
        var finished = false;
        var finishTimer = new Stopwatch();
        ChatCompletionUsage? usage = null;
        string? lastModel = null;
        while (true)
        {
            string? line;
            try
            {
                var readTimeout = finished
                    ? UsageWait - finishTimer.Elapsed
                    : started
                        ? policy.StreamIdleTimeout - contentIdleTimer.Elapsed
                        : Timeout.InfiniteTimeSpan;
                if (finished && readTimeout <= TimeSpan.Zero) break;
                if (started && readTimeout <= TimeSpan.Zero) throw Stalled(calls.Count);

                line = await reader.ReadLineAsync(cancellationToken).AsTask()
                    .WaitAsync(readTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                if (finished) break;
                throw Stalled(calls.Count);
            }

            if (line is null)
            {
                if (calls.Count > 0) throw new ChatStreamInterruptedException("Tool call stream ended before completion.");
                break;
            }

            // Comments and blank lines are the transport keeping itself open, not the model working,
            // and must not hold a run in Generating forever.
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            // Any event, though — a reasoning delta, a role-only delta — is the model still at it.
            // Only answer text and tool calls used to count, so a model that wrote a sentence and
            // then thought before its tool call was cut off mid-thought, and the sentence was taken
            // for its whole answer.
            if (started) contentIdleTimer.Restart();

            var data = line[5..].TrimStart();
            if (data == "[DONE]")
            {
                if (calls.Count > 0) throw new ChatStreamInterruptedException("Tool call stream has no completion marker.");
                break;
            }

            // The endpoint has started answering, whatever shape its first event has: a reasoning
            // delta or a role-only delta means the model is already working, so the caller's wait
            // for the first event is over and the idle timeout takes over from here.
            if (!started)
            {
                started = true;
                contentIdleTimer.Restart();
                onStarted?.Invoke();
            }

            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            var model = root.TryGetProperty("model", out var modelElement) ? modelElement.GetString() : null;
            lastModel = model ?? lastModel;
            // Usage comes in a chunk with no choices after the finish, or, with some endpoints, on
            // the finishing chunk itself; either way it describes the whole request.
            if (usageReader.Read(root) is { } reported) usage = reported;
            if (finished)
            {
                if (usage is not null) break;
                continue;
            }
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                continue;
            }

            var choice = choices[0];
            if (choice.TryGetProperty("delta", out var toolDelta) && toolDelta.TryGetProperty("tool_calls", out var toolCalls))
            {
                var firstToolCallDelta = calls.Count == 0;
                var receivedToolCallDelta = false;
                foreach (var fragment in toolCalls.EnumerateArray())
                {
                    receivedToolCallDelta = true;
                    var index = fragment.GetProperty("index").GetInt32();
                    // A ceiling on parallel tool calls in one assistant message, not on a run: it
                    // exists to stop a malformed stream from allocating without bound, so it sits
                    // far above any plausible batch rather than anywhere near it.
                    if (index is < 0 or >= MaxParallelToolCalls) throw new InvalidOperationException("Too many tool calls.");
                    if (!calls.TryGetValue(index, out var call)) calls[index] = call = (new(), new(), new());
                    if (fragment.TryGetProperty("id", out var id)) call.Id.Append(id.GetString());
                    if (fragment.TryGetProperty("function", out var function))
                    {
                        if (function.TryGetProperty("name", out var name)) call.Name.Append(name.GetString());
                        if (function.TryGetProperty("arguments", out var arguments)) call.Arguments.Append(arguments.GetString());
                    }
                    if (call.Arguments.Length > ToolCallLimits.ArgumentCharacters || call.Id.Length > 256 || call.Name.Length > 256)
                        throw new InvalidOperationException("Tool call exceeds size limits.");
                }
                // The name usually rides on the first delta; an endpoint that sends it later gets
                // a second start carrying it, so the transcript can say which tool is coming.
                var firstName = calls.Count > 0 && calls.First().Value.Name.Length > 0
                    ? calls.First().Value.Name.ToString()
                    : null;
                if (receivedToolCallDelta && (firstToolCallDelta || (!toolNameAnnounced && firstName is not null)))
                {
                    toolNameAnnounced = firstName is not null;
                    yield return new ChatCompletionChunk("", model, ToolCallsStarted: true, ToolCallName: firstName);
                }
            }
            if (choice.TryGetProperty("delta", out var delta)
                && delta.TryGetProperty("content", out var contentElement)
                && contentElement.ValueKind == JsonValueKind.String
                && contentElement.GetString() is { Length: > 0 } content)
            {
                yield return new ChatCompletionChunk(content, model);
            }
            if (choice.TryGetProperty("finish_reason", out var finishReason)
                && finishReason.ValueKind == JsonValueKind.String
                && finishReason.GetString() is { } reason
                && !string.IsNullOrWhiteSpace(reason))
            {
                if (calls.Count > 0)
                {
                    if (reason != "tool_calls") throw new InvalidOperationException("Incomplete tool call response.");
                    // A stream that ends on a closed tool call can still carry arguments that were cut
                    // off mid-object: the provider stopped sending deltas and reported "tool_calls"
                    // anyway. Such a call must never reach a tool — a write_file with half a file in
                    // its arguments would be written and reported as success. A cut argument is a
                    // cut stream: ChatAgent retries the step instead of running the call.
                    foreach (var call in calls.Values)
                    {
                        if (call.Name.Length > 0 && !IsCompleteArguments(call.Arguments.ToString()))
                            throw new ChatStreamInterruptedException(
                                $"The streamed arguments of tool call '{call.Name}' were cut off before the step finished.");
                    }
                    var completed = calls.Values.Select(call => new ChatToolCall(call.Id.ToString(), call.Name.ToString(), call.Arguments.ToString())).ToArray();
                    if (completed.Any(call => string.IsNullOrWhiteSpace(call.Id) || string.IsNullOrWhiteSpace(call.Name))
                        || completed.Select(call => call.Id).Distinct(StringComparer.Ordinal).Count() != completed.Length)
                        throw new InvalidOperationException("Invalid tool call identity.");
                    calls.Clear();
                    yield return new ChatCompletionChunk("", model, completed, reason);
                }
                // An empty chunk carrying nothing but the reason. The caller has already been given
                // every character of the answer; what it still lacks is whether that answer is the
                // whole one, and this is the only place the stream says so.
                else yield return new ChatCompletionChunk("", model, null, reason);
                if (usage is not null) break;
                finished = true;
                finishTimer.Start();
            }
        }

        if (usage is not null) yield return new ChatCompletionChunk("", lastModel, Usage: usage);
    }

    /// <summary>
    /// A stream that falls silent before its finish reason has not finished. Ending it quietly made
    /// whatever text had arrived — often only "Now I'll create the files." — the run's final
    /// answer, and the run reported success with the work not done.
    /// </summary>
    private ChatStreamInterruptedException Stalled(int pendingToolCalls) => pendingToolCalls > 0
        ? new ChatStreamInterruptedException("Tool call stream timed out before completion.")
        : new ChatStreamInterruptedException(
            $"The model stopped sending its answer for {policy.StreamIdleTimeout.TotalSeconds:0} seconds before finishing it.");

    /// <summary>
    /// Whether a tool call's streamed arguments are a complete JSON document. A provider can end
    /// the stream with <c>finish_reason="tool_calls"</c> while the argument string is still cut off
    /// in the middle of an object; letting such a call run would hand the tool a half-written file
    /// and report success. An empty argument string is left to the schema validation, which tells
    /// the model what is missing.
    /// </summary>
    private static bool IsCompleteArguments(string arguments)
    {
        if (arguments.Length == 0) return true;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
