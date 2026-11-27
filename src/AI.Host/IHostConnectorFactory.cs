namespace AI.Host;

using Acp.Host;

/// <summary>Makes the connector the ACP adapter reaches the Host of one data directory through.</summary>
internal interface IHostConnectorFactory
{
    IHostConnector Create(string dataDirectory, bool embeddedHost);
}
