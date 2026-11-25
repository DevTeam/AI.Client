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
    public const string NewSession = "session/new";
    public const string Prompt = "session/prompt";
    public const string Cancel = "session/cancel";
    public const string SessionUpdate = "session/update";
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

public sealed record InitializeParams(int ProtocolVersion, Implementation? ClientInfo = null);

public sealed record PromptCapabilities(bool Image, bool Audio, bool EmbeddedContext);

public sealed record McpCapabilities(bool Http, bool Sse);

public sealed record AgentCapabilities(bool LoadSession, PromptCapabilities PromptCapabilities, McpCapabilities McpCapabilities);

public sealed record InitializeResult(
    int ProtocolVersion,
    AgentCapabilities AgentCapabilities,
    Implementation AgentInfo,
    IReadOnlyList<JsonElement> AuthMethods);

public sealed record NewSessionParams(string Cwd, IReadOnlyList<JsonElement>? McpServers = null);

public sealed record NewSessionResult(string SessionId);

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
