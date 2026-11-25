namespace AI.Acp.JsonRpc;

/// <summary>An error a request answers with, carried as the JSON-RPC <c>error</c> object.</summary>
public sealed class JsonRpcException : Exception
{
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    /// <summary>ACP: the session, file or terminal named in the request does not exist.</summary>
    public const int ResourceNotFound = -32002;

    public JsonRpcException() : this(InternalError, "Internal error.")
    {
    }

    public JsonRpcException(string message) : this(InternalError, message)
    {
    }

    public JsonRpcException(string message, Exception innerException) : base(message, innerException) =>
        Code = InternalError;

    public JsonRpcException(int code, string message) : base(message) => Code = code;

    public int Code { get; }
}
