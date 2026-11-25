namespace AI.Acp.Agent;

using System.Text.Json;
using AI.Contracts.Chats;
using Host;
using JsonRpc;
using Protocol;

public sealed class SessionOptions : ISessionOptions
{
    public const string ModeOption = "mode";
    public const string ModelOption = "model";
    public const string ReasoningOption = "reasoning";

    /// <summary>The value that leaves a setting to the level above the chat.</summary>
    private const string Default = "default";

    private static readonly string[] Efforts = ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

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
        var connections = (await api.GetSettingsAsync(cancellationToken)).Connections.Where(connection => connection.Enabled).ToArray();
        var fallback = connections.FirstOrDefault(connection => connection.IsDefault);
        return
        [
            new SessionConfigOption(ModeOption, "Approval", "When tool calls wait for a confirmation", "mode",
                ModeId(chat.ApprovalMode), [.. Modes.Select(item => new SessionConfigValue(item.View.Id, item.View.Name, item.View.Description))]),
            // The user's connections are the models: each names an endpoint and the model it runs.
            new SessionConfigOption(ModelOption, "Model", "The connection this chat's turns use", "model",
                chat.ConnectionId is { } chosen && connections.Any(connection => connection.Id == chosen) ? chosen.ToString() : Default,
                [
                    new SessionConfigValue(Default, fallback is null ? "Default" : $"Default ({fallback.Name})",
                        "The project's connection, or the user's default one"),
                    .. connections.Select(connection => new SessionConfigValue(connection.Id.ToString(), connection.Name, connection.Model))
                ]),
            new SessionConfigOption(ReasoningOption, "Reasoning", "How hard the model thinks; models may support fewer levels", "thought_level",
                chat.ReasoningEffort is { } effort && Efforts.Contains(effort) ? effort : Default,
                [
                    new SessionConfigValue(Default, "Default", "The connection's own setting"),
                    .. Efforts.Select(level => new SessionConfigValue(level, char.ToUpperInvariant(level[0]) + level[1..]))
                ])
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
            case ModelOption:
                Guid? connection = text == Default ? null
                    : Guid.TryParse(text, out var id) && (await api.GetSettingsAsync(cancellationToken)).Connections
                        .Any(item => item.Id == id && item.Enabled)
                        ? id
                        : throw new JsonRpcException(JsonRpcException.InvalidParams, $"'{text}' is not an enabled connection.");
                var chat = await ChatAsync(api, projectId, chatId, cancellationToken);
                await api.SetConnectionAsync(projectId, chatId, connection, chat.Revision, cancellationToken);
                break;
            case ReasoningOption:
                if (text != Default && !Efforts.Contains(text))
                    throw new JsonRpcException(JsonRpcException.InvalidParams, $"'{text}' is not a reasoning level.");
                await api.SetReasoningEffortAsync(projectId, chatId, text == Default ? null : text, cancellationToken);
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
