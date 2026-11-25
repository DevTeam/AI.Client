namespace AI.Acp.Host;

/// <summary>Opens the Host API at an address the adapter found.</summary>
public interface IHostApiFactory
{
    IHostApi Create(Uri address);
}
