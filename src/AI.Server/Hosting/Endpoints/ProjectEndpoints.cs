namespace AI.Server.Hosting.Endpoints;

using Application.Projects;
using Application.Runs;
using Contracts.Projects;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

public sealed class ProjectEndpoints : IEndpointModule
{
    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet(
            "/api/projects",
            (IProjectService service, CancellationToken cancellationToken) =>
                service.ListAsync(cancellationToken));

        routes.MapPut(
            "/api/projects/order",
            async (ReorderProjectsRequest request, IProjectService service, CancellationToken cancellationToken) =>
            {
                await service.ReorderAsync(request, cancellationToken);
                return Results.NoContent();
            });

        routes.MapPut(
            "/api/projects/{id:guid}/pin",
            async (Guid id, PinProjectRequest request, IProjectService service, CancellationToken cancellationToken) =>
                await service.PinAsync(id, request, cancellationToken) ? Results.NoContent() : Results.NotFound());

        routes.MapGet(
            "/api/projects/{id:guid}",
            async (Guid id, IProjectService service, CancellationToken cancellationToken) =>
            {
                var project = await service.GetAsync(id, cancellationToken);
                return project is null ? Results.NotFound() : Results.Ok(project);
            });

        routes.MapPost(
            "/api/projects",
            async (CreateProjectRequest request, IProjectService service, CancellationToken cancellationToken) =>
            {
                var project = await service.CreateAsync(request, cancellationToken);
                return Results.Created($"/api/projects/{project.Id}", project);
            });

        routes.MapPost("/api/projects/ide-workspace", OpenIdeWorkspaceAsync);

        routes.MapPut(
            "/api/projects/{id:guid}",
            async (Guid id, UpdateProjectRequest request, IProjectService service, CancellationToken cancellationToken) =>
            {
                var result = await service.UpdateAsync(id, request, cancellationToken);
                return result.Status switch
                {
                    ProjectUpdateStatus.Updated => Results.Ok(result.Project),
                    ProjectUpdateStatus.Conflict => Results.Conflict(result),
                    _ => Results.NotFound()
                };
            });

        routes.MapPut(
            "/api/projects/{id:guid}/color",
            async (Guid id, UpdateProjectColorRequest request, IProjectService service, CancellationToken cancellationToken) =>
            {
                var result = await service.UpdateColorAsync(id, request, cancellationToken);
                return result.Status switch
                {
                    ProjectUpdateStatus.Updated => Results.Ok(result.Project),
                    ProjectUpdateStatus.Conflict => Results.Conflict(result),
                    _ => Results.NotFound()
                };
            });

        routes.MapPut(
            "/api/projects/{id:guid}/security",
            async (Guid id, UpdateProjectSecurityRequest request, IProjectService service, IDirectoryBrowser browser, CancellationToken cancellationToken) =>
            {
                // Grants are canonicalised on the way in, not on the way out of the picker, because a path
                // can also be typed or pasted. Without this, "C:\Proj\x", "c:\proj\x" and "C:\Proj\..\Proj\x"
                // become three grants over one directory, and revoking the one you can see leaves two.
                request = request with
                {
                    PrimaryDirectory = request.PrimaryDirectory is { } root ? browser.Canonicalize(root) : null,
                    DirectoryGrants = request.DirectoryGrants
                        .Select(item => item with { CanonicalRoot = browser.Canonicalize(item.CanonicalRoot) })
                        .ToArray()
                };
                var result = await service.UpdateSecurityAsync(id, request, cancellationToken);
                return result.Status switch
                {
                    ProjectUpdateStatus.Updated => Results.Ok(result.Project),
                    ProjectUpdateStatus.Conflict => Results.Conflict(result),
                    _ => Results.NotFound()
                };
            });

        routes.MapPut("/api/projects/{id:guid}/tool-policies",
            async (Guid id, ToolPolicySettings policy, IProjectService service, CancellationToken token) =>
                await service.SetToolPolicyAsync(id, policy, token) is { } project ? Results.Ok(project) : Results.NotFound());

        routes.MapDelete("/api/projects/{id:guid}/tool-policies/{serverId:guid}",
            async (Guid id, Guid serverId, string name, string schemaHash, IProjectService service, CancellationToken token) =>
                await service.RemoveToolPolicyAsync(id, serverId, name, schemaHash, token) is { } project ? Results.Ok(project) : Results.NotFound());

        routes.MapDelete(
            "/api/projects/{id:guid}",
            async (Guid id, long revision, IProjectService _, IChatRunDispatcher runs, CancellationToken cancellationToken) =>
            {
                var result = await runs.DeleteProjectAsync(id, revision, cancellationToken);
                return result.IsDeleted
                    ? Results.NoContent()
                    : result.Revision == 0 ? Results.NotFound() : Results.Conflict(result);
            });
    }

    private static async Task<IResult> OpenIdeWorkspaceAsync(HttpContext context, OpenIdeWorkspaceRequest request,
        IProjectService service, IDirectoryBrowser browser, CancellationToken cancellationToken)
    {
        // Only a native local IDE may opt its workspace into automatic write access.
        var remote = context.Connection.RemoteIpAddress;
        if (remote is null || !IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote)
            || context.Request.Headers.ContainsKey("Origin") || context.Request.Headers.ContainsKey("Sec-Fetch-Site"))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (string.IsNullOrWhiteSpace(request.WorkspaceRoot) || !Path.IsPathFullyQualified(request.WorkspaceRoot))
            return Results.BadRequest("The IDE workspace must be an absolute directory.");
        var workspace = await browser.ResolveAsync(request.WorkspaceRoot, cancellationToken);
        if (!workspace.IsFullyQualified || !workspace.DirectoryExists)
            return Results.BadRequest("The IDE workspace directory is unavailable.");

        var result = await service.OpenIdeWorkspaceAsync(new OpenIdeWorkspaceRequest(workspace.CanonicalPath),
            cancellationToken);
        return result.Status == ProjectUpdateStatus.Updated ? Results.Ok(result.Project) : Results.Conflict(result);
    }
}
