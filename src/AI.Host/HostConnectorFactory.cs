namespace AI.Host;

using Acp.Host;
using AI.Contracts;

internal sealed class HostConnectorFactory(IPublishedHostFile publishedHost, IHostProcess hostProcess) : IHostConnectorFactory
{
    public IHostConnector Create(string dataDirectory, bool embeddedHost) =>
        new HostConnector(dataDirectory, publishedHost, hostProcess, embeddedHost);
}
