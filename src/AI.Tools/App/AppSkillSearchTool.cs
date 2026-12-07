namespace AI.Mcp.App;

using AI.Application.Search;
using AI.Application.Skills;
using AI.Application.Tools;
using AI.Contracts.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Text.Json;

public sealed record SkillSearchItem(string Id, string Name, string Description, string Source, string Kind,
    JsonElement? ParametersSchema, JsonElement? ResultSchema, string? ScopeDirectory = null, string? ArgumentHint = null);
public sealed record SkillSearchResult(IReadOnlyList<SkillSearchItem> Skills, bool MatchedQuery, string Guidance,
    int Remaining = 0, string? Error = null);

[McpServerToolType]
public sealed class AppSkillSearchTool(ISkillGuide skills, ISkillCandidateSelector selector, ISkillCatalog catalog) : IAppTool
{
    public McpServerTool Create(ToolRunContext run, IAppToolReply reply) =>
        new Session(skills, selector, catalog, run, reply).Create();

    private sealed class Session(ISkillGuide skills, ISkillCandidateSelector selector, ISkillCatalog catalog,
        ToolRunContext run, IAppToolReply reply)
    {
        public McpServerTool Create() => McpServerTool.Create(Search,
            new McpServerToolCreateOptions
            {
                SerializerOptions = reply.Json,
                Description = "Find available skills by task, family or name with 1-5 English words, such as "
                              + "'create sequence diagram' or the family 'mermaid'. Omit query to browse enabled skills. "
                              + "If a query has no matches, retry with other terms; "
                              + "MatchedQuery=false does not mean the catalog is empty. Broad results contain metadata only; "
                              + "search by exact skill ID to get its parameter and result schemas. A generic skill needs "
                              + "its data read with app_read and passed as parameters; a playbook returns instructions "
                              + "for you to follow with your own tools. For a nested workspace skill, pass the file or directory "
                              + "you are working on as targetPath here and to mcp_app__run_skill. Run a skill by its returned ID."
            });

        [McpServerTool(Name = "skill_search", ReadOnly = true, Destructive = false, Idempotent = true,
            OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(SkillSearchResult))]
        private async Task<CallToolResult> Search(string? query = null, int limit = 30, string? targetPath = null,
            CancellationToken cancellationToken = default)
        {
            var paths = run.WorkspaceSkillTargets();
            if (!string.IsNullOrWhiteSpace(targetPath)) paths = [.. paths, targetPath];
            var available = (await skills.EffectiveAsync(run.ProjectId, paths, cancellationToken)).ToArray();
            var shown = Math.Clamp(limit, 1, 50);
            var term = query?.Trim().TrimStart('/');
            var exact = available.FirstOrDefault(skill => skill.Id.Equals(term, StringComparison.OrdinalIgnoreCase))
                ?? available.Where(skill => skill.Workspace is { } workspace
                        && workspace.Name.Equals(term, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(skill => skill.Workspace!.ScopeDirectory.Length).FirstOrDefault();
            if (exact is null && term is not null && term == run.InvokedSkillId)
                exact = await catalog.GetByIdAsync(term, run.ProjectId, cancellationToken) is { } invoked
                    ? invoked with { Id = term } : null;
            if (exact is null && query is not null && !SearchText.IsEnglish(query))
                return reply.Reply(new SkillSearchResult([], false, SearchText.EnglishOnly, Error: "The query is not in English."), true);
            IReadOnlyList<SkillDefinition> found = string.IsNullOrWhiteSpace(query)
                ? available
                : exact is not null ? [exact] : selector.FindCandidates(query, available, available.Length);
            var matchedQuery = available.Length > 0 && (string.IsNullOrWhiteSpace(query) || found.Count > 0);
            var matches = found.Take(shown)
                .Select(item => new SkillSearchItem(item.Id, item.Name, exact is null ? Brief(item.Description) : item.Description,
                    item.Source, item.Kind, exact is not null ? item.ParametersSchema : null,
                    exact is not null ? item.ResultSchema : null, item.Workspace?.ScopeDirectory, item.ArgumentHint))
                .ToArray();
            var remaining = found.Count - matches.Length;
            var guidance = available.Length == 0
                ? "No enabled skills are available in this project."
                : string.IsNullOrWhiteSpace(query)
                    ? $"Showing {matches.Length} of {available.Length} enabled skills. Search by task or exact ID for others."
                : matchedQuery
                    ? "These enabled skills match the query, best first. Search by exact ID for full schemas."
                      + (remaining > 0 ? $" {remaining} more match; search more narrowly or raise limit." : string.Empty)
                    : "No skill matched the query. Retry with broader or alternate terms, or omit the query to browse enabled skills.";
            return reply.Reply(new SkillSearchResult(matches, matchedQuery, guidance, remaining));
        }

        private static string Brief(string description)
        {
            var flat = description.ReplaceLineEndings(" ").Trim();
            return flat.Length <= 200 ? flat : flat[..200] + "...";
        }
    }
}
