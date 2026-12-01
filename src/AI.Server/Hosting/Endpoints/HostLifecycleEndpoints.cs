namespace AI.Server.Hosting.Endpoints;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

/// <summary>
/// A graceful stop a local client can ask for, so that a Host left over from another build is
/// replaced by the one the client carries instead of being reused.
/// </summary>
/// <remarks>
/// It is a shutdown rather than a kill: the runs in progress are recorded as interrupted by a
/// shutdown, the address file is withdrawn and the data directory is released, exactly as when the
/// tray icon's Quit is chosen. The person decides — the IDE asks first — so this endpoint never
/// answers a request that a page on another origin made.
/// </remarks>
public sealed class HostLifecycleEndpoints : IEndpointModule
{
    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/host/stop", (HttpContext context, IHostApplicationLifetime lifetime) =>
        {
            // A page always sends Origin or Sec-Fetch-Site; a request with neither comes from a
            // program on this computer, and the Host header check already keeps out anything that
            // is not addressed to loopback.
            var origin = context.Request.Headers.Origin.ToString();
            var localOrigin = $"{context.Request.Scheme}://{context.Request.Host}";
            if (context.Request.Headers.ContainsKey("Sec-Fetch-Site")
                || (origin.Length > 0 && !string.Equals(origin, localOrigin, StringComparison.OrdinalIgnoreCase)))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            // The answer leaves first: the server stops by itself once this request is done.
            context.Response.OnStarting(() =>
            {
                lifetime.StopApplication();
                return Task.CompletedTask;
            });
            context.Response.Headers.CacheControl = "no-store";
            return Results.Accepted();
        });
    }
}
