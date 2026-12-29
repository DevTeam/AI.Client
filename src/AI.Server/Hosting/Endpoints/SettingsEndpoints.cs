namespace AI.Server.Hosting.Endpoints;

using Application.Settings;
using Application.Tools;
using Application.Tools.Commands;
using Contracts.Settings;
using AI.Infrastructure.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

public sealed class SettingsEndpoints(IMcpComponentCatalog components) : IEndpointModule
{
    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/settings/background-assistant",
            ([FromServices] IBackgroundAssistant assistant, CancellationToken token) => assistant.GetAsync(token));
        routes.MapPost("/api/settings/background-assistant/activity",
            (UserActivityReport activity, [FromServices] IBackgroundAssistant assistant) =>
            {
                if (activity.ClientId == Guid.Empty || activity.Sequence <= 0) return Results.BadRequest();
                assistant.ReportUserActivity(activity);
                return Results.NoContent();
            });
        routes.MapPost("/api/settings/background-assistant/digest/ack",
            (AssistantDigestAck ack, [FromServices] IBackgroundAssistant assistant) =>
                ack.Id == Guid.Empty ? Results.BadRequest()
                : assistant.AcknowledgeDigest(ack.Id) ? Results.NoContent() : Results.NotFound());
        routes.MapGet("/api/settings/local-ai", ([FromServices] ILocalModelService service) => service.Status);
        routes.MapPost("/api/settings/local-ai/retry", ([FromServices] ILocalModelService service) =>
            service.Retry() ? Results.Ok(service.Status) : Results.Conflict(service.Status));
        routes.MapGet(
            "/api/settings",
            (IGlobalSettingsService service, CancellationToken cancellationToken) => service.GetAsync(cancellationToken));

        routes.MapPut(
            "/api/settings",
            (SaveGlobalSettingsRequest request, IGlobalSettingsService service, CancellationToken cancellationToken) =>
                service.SaveAsync(request, cancellationToken));

        routes.MapPut("/api/settings/connections/{id:guid}", async (Guid id,
            SettingsItemChange<ConnectionSettings> request, IGlobalSettingsService service, CancellationToken token) =>
        {
            if (request.Item.Id != id) return Results.BadRequest("Connection id does not match the URL.");
            try { return Results.Ok(await service.UpsertConnectionAsync(request.Item, request.Expected, token)); }
            catch (SettingsConflictException error) { return Results.Problem(error.Message, statusCode: 409); }
        });

        routes.MapPost("/api/settings/connections/{id:guid}/duplicate", async (Guid id,
            IGlobalSettingsService service, CancellationToken token) =>
        {
            try { return Results.Ok(await service.DuplicateConnectionAsync(id, token)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });

        routes.MapPost("/api/settings/connections/{id:guid}/remove", async (Guid id,
            SettingsItemRemoval<ConnectionSettings> request, IGlobalSettingsService service, CancellationToken token) =>
        {
            if (request.Expected.Id != id) return Results.BadRequest("Connection id does not match the URL.");
            try { return Results.Ok(await service.RemoveConnectionAsync(id, request.Expected, token)); }
            catch (SettingsConflictException error) { return Results.Problem(error.Message, statusCode: 409); }
        });

        routes.MapPut("/api/settings/mcp/{id:guid}", async (Guid id,
            SettingsItemChange<McpServerSettings> request, IGlobalSettingsService service, CancellationToken token) =>
        {
            if (request.Item.Id != id) return Results.BadRequest("MCP server id does not match the URL.");
            try { return Results.Ok(await service.UpsertMcpServerAsync(request.Item, request.Expected, token)); }
            catch (SettingsConflictException error) { return Results.Problem(error.Message, statusCode: 409); }
        });

        routes.MapPost("/api/settings/mcp/{id:guid}/remove", async (Guid id,
            SettingsItemRemoval<McpServerSettings> request, IGlobalSettingsService service, CancellationToken token) =>
        {
            if (request.Expected.Id != id) return Results.BadRequest("MCP server id does not match the URL.");
            try { return Results.Ok(await service.RemoveMcpServerAsync(id, request.Expected, token)); }
            catch (SettingsConflictException error) { return Results.Problem(error.Message, statusCode: 409); }
        });

        routes.MapPut("/api/settings/mcp/{serverId:guid}/tool-policies", async (Guid serverId,
            McpToolPolicySettings policy, IGlobalSettingsService service, CancellationToken token) =>
            policy.ServerId == serverId
                ? Results.Ok(await service.SetToolPolicyAsync(policy, token))
                : Results.BadRequest("Tool policy server id does not match the URL."));

        // Command rules: the global ones, and those of the project and chat when they are named.
        routes.MapGet("/api/settings/command-rules", (Guid? projectId, Guid? chatId, [FromServices] ICommandRuleService service,
            CancellationToken token) => service.ListAsync(projectId, chatId, token));

        routes.MapPost("/api/settings/command-rules", (CreateCommandRuleRequest request, [FromServices] ICommandRuleService service,
            CancellationToken token) => service.AddAsync(request, token));

        routes.MapDelete("/api/settings/command-rules/{id:guid}", async (Guid id, [FromServices] ICommandRuleService service,
            CancellationToken token) => await service.RemoveAsync(id, token) ? Results.NoContent() : Results.NotFound());

        routes.MapPut(
            "/api/settings/chat-automation",
            (ChatAutomationSettings request, IGlobalSettingsService service, CancellationToken cancellationToken) =>
                service.SetChatAutomationAsync(request, cancellationToken));

        routes.MapPut(
            "/api/settings/connections/{id:guid}/credential",
            async (Guid id, UpdateSecretRequest request, IGlobalSettingsService service, CancellationToken cancellationToken) =>
                await service.SetConnectionCredentialAsync(id, request.Value, cancellationToken)
                    ? Results.NoContent() : Results.NotFound());

        routes.MapPut(
            "/api/settings/mcp/{id:guid}/credential",
            async (Guid id, UpdateSecretRequest request, IGlobalSettingsService service, CancellationToken cancellationToken) =>
                await service.SetMcpCredentialAsync(id, request.Value, cancellationToken)
                    ? Results.NoContent() : Results.NotFound());

        routes.MapPut(
            "/api/settings/mcp/{id:guid}/acp-headers",
            async (Guid id, AcpMcpHeaders request, IGlobalSettingsService service, CancellationToken cancellationToken) =>
                await service.SetAcpMcpHeadersAsync(id, request, cancellationToken)
                    ? Results.NoContent() : Results.NotFound());

        routes.MapDelete("/api/settings/mcp/{serverId:guid}/tool-policies",
            (Guid serverId, string name, string schemaHash, IGlobalSettingsService service, CancellationToken token) =>
                service.RemoveToolPolicyAsync(serverId, name, schemaHash, token));

        // Model catalog for the connection editor. The editor sends the Base URL (and a key) as typed,
        // since it is usually ahead of what is saved; the saved key stays on the Host. A POST because
        // the body may carry a key, which must not end up in a URL.
        routes.MapPost("/api/settings/connections/{id:guid}/models",
            (Guid id, ResolveConnectionModelsRequest request, IGlobalSettingsService service, CancellationToken token) =>
                service.ResolveConnectionModelsAsync(id, request, token));

        routes.MapPost("/api/settings/connections/{id:guid}/image-test",
            (Guid id, ImageProbeRequest request, IConnectionImageProbe probe, CancellationToken token) =>
                probe.TestAsync(id, request, token));

        routes.MapGet("/api/mcp/default/tools", async (IToolSessionFactory factory, CancellationToken token) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            // Discovery lists what every Host-provided server declares, regardless of whether a project
            // has it switched on: the settings UI is where it gets switched on, and it needs the tools to
            // show first. Grants stay empty, so file system tools remain fail-closed here.
            await using var session = await factory.OpenAsync([],
                (await components.GetAsync(timeout.Token)).Keys.Append(DefaultMcpServer.Id).Append(AppMcpServer.Id).ToHashSet(),
                ToolRunContext.Discovery, timeout.Token);
            return session.Tools.Select(tool => new McpToolInfo(tool.ServerId, tool.OriginalName, tool.ModelDefinition.Description, tool.SchemaHash)).ToArray();
        });

        routes.MapPost("/api/mcp/tools/discover", async (DiscoverMcpToolsRequest request,
            IToolSessionFactory factory, IExternalToolSessionFactory external, CancellationToken token) =>
        {
            if (!request.Server.Enabled || request.Server.Policy == "Deny")
                return Results.Problem("Enable the server and choose Ask or Allow before discovery.", statusCode: 400);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(50));
            try
            {
                var id = request.Server.Id;
                if (McpComponents.Find(id) is { } component && !(await components.GetAsync(timeout.Token)).ContainsKey(id))
                    return Results.Problem($"{component.Name} is not installed.", statusCode: 404);
                await using var session = McpComponents.IsHostProvided(id)
                    ? await factory.OpenAsync([], new HashSet<Guid> { id }, ToolRunContext.Discovery, timeout.Token)
                    : await external.OpenAsync(request.Server, timeout.Token, request.Credential);
                if (session.Failures is [var failure, ..])
                    return Results.Problem($"Could not discover {failure.ServerName}: {failure.Reason}", statusCode: 502);
                return Results.Ok(session.Tools.Select(tool => new McpToolInfo(
                    tool.ServerId, tool.OriginalName, tool.ModelDefinition.Description, tool.SchemaHash)).ToArray());
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return Results.Problem("MCP tool discovery timed out after 50 seconds.", statusCode: 504);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return Results.Problem($"Could not discover MCP tools: {error.Message}", statusCode: 400);
            }
        });
    }
}
