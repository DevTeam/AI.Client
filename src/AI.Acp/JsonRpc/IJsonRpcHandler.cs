namespace AI.Acp.JsonRpc;

using System.Text.Json;

/// <summary>Answers the requests and takes the notifications that arrive on a connection.</summary>
public interface IJsonRpcHandler
{
    /// <summary>
    /// The result of a request, serialized as the response's <c>result</c>. A
    /// <see cref="JsonRpcException"/> becomes the response's <c>error</c>; any other exception becomes
    /// an internal error carrying its message.
    /// </summary>
    Task<object?> HandleRequestAsync(IJsonRpcPeer peer, string method, JsonElement parameters, CancellationToken cancellationToken);

    /// <summary>Takes a notification. Failures are logged and otherwise ignored: there is nobody to tell.</summary>
    Task HandleNotificationAsync(IJsonRpcPeer peer, string method, JsonElement parameters, CancellationToken cancellationToken);
}
