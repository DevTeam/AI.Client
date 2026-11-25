namespace AI.Acp.Agent;

using System.Text.Json;
using AI.Contracts.Chats;
using Host;
using JsonRpc;
using Protocol;

public sealed class SessionOptions : ISessionOptions
{
    public const string ModeOption = "mode";

    private static readonly (ToolApprovalMode Mode, SessionMode View)[] Modes =
    [
        (ToolApprovalMode.Ask, new SessionMode("ask", "Ask", "Confirm every tool call that changes something or reaches out")),
        (ToolApprovalMode.Auto, new SessionMode("auto", "Auto", "Ask only for the calls a risk check does not clear")),
        (ToolApprovalMode.FullAccess, new SessionMode("full-access", "Full access", "Run tool calls without asking"))
    ];

    public async Task<SessionModeState> ModesAsync(IHostApi api, Guid projectId, Guid chatId, CancellationToken cancellationToken) =>
        new(ModeId((await ChatAsync(api, projectId, chatId, cancellationToken)).ApprovalMode), [.. Modes.Select(item => item.View)]);

    public async Task<IReadOnlyList<SessionConfigOption>> ConfigOptionsAsync(IHostApi api, Guid projectId, Guid chatId,
        CancellationToken cancellationToken)
    {
        var chat = await ChatAsync(api, projectId, chatId, cancellationToken);
        return
        [
            new SessionConfigOption(ModeOption, "Approval", "When tool calls wait for a confirmation", "mode",
                ModeId(chat.ApprovalMode), [.. Modes.Select(item => new SessionConfigValue(item.View.Id, item.View.Name, item.View.Description))])
        ];
    }

    public async Task SetAsync(IHostApi api, Guid projectId, Guid chatId, string configId, JsonElement value,
        CancellationToken cancellationToken)
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        switch (configId)
        {
            case ModeOption:
                var mode = Modes.Where(item => item.View.Id == text).Select(item => (ToolApprovalMode?)item.Mode).FirstOrDefault()
                           ?? throw new JsonRpcException(JsonRpcException.InvalidParams, $"'{text}' is not a mode of this agent.");
                await api.SetApprovalModeAsync(projectId, chatId, mode, cancellationToken);
                break;
            default:
                throw new JsonRpcException(JsonRpcException.InvalidParams, $"'{configId}' is not an option of this agent.");
        }
    }

    private static string ModeId(ToolApprovalMode mode) => Modes.First(item => item.Mode == mode).View.Id;

    private static async Task<ChatDetails> ChatAsync(IHostApi api, Guid projectId, Guid chatId, CancellationToken cancellationToken) =>
        await api.GetChatAsync(projectId, chatId, cancellationToken)
        ?? throw new JsonRpcException(JsonRpcException.ResourceNotFound, $"Session '{chatId}' does not exist.");
}
