namespace AI.Acp.Agent;

using System.Text.Json;
using Host;

/// <summary>The MCP servers an ACP client passes in <c>session/new</c>, made available to the session's project.</summary>
public interface IClientMcpServers
{
    /// <summary>
    /// Registers each server with the Host as a user-level server limited to the projects that bind it,
    /// and binds it to <paramref name="projectId"/>. A server the project has switched off stays off.
    /// </summary>
    /// <exception cref="JsonRpc.JsonRpcException">An entry is not a valid stdio or HTTP server.</exception>
    Task ApplyAsync(IHostApi api, Guid projectId, IReadOnlyList<JsonElement> servers, TextWriter log, CancellationToken cancellationToken);
}
