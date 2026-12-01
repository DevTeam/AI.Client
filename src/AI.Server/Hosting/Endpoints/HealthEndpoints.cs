namespace AI.Server.Hosting.Endpoints;

using AI.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

public sealed class HealthEndpoints : IEndpointModule
{
    public void Map(IEndpointRouteBuilder routes)
    {
        // A client that bundles its own Host reads BuildId to tell a running server of another build
        // from its own instead of reusing it (docs/42-ide-integration-acp.md).
        routes.MapGet(
            "/api/health",
            (IHostDescriptor metadata) => Results.Ok(
                new
                {
                    metadata.ProductName,
                    metadata.Version,
                    metadata.BuildId,
                    HostProtocol.ApiVersion,
                    Status = "ready"
                }));
    }
}
