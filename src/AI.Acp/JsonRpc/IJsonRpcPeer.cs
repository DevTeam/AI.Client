namespace AI.Acp.JsonRpc;

using System.Text.Json;

/// <summary>The other end of a JSON-RPC connection, as the handler of an incoming message sees it.</summary>
public interface IJsonRpcPeer
{
    /// <summary>Sends a notification: a message that expects no answer.</summary>
    Task NotifyAsync(string method, object? parameters, CancellationToken cancellationToken);

    /// <summary>Sends a request and waits for its result.</summary>
    /// <exception cref="JsonRpcException">The other end answered with an error.</exception>
    /// <exception cref="OperationCanceledException">Cancelled, or the connection closed first.</exception>
    Task<JsonElement> RequestAsync(string method, object? parameters, CancellationToken cancellationToken);
}
