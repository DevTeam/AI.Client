namespace AI.Server.Hosting.Endpoints;

using AI.Application;
using AI.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

public sealed class AgentBrowserEndpoints : IEndpointModule
{
    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/browser/available", (IBrowserSessions sessions) => sessions.Available);
        routes.MapPost("/api/projects/{project:guid}/chats/{chat:guid}/browser/{branch:guid}",
            (Guid project, Guid chat, Guid branch, BrowserCommand command, IBrowserSessions sessions, CancellationToken token) =>
                sessions.ExecuteAsync(project, chat, branch, command, false, token));
    }
}
