namespace AI.Acp.JsonRpc;

/// <summary>
/// A request's result with work that must follow its response, such as notifications about a session
/// the client learns of only from that response.
/// </summary>
public sealed record JsonRpcReply(object? Result, Func<CancellationToken, Task>? After = null);
