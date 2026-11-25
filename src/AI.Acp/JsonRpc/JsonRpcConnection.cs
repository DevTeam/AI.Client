namespace AI.Acp.JsonRpc;

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// JSON-RPC 2.0 over a pair of text streams, one message per line, as ACP's stdio transport
/// defines it. Requests are handled concurrently: a long <c>session/prompt</c> must not hold back the
/// <c>session/cancel</c> that ends it.
/// </summary>
public sealed class JsonRpcConnection : IJsonRpcPeer, IDisposable
{
    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly TextWriter _log;
    private readonly IJsonRpcHandler _handler;
    private readonly JsonSerializerOptions _json;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<int, Task> _running = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _requests = new();
    private int _nextTask;
    private long _nextRequest;

    public JsonRpcConnection(TextReader input, TextWriter output, TextWriter log, IJsonRpcHandler handler, JsonSerializerOptions json)
    {
        _input = input;
        _output = output;
        _log = log;
        _handler = handler;
        _json = json;
    }

    /// <summary>Reads until the input ends or <paramref name="cancellationToken"/> fires, then waits for the handlers it started.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (await _input.ReadLineAsync(cancellationToken) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                Dispatch(line, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            // Nothing can answer a request of ours any more.
            foreach (var pending in _requests.Values) pending.TrySetCanceled(CancellationToken.None);
            // The end of the input is the end of the requests, not of the answers: what is running
            // finishes and answers, unless the caller cancelled it.
            await Task.WhenAll(_running.Values).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    public void Dispose() => _write.Dispose();

    public Task NotifyAsync(string method, object? parameters, CancellationToken cancellationToken) =>
        WriteAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
            ["params"] = JsonSerializer.SerializeToNode(parameters, _json)
        }, cancellationToken);

    public async Task<JsonElement> RequestAsync(string method, object? parameters, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextRequest);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests[id] = answer;
        try
        {
            await WriteAsync(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = JsonSerializer.SerializeToNode(parameters, _json)
            }, cancellationToken);
            return await answer.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            _requests.TryRemove(id, out _);
        }
    }

    private void Dispatch(string line, CancellationToken cancellationToken)
    {
        JsonElement message;
        try
        {
            using var document = JsonDocument.Parse(line);
            message = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            Track(WriteErrorAsync(null, -32700, "Parse error.", cancellationToken));
            return;
        }

        var id = message.TryGetProperty("id", out var idValue) ? idValue : (JsonElement?)null;
        if (!message.TryGetProperty("method", out var methodValue) || methodValue.ValueKind != JsonValueKind.String)
        {
            if (id is { ValueKind: JsonValueKind.Number } responseId && responseId.TryGetInt64(out var number)
                && _requests.TryGetValue(number, out var pending))
            {
                Complete(pending, message);
            }
            else if (id is null)
            {
                Track(WriteErrorAsync(null, JsonRpcException.InvalidRequest, "Invalid request.", cancellationToken));
            }

            // A response to a request that is no longer waited for is dropped.
            return;
        }

        var method = methodValue.GetString()!;
        var parameters = message.TryGetProperty("params", out var paramsValue) ? paramsValue : default;
        Track(id is { } requestId
            ? AnswerAsync(requestId, method, parameters, cancellationToken)
            : TakeAsync(method, parameters, cancellationToken));
    }

    private static void Complete(TaskCompletionSource<JsonElement> pending, JsonElement response)
    {
        if (response.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var code = error.TryGetProperty("code", out var codeValue) && codeValue.TryGetInt32(out var number)
                ? number : JsonRpcException.InternalError;
            var message = error.TryGetProperty("message", out var messageValue) ? messageValue.GetString() : null;
            pending.TrySetException(new JsonRpcException(code, message ?? "The client answered with an error."));
            return;
        }

        pending.TrySetResult(response.TryGetProperty("result", out var result) ? result : default);
    }

    private void Track(Task task)
    {
        var key = Interlocked.Increment(ref _nextTask);
        _running[key] = task;
        task.ContinueWith(_ => _running.TryRemove(key, out var _), TaskScheduler.Default);
    }

    private async Task AnswerAsync(JsonElement id, string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        await Task.Yield();
        object? result;
        try
        {
            result = await _handler.HandleRequestAsync(this, method, parameters, cancellationToken);
        }
        catch (JsonRpcException error)
        {
            await WriteErrorAsync(id, error.Code, error.Message, cancellationToken);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            await _log.WriteLineAsync($"ACP: {method} failed: {error}".AsMemory(), CancellationToken.None);
            await WriteErrorAsync(id, JsonRpcException.InternalError, error.Message, cancellationToken);
            return;
        }

        var reply = result as JsonRpcReply;
        await WriteAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = JsonSerializer.SerializeToNode(id),
            ["result"] = JsonSerializer.SerializeToNode(reply is null ? result : reply.Result, _json) ?? new JsonObject()
        }, cancellationToken);
        if (reply?.After is not { } after) return;
        try
        {
            await after(cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            await _log.WriteLineAsync($"ACP: work after {method} failed: {error}".AsMemory(), CancellationToken.None);
        }
    }

    private async Task TakeAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        await Task.Yield();
        try
        {
            await _handler.HandleNotificationAsync(this, method, parameters, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            await _log.WriteLineAsync($"ACP: notification {method} failed: {error}".AsMemory(), CancellationToken.None);
        }
    }

    private Task WriteErrorAsync(JsonElement? id, int code, string message, CancellationToken cancellationToken) =>
        WriteAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id is { } value ? JsonSerializer.SerializeToNode(value) : null,
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
        }, cancellationToken);

    private async Task WriteAsync(JsonObject message, CancellationToken cancellationToken)
    {
        // One line per message: the serializer's compact form contains no line breaks, because
        // JSON escapes the ones inside strings.
        // The delimiter is a bare line feed whatever the platform's newline is.
        var line = message.ToJsonString() + "\n";
        await _write.WaitAsync(cancellationToken);
        try
        {
            await _output.WriteAsync(line.AsMemory(), cancellationToken);
            await _output.FlushAsync(cancellationToken);
        }
        finally
        {
            _write.Release();
        }
    }
}
