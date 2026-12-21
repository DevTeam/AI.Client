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
            {
                var fixture = environment.IsEnvironment("BrowserSmoke") &&
                    context.Connection.RemoteIpAddress is { } address && System.Net.IPAddress.IsLoopback(address);
                if (fixture && context.Request.Headers["X-Browser-Fixture"] == "agent")
                    return sessions.ExecuteAsync(project, chat, branch, command, true, token);

                if (command.ControlId != null && command.Action is "take" or "detach" or "resume" or "click" or "scroll" or "key" or "text")
                {
                    if (command.X is < 0 or > 1 || command.Y is < 0 or > 1 || command.Text?.Length > 1024)
                        return Task.FromResult(new BrowserResult("Input exceeds browser limits."));
                    return sessions.ExecuteAsync(project, chat, branch, new BrowserCommand(command.Action, command.X,
                        command.Y, command.Text, command.Lease, ControlId: command.ControlId), false, token);
                }

                return command.Action is "status" or "frame" or "activity" or "turnSnapshot" || fixture
                    ? sessions.ExecuteAsync(project, chat, branch, command, false, token)
                    : Task.FromResult(new BrowserResult("The browser is view-only."));
            });
    }
}
