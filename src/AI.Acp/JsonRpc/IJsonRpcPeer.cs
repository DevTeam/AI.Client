namespace AI.Acp.JsonRpc;

/// <summary>The other end of a JSON-RPC connection, as the handler of an incoming message sees it.</summary>
public interface IJsonRpcPeer
{
    /// <summary>Sends a notification: a message that expects no answer.</summary>
    Task NotifyAsync(string method, object? parameters, CancellationToken cancellationToken);
}
