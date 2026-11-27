// ReSharper disable NotAccessedPositionalProperty.Global
namespace AI.Acp.Protocol;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// The Agent Client Protocol messages this agent reads and writes, version 1
/// (https://agentclientprotocol.com/protocol). Property names follow the wire in camelCase through
/// <see cref="AcpJson.Options"/>; values the protocol spells in snake_case are spelled here as
/// string constants.
/// </summary>
public static class AcpMethods
{
    public const string Initialize = "initialize";
    public const string OpenIdeWorkspace = "_ai-client/open_workspace";
    public const string NewSession = "session/new";
    public const string Prompt = "session/prompt";
    public const string Cancel = "session/cancel";
    public const string LoadSession = "session/load";
    public const string SetMode = "session/set_mode";
    public const string SetConfigOption = "session/set_config_option";
    public const string SessionUpdate = "session/update";
    public const string RequestPermission = "session/request_permission";
    public const string Elicit = "elicitation/create";
}

public static class AcpToolStatus
{
    public const string Pending = "pending";
    public const string InProgress = "in_progress";
    public const string Completed = "completed";
    public const string Failed = "failed";
}

public static class AcpToolKind
{
    public const string Read = "read";
    public const string Edit = "edit";
    public const string Delete = "delete";
    public const string Move = "move";
    public const string Search = "search";
    public const string Execute = "execute";
    public const string Fetch = "fetch";
    public const string Other = "other";
}

public static class AcpPermissionKind
{
    public const string AllowOnce = "allow_once";
    public const string AllowAlways = "allow_always";
    public const string RejectOnce = "reject_once";
    public const string RejectAlways = "reject_always";
}

public static class AcpStopReasons
{
    public const string EndTurn = "end_turn";
    public const string MaxTurnRequests = "max_turn_requests";
    public const string Cancelled = "cancelled";
}

public static class AcpJson
{
    /// <summary>The protocol version this agent speaks.</summary>
    public const int ProtocolVersion = 1;

    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

public sealed record Implementation(string Name, string Version, string? Title = null);

public sealed record InitializeParams(int ProtocolVersion, Implementation? ClientInfo = null, JsonElement? ClientCapabilities = null)
{
    /// <summary>Whether the client takes form elicitations: <c>clientCapabilities.elicitation.form</c> present and not null.</summary>
    public bool TakesForms =>
        ClientCapabilities is { ValueKind: JsonValueKind.Object } capabilities
        && capabilities.TryGetProperty("elicitation", out var elicitation) && elicitation.ValueKind == JsonValueKind.Object
        && elicitation.TryGetProperty("form", out var form) && form.ValueKind == JsonValueKind.Object;
}

public sealed record PromptCapabilities(bool Image, bool Audio, bool EmbeddedContext);

public sealed record McpCapabilities(bool Http, bool Sse);

public sealed record AgentCapabilities(bool LoadSession, PromptCapabilities PromptCapabilities, McpCapabilities McpCapabilities);

public sealed record InitializeResult(
    int ProtocolVersion,
    AgentCapabilities AgentCapabilities,
    Implementation AgentInfo,
    IReadOnlyList<JsonElement> AuthMethods);

public sealed record NewSessionParams(string Cwd, IReadOnlyList<JsonElement>? McpServers = null);

public sealed record OpenIdeWorkspaceParams(string WorkspaceRoot,
    IReadOnlyList<JsonElement>? McpServers = null);

/// <summary>
/// The answer to <c>session/new</c>. <see cref="Modes"/> and <see cref="ConfigOptions"/> are the
/// protocol's; <see cref="ProjectId"/> and <see cref="HostAddress"/> are this agent's additions, which a
/// client may ignore. They say where the chat the session belongs to can be opened in full — the Web app
/// or Desktop — which is what an editor's "Open in AI Client" needs and cannot work out for itself.
/// </summary>
public sealed record NewSessionResult(
    string SessionId,
    SessionModeState? Modes = null,
    IReadOnlyList<SessionConfigOption>? ConfigOptions = null,
    string? ProjectId = null,
    string? HostAddress = null);

public sealed record PromptParams(string SessionId, IReadOnlyList<JsonElement> Prompt);

public sealed record PromptResult(string StopReason);

public sealed record CancelParams(string SessionId);

/// <summary>The parameters of <c>session/update</c>; <see cref="Update"/> is one of the update records.</summary>
public sealed record SessionNotification(string SessionId, object Update);

public sealed record TextContent(string Text)
{
    public string Type { get; init; } = "text";
}

/// <summary>A piece of the agent's answer; pieces with one <see cref="MessageId"/> belong to one message.</summary>
public sealed record AgentMessageChunk(string MessageId, TextContent Content)
{
    public string SessionUpdate { get; init; } = "agent_message_chunk";
}

public sealed record ToolCallLocation(string Path, int? Line = null);

/// <summary>Tool call content of type <c>content</c>: a content block shown with the call.</summary>
public sealed record ToolCallContent(TextContent Content)
{
    public string Type { get; init; } = "content";
}

/// <summary>A tool call the agent started (<c>tool_call</c>).</summary>
public sealed record ToolCallStart(
    string ToolCallId,
    string Title,
    string Kind,
    string Status,
    IReadOnlyList<ToolCallContent>? Content = null,
    IReadOnlyList<ToolCallLocation>? Locations = null,
    JsonElement? RawInput = null)
{
    public string SessionUpdate { get; init; } = "tool_call";
}

/// <summary>A change to a tool call (<c>tool_call_update</c>); fields left null are unchanged.</summary>
public sealed record ToolCallProgress(
    string ToolCallId,
    string? Status = null,
    string? Title = null,
    string? Kind = null,
    IReadOnlyList<ToolCallContent>? Content = null,
    IReadOnlyList<ToolCallLocation>? Locations = null,
    JsonElement? RawInput = null)
{
    public string SessionUpdate { get; init; } = "tool_call_update";
}

public sealed record PermissionOption(string OptionId, string Name, string Kind);

/// <summary>
/// The parameters of <c>session/request_permission</c>. <see cref="ToolCall"/> carries the
/// <c>tool_call_update</c> fields without the discriminator.
/// </summary>
public sealed record RequestPermissionParams(string SessionId, PermissionToolCall ToolCall, IReadOnlyList<PermissionOption> Options);

public sealed record PermissionToolCall(
    string ToolCallId,
    string? Title = null,
    string? Kind = null,
    string? Status = null,
    IReadOnlyList<ToolCallContent>? Content = null,
    IReadOnlyList<ToolCallLocation>? Locations = null,
    JsonElement? RawInput = null);

public sealed record PermissionOutcome(string Outcome, string? OptionId = null);

public sealed record RequestPermissionResult(PermissionOutcome Outcome);

public sealed record SessionMode(string Id, string Name, string? Description = null);

public sealed record SessionModeState(string CurrentModeId, IReadOnlyList<SessionMode> AvailableModes);

public sealed record SessionConfigValue(string Value, string Name, string? Description = null);

/// <summary>A session configuration option; this agent offers only <c>select</c> ones.</summary>
public sealed record SessionConfigOption(
    string Id,
    string Name,
    string? Description,
    string? Category,
    string CurrentValue,
    IReadOnlyList<SessionConfigValue> Options)
{
    public string Type { get; init; } = "select";
}

public sealed record LoadSessionParams(string SessionId, string Cwd, IReadOnlyList<JsonElement>? McpServers = null);

public sealed record LoadSessionResult(SessionModeState Modes, IReadOnlyList<SessionConfigOption> ConfigOptions,
    string? ProjectId = null, string? HostAddress = null);

public sealed record SetModeParams(string SessionId, string ModeId);

public sealed record SetConfigOptionParams(string SessionId, string ConfigId, JsonElement Value);

public sealed record SetConfigOptionResult(IReadOnlyList<SessionConfigOption> ConfigOptions);

/// <summary>A piece of a message the person sent, replayed by <c>session/load</c>.</summary>
public sealed record UserMessageChunk(string MessageId, TextContent Content)
{
    public string SessionUpdate { get; init; } = "user_message_chunk";
}

public sealed record AvailableCommandInput(string Hint);

public sealed record AvailableCommand(string Name, string Description, AvailableCommandInput? Input = null);

/// <summary>The commands a client may offer after "/" in its input (<c>available_commands_update</c>).</summary>
public sealed record AvailableCommandsUpdate(IReadOnlyList<AvailableCommand> AvailableCommands)
{
    public string SessionUpdate { get; init; } = "available_commands_update";
}

public sealed record PlanEntry(string Content, string Priority, string Status);

/// <summary>The agent's plan (<c>plan</c>); a client replaces the whole list each time.</summary>
public sealed record PlanUpdate(IReadOnlyList<PlanEntry> Entries)
{
    public string SessionUpdate { get; init; } = "plan";
}
