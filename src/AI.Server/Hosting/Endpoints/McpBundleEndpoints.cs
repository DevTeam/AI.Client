namespace AI.Server.Hosting.Endpoints;

using Application.Settings;
using AI.Bundles;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System.Text.Json;

public sealed class McpBundleEndpoints(IMcpBundleStore bundles) : IEndpointModule
{
    public void Map(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/settings/mcp-bundles");
        group.AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            var remote = context.HttpContext.Connection.RemoteIpAddress;
            var origin = request.Headers.Origin.ToString();
            if (remote != null && !System.Net.IPAddress.IsLoopback(remote)
                || request.Headers["Sec-Fetch-Site"] == "cross-site"
                || origin.Length > 0 && origin != $"{request.Scheme}://{request.Host}")
                return Results.StatusCode(403);
            return await next(context);
        });
        group.MapGet("", (CancellationToken token) => bundles.ListAsync(token));
        group.MapPost("", (HttpRequest request, CancellationToken token) => HandleAsync(async () =>
        {
            if (request.ContentType != "application/octet-stream") return Results.StatusCode(415);
            using var buffer = new MemoryStream();
            var block = new byte[65536];
            while (await request.Body.ReadAsync(block, token) is var count && count > 0)
            {
                if (buffer.Length + count > McpBundleReader.Limit) return Results.StatusCode(413);
                buffer.Write(block, 0, count);
            }
            return Results.Ok(await bundles.ImportAsync(buffer.ToArray(), request.Headers["X-Mcpb-Sha256"].FirstOrDefault(),
                request.Query["root"].FirstOrDefault(), token));
        }));
        group.MapDelete("/{id:guid}", (Guid id, CancellationToken token) => HandleAsync(async () =>
        {
            await bundles.RemoveAsync(id, token);
            return Results.NoContent();
        }));
    }

    private static async Task<IResult> HandleAsync(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or InvalidOperationException
            or ArgumentException or KeyNotFoundException or UnauthorizedAccessException or NotSupportedException)
        {
            return Results.BadRequest(e.Message);
        }
    }
}
