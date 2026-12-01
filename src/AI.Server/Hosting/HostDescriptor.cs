namespace AI.Server.Hosting;

using AI.Contracts;

public sealed class HostDescriptor : IHostDescriptor
{
    // Read once: the files it is taken from do not change while the process runs, and a client asks
    // for it at every health check.
    private readonly Lazy<string?> _buildId = new(() => HostBuildId.Of(AppContext.BaseDirectory));

    public string ProductName => HostProtocol.ProductName;

    public string Version => typeof(HostDescriptor).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    public string? BuildId => _buildId.Value;
}
