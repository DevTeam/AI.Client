namespace AI.Acp.Host;

/// <summary>No Host could be reached for the data directory; the message says what to do.</summary>
public sealed class HostUnavailableException : Exception
{
    public HostUnavailableException()
    {
    }

    public HostUnavailableException(string message) : base(message)
    {
    }

    public HostUnavailableException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
