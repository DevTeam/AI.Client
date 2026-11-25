namespace AI.Acp.Host;

/// <summary>The Host refused or failed a request; the message names the request and the Host's answer.</summary>
public sealed class HostApiException : Exception
{
    public HostApiException()
    {
    }

    public HostApiException(string message) : base(message)
    {
    }

    public HostApiException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
