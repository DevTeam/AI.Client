namespace AI.Mcp.App;

using AI.Application.Runs;
using AI.Application.Notifications;
using AI.Application.Settings;
using AI.Application.Tools;
using AI.Bundles;
using AI.Contracts.Runs;
using AI.Contracts.Settings;
using AI.FileSystem;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Text.Json;

public sealed record BundleResult(string Operation, IReadOnlyList<McpBundleInfo> Bundles, string? Error = null);

[McpServerToolType]
public sealed class AppBundleTool(IMcpBundleStore store, IBundleSource source, IFileSystem files,
    Func<IUserPromptBroker> prompts, IAppDataChangeSignal changes) : IAppTool
{
    public McpServerTool Create(ToolRunContext run, IAppToolReply reply) => new Session(store, source, files, prompts, changes, run, reply).Create();

    private sealed class Session(IMcpBundleStore store, IBundleSource source, IFileSystem files,
        Func<IUserPromptBroker> prompts, IAppDataChangeSignal changes, ToolRunContext run, IAppToolReply reply)
    {
        public McpServerTool Create() => McpServerTool.Create(ManageAsync, new McpServerToolCreateOptions
        {
            SerializerOptions = reply.Json,
            Description = "List user MCPB receipts or request an interactive install, update or uninstall. "
                + "For install/update pass sha256 from mcp_bundle and optional versioned GitHub release url. "
                + "Omit url to let the person select the local file. For update/uninstall pass installed id. "
                + "Disable the server and stop sessions first. Never enables or launches code."
        });

        [McpServerTool(Name = "mcp_bundle_manage", ReadOnly = false, Destructive = true, Idempotent = false,
            OpenWorld = true, UseStructuredContent = true, OutputSchemaType = typeof(BundleResult))]
        private async Task<CallToolResult> ManageAsync(string operation, Guid? id = null, string? sha256 = null,
            string? url = null, CancellationToken cancellationToken = default)
        {
            var token = cancellationToken;
            try
            {
                var installed = await store.ListAsync(token);
                if (operation == "list") return reply.Reply(new BundleResult(operation, installed));
                if (operation is not ("install" or "update" or "uninstall") || !run.Interactive || run.IsSubtask)
                    throw new InvalidOperationException("Use an interactive conversation for install, update or uninstall.");
                var previous = operation == "install" ? null : installed.SingleOrDefault(item => item.Id == id)
                    ?? throw new InvalidOperationException("Select a user bundle from list.");
                if (operation == "uninstall")
                {
                    await ConfirmAsync($"Remove {previous!.Name} {previous.Version} ({previous.Id}), files and global tool policies?", token);
                    await store.RemoveAsync(previous.Id, token);
                    changes.Notify();
                    return reply.Reply(new BundleResult(operation, []));
                }
                if (sha256 is not { Length: 64 } || !sha256.All(char.IsAsciiHexDigit))
                    throw new ArgumentException("Inspect first and provide the exact SHA-256.");
                byte[] data;
                if (url != null) data = await source.DownloadAsync(url, token);
                else
                {
                    var file = await ChooseAsync("file", "Select the reviewed .mcpb archive", token);
                    if (!file.EndsWith(".mcpb", StringComparison.OrdinalIgnoreCase)
                        || await files.GetEntryAsync(file, token) is not { IsDirectory: false, Length: > 0 and <= McpBundleReader.Limit } entry)
                        throw new InvalidDataException("Expected a local .mcpb up to 24 MiB.");
                    await using var stream = await files.OpenReadAsync(file, token) ?? throw new FileNotFoundException();
                    data = new byte[entry.Length];
                    await stream.ReadExactlyAsync(data, token);
                }
                var plan = await store.ImportAsync(data, null, null, token);
                if (!plan.Sha256.Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 mismatch. Inspect the archive again.");
                var root = plan.RequiresRoot ? await ChooseAsync("directory", "Select a trusted project directory", token) : null;
                var prior = previous == null ? "" : $" replacing {previous.Name} {previous.Version} ({previous.Id})";
                await ConfirmAsync($"{operation} {plan.Name} {plan.Version}{prior}? SHA-256 {plan.Sha256}. "
                    + $"Source {url ?? "local file"}. Launch {plan.Command} {JsonSerializer.Serialize(plan.Arguments)}. "
                    + $"Project {root ?? "none"}. Publisher unverified. Discovery runs code as you. Server remains disabled.", token);
                var saved = previous == null ? await store.ImportAsync(data, plan.Sha256, root, token)
                    : await store.UpdateAsync(previous.Id, previous.Sha256, data, plan.Sha256, root, token);
                changes.Notify();
                return reply.Reply(new BundleResult(operation, [saved]));
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException or ArgumentException
                or HttpRequestException or JsonException or UnauthorizedAccessException or KeyNotFoundException or NotSupportedException
                || e is OperationCanceledException && !token.IsCancellationRequested)
            {
                return reply.Reply(new BundleResult(operation, [], e.Message), true);
            }
        }

        private async Task<string> ChooseAsync(string kind, string text, CancellationToken token)
        {
            var response = await prompts().AskAsync(run, new UserPromptRequest([new("path", text, null, [], false, false, kind)]),
                Timeout.InfiniteTimeSpan, token);
            if (response.Outcome == UserPromptOutcome.Answered && response.Answers.SingleOrDefault(a => a.QuestionId == "path")?.Other is { Length: > 0 } path)
                return path;
            throw new InvalidOperationException("Selection cancelled.");
        }

        private async Task ConfirmAsync(string text, CancellationToken token)
        {
            var response = await prompts().AskAsync(run, new UserPromptRequest([new("confirm", text, "MCP Bundles",
                [new("Cancel", null, true), new("Confirm", null)], false, false)]), Timeout.InfiniteTimeSpan, token);
            if (response.Outcome != UserPromptOutcome.Answered ||
                response.Answers.SingleOrDefault(a => a.QuestionId == "confirm")?.Selected is not [1])
                throw new InvalidOperationException("No change confirmed.");
        }
    }
}
