namespace AI.Mcp.App;

using AI.Application.Chats;
using AI.Application.Settings;
using AI.Application.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class AppAssistantPublishSuggestionsTool(IBackgroundAssistant assistant) : IAppTool
{
    public bool IsAvailable(ToolRunContext run) => run.Kind == BackgroundAssistantChatKindPolicy.AssistantKind;

    public McpServerTool Create(ToolRunContext run, IAppToolReply reply) => new Session(assistant, run, reply).Create();

    private sealed class Session(IBackgroundAssistant assistant, ToolRunContext run, IAppToolReply reply)
    {
        public McpServerTool Create() => McpServerTool.Create(Publish,
            new McpServerToolCreateOptions
            {
                SerializerOptions = reply.Json,
                Description = "Submit the complete list of cards for this assistant review. Each suggestion needs observationId, "
                    + "title, message, and action (openChat, openQuestion, resume, or openConnection). Use a current observation "
                    + "ID and an action supported by that observation. An empty list means no cards, and an observation that needs "
                    + "no card is left out (an entry with action none is ignored). If rejected, correct the listed "
                    + "issues and resubmit the complete list. An accepted list replaces the previous list and becomes visible only "
                    + "when this review completes. The tool does not execute any of the suggested actions."
            });

        [McpServerTool(Name = "assistant_publish_suggestions", ReadOnly = false, Destructive = false, Idempotent = true,
            OpenWorld = false, UseStructuredContent = true, OutputSchemaType = typeof(AssistantSuggestionSubmission))]
        private CallToolResult Publish(AssistantReviewProposal?[] suggestions)
        {
            var result = assistant.StageSuggestions(run, suggestions);
            return reply.Reply(result, isError: !result.Accepted);
        }
    }
}
