namespace AI.Mcp.App;

using AI.Application;
using AI.Application.Runs;
using AI.Application.Tools;
using AI.Contracts;
using AI.Contracts.Runs;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

public sealed class BrowserRequestControl(IBrowserSessions sessions, Func<IUserPromptBroker> broker) : IAppTool
{
    public bool IsAvailable(ToolRunContext run) => sessions.Available;

    public McpServerTool Create(ToolRunContext run, IAppToolReply reply)
    {
        async Task<CallToolResult> RequestAsync(CancellationToken cancellationToken, string purpose = "authentication")
        {
            var question = purpose switch
            {
                "authentication" => "Sign in on the site to continue",
                "verification" => "Complete verification on the site",
                "private_input" => "Enter your details on the site",
                "user_action" => "Complete the requested step on the site",
                _ => null
            };
            if (!run.Interactive || question == null)
                return reply.Reply(new { error = "An interactive chat and a supported purpose are required." }, true);

            var id = Guid.NewGuid();
            Task<BrowserResult> SendAsync(string action) => sessions.ExecuteAsync(run.ProjectId, run.ChatId,
                run.BranchId, new(action, ControlId: id), true, CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            var start = await SendAsync("requestControl");
            if (start.Error != null) return reply.Reply(new { error = start.Error }, true);

            BrowserResult end;
            var answered = false;
            try
            {
                var response = await broker().AskAsync(run, new UserPromptRequest(
                    [new UserPromptQuestion("browser", question, "Browser", [new("Return control", null)], false, false)],
                    BrowserControl: id), Timeout.InfiniteTimeSpan, cancellationToken);
                answered = response.Outcome == UserPromptOutcome.Answered;
            }
            finally
            {
                end = await SendAsync(answered ? "finishControl" : "cancelControl");
            }
            return answered && end.Error == null
                ? reply.Reply(new { status = "Control returned. Inspect the page before acting." })
                : reply.Reply(new { error = "Control was not returned. Stop this workflow. Do not retry automatically." }, true);
        }

        return McpServerTool.Create(RequestAsync, new McpServerToolCreateOptions
        {
            Name = "browser_request_control", SerializerOptions = reply.Json,
            Description = "After navigating, pause for the user to interact directly with the browser. Use for sign-in, MFA or personal data. Never ask for secrets in chat. Purpose: authentication, verification, private_input or user_action. After return call browser_inspect first."
        });
    }
}
