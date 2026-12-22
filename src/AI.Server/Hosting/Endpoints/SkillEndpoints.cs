namespace AI.Server.Hosting.Endpoints;

using AI.Application.Skills;
using AI.Contracts.Skills;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

public sealed class SkillEndpoints : IEndpointModule
{
    public void Map(IEndpointRouteBuilder routes)
    {
        // The composer can show stored skills and workspace roots while deeper discovery runs.
        routes.MapGet("/api/skills", async (Guid? projectId, bool? brief, bool? rootsOnly, bool? storedOnly, ISkillCatalog catalog, CancellationToken token) =>
        {
            var skills = storedOnly == true ? await catalog.ListStoredAsync(projectId, token)
                : rootsOnly == true
                ? await catalog.ListForPathsAsync(projectId, [], token)
                : await catalog.ListAsync(projectId, token);
            return Results.Ok(brief == true
                ? skills.GroupBy(skill => skill.Id, StringComparer.Ordinal)
                    .Select(group => group.MaxBy(skill => skill.ScopePriority())! with { Content = string.Empty }).ToArray()
                : skills);
        });
        routes.MapGet("/api/skills/runs", (ISkillRunner runner) => Results.Ok(runner.ListRecent()));
        routes.MapGet("/api/skills/resolve", async (string id, Guid? projectId, ISkillCatalog catalog, CancellationToken token) =>
            await catalog.GetByIdAsync(id, projectId, token) is { } skill ? Results.Ok(skill) : Results.NotFound());
        // Both what the drawer lists and the discovery issues it reports, from one walk: a refresh
        // used to ask for them separately and pay for the project's directories twice.
        routes.MapGet("/api/projects/{projectId:guid}/workspace-skills",
            async (Guid projectId, IWorkspaceSkillCatalog workspace, CancellationToken token) =>
                Results.Ok(await workspace.DiscoverAsync(projectId, token)));
        routes.MapGet("/api/projects/{projectId:guid}/workspace-skill-diagnostics",
            async (Guid projectId, IWorkspaceSkillCatalog workspace, CancellationToken token) =>
                Results.Ok((await workspace.DiscoverAsync(projectId, token)).Diagnostics));
        routes.MapPost("/api/skills", async (SkillWriteRequest request, ISkillCatalog catalog, CancellationToken token) =>
            ToResult(await catalog.SaveAsync(request, token)));
        routes.MapPut("/api/skills/{id}", async (string id, SkillWriteRequest request, ISkillCatalog catalog,
            CancellationToken token) =>
        {
            try
            {
                if (SkillMarkdown.Parse(request.Content, request.Scope, request.ProjectId).Id != id)
                    return Results.BadRequest("The skill ID does not match the URL.");
            }
            catch (Exception error) when (error is ArgumentException or FormatException or JsonException)
            {
                return Results.BadRequest(error.Message);
            }
            return ToResult(await catalog.SaveAsync(request, token));
        });
        routes.MapDelete("/api/skills/{id}", async (string id, string scope, Guid? projectId, long revision,
            ISkillCatalog catalog, CancellationToken token) =>
            ToResult(await catalog.DeleteAsync(id, scope, projectId, revision, token)));
    }

    private static IResult ToResult(SkillWriteResult result) => result.Status switch
    {
        "Saved" => Results.Ok(result.Skill),
        "Deleted" => Results.NoContent(),
        "Conflict" => Results.Conflict(result.Skill),
        "NotFound" => Results.NotFound(),
        _ => Results.Problem(result.Error, statusCode: StatusCodes.Status400BadRequest)
    };
}
