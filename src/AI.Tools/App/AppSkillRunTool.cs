namespace AI.Mcp.App;

using AI.Application.Skills;
using AI.Application.Tools;
using AI.Contracts.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Text.Json;
using System.Text.Json.Nodes;

[McpServerToolType]
public sealed class AppSkillRunTool(ISkillRunner runner, IToolCatalogRegistry catalog) : IAppTool
{
    public McpServerTool Create(ToolRunContext run, IAppToolReply reply) => new Session(runner, catalog, run, reply).Create();

    /// <summary>
    /// A playbook names an MCP tool without its mcp_&lt;server id&gt;__ prefix, which differs per
    /// installation, so the model is handed the names it calls the tools by in this run. A name
    /// no tool here carries is kept as written, so the model can still tell it is missing.
    /// </summary>
    public static JsonElement WithCallNames(JsonElement output, IReadOnlyList<string> declared, IReadOnlyList<string> pinned)
    {
        var names = declared
            .SelectMany(name => pinned.Where(call => call == name || call.EndsWith("__" + name, StringComparison.Ordinal))
                .DefaultIfEmpty(name))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var node = JsonNode.Parse(output.GetRawText())!.AsObject();
        node["tools"] = new JsonArray(names.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());
        return JsonSerializer.SerializeToElement(node);
    }

    private sealed class Session(ISkillRunner runner, IToolCatalogRegistry catalog, ToolRunContext run, IAppToolReply reply)
    {
        public McpServerTool Create() => McpServerTool.Create(RunAsync,
            new McpServerToolCreateOptions
            {
                SerializerOptions = reply.Json,
                Description = "Run a skill from the skill catalog or mcp_app__skill_search. Pass its ID and a 'parameters' JSON object matching its "
                              + "schema; pass {} when every parameter is optional and none applies. The application supplies the current project scope; chat IDs outside it are rejected. "
                              + "Pass targetPath when selecting a nested workspace skill by its returned ID. "
                              + "A forked skill runs in a subagent and returns its result. "
                              + "A generic skill runs in an isolated model without tools: read its data with app_read first and pass it "
                              + "in the arguments; it returns JSON in output. A playbook returns output.instructions and output.context "
                              + "(current project, chat and branch ids): follow the instructions right away in this turn with your "
                              + "ordinary tools, then give the result they ask for. A follow-up on the same task continues them rather than running the skill again. "
                              + "Use chat-rename mode=requested only when the user explicitly asked to rename that chat. "
                              + "The result reports Completed, Skipped or Failed and includes the affected chat ID."
            });

        [McpServerTool(Name = "run_skill", ReadOnly = false, Destructive = true, Idempotent = false,
            OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(SkillRunRecord))]
        private async Task<CallToolResult> RunAsync(string skillId, JsonElement? parameters = null, string? targetPath = null,
            CancellationToken cancellationToken = default)
        {
            if (run.ProjectId == Guid.Empty)
                return reply.Reply(new SkillRunRecord(Guid.Empty, skillId, run.ProjectId, null, "Failed",
                    "A project context is required to run a skill.", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), true);
            var paths = run.WorkspaceSkillTargets();
            if (!string.IsNullOrWhiteSpace(targetPath)) paths = [.. paths, targetPath];
            var result = await runner.RunAsync(new SkillInvocation(skillId, run.ProjectId, parameters ?? default,
                run.ChatId, run.BranchId, UserInitiated: run.InvokedSkillId == skillId, TargetPaths: paths,
                RunContext: run), cancellationToken);
            // A playbook's steps need the tools it declares; pinning them here saves the model a
            // tool_search before it can take the first step. Permissions are unaffected.
            if (result.Output is { ValueKind: JsonValueKind.Object } output && output.TryGetProperty("kind", out var kind)
                && kind.GetString() == SkillKinds.Playbook)
            {
                // A model that has just followed a playbook to its last step sometimes loads it
                // again and starts over, asking the user the same questions a second time. The
                // instructions are already in its context, so the repeat gets none.
                var arguments = output.TryGetProperty("arguments", out var given) ? given.GetRawText() : string.Empty;
                if (!catalog.TryRecordPlaybook(run, result.SkillId, arguments))
                    return reply.Reply(result with
                    {
                        Status = "Skipped",
                        Message = "This playbook was already loaded in this turn; its instructions are in the earlier result "
                                  + "and apply whatever the parameters. Do not start it over or repeat questions already answered: "
                                  + "continue from the last step you finished with your other tools, or give your final answer "
                                  + "if every step is done.",
                        Output = null
                    }, false);
                if (output.TryGetProperty("tools", out var tools))
                {
                    var declared = tools.EnumerateArray().Select(tool => tool.GetString() ?? string.Empty).ToArray();
                    result = result with { Output = WithCallNames(output, declared, catalog.Pin(run, declared)) };
                }
            }
            return reply.Reply(result, result.Status is "Failed" or "Cancelled");
        }
    }
}
