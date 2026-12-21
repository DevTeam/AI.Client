namespace AI.Server.Hosting.Endpoints;

using AI.Application;
using AI.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

public sealed class AgentBrowserEndpoints : IEndpointModule
{
    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/browser/available", (IBrowserSessions sessions) => sessions.Available);
        routes.MapPost("/api/projects/{project:guid}/chats/{chat:guid}/browser/{branch:guid}",
            (Guid project, Guid chat, Guid branch, BrowserCommand command, IBrowserSessions sessions,
                IHostEnvironment environment, HttpContext context, CancellationToken token) =>
                command.Action is "status" or "frame" or "activity" or "turnSnapshot" ||
                (environment.IsEnvironment("BrowserSmoke") && context.Connection.RemoteIpAddress is { } address &&
                    System.Net.IPAddress.IsLoopback(address)) ?
                sessions.ExecuteAsync(project, chat, branch, command, false, token)
                : Task.FromResult(new BrowserResult("The browser is view-only.")));
    }
}
