namespace AI.Acp.Agent;

using System.Text.Json;
using AI.Contracts.Chats;
using Protocol;

/// <summary>A tool call as an ACP client shows it, described the way the Host's own UI describes it.</summary>
public sealed record ToolCallView(string Title, string Kind, IReadOnlyList<ToolCallLocation> Locations, JsonElement? RawInput);

/// <summary>A tool result as an ACP client shows it.</summary>
public sealed record ToolResultView(bool Failed, IReadOnlyList<ToolCallContent> Content, IReadOnlyList<ToolCallLocation> Locations);

public interface IToolCallDescriber
{
    /// <param name="name">The model-facing name, with the server prefix the Host gives it.</param>
    /// <param name="arguments">The call's arguments as the model wrote them, JSON or not.</param>
    ToolCallView DescribeCall(string name, string? arguments);

    /// <param name="result">The tool message that answered the call.</param>
    /// <param name="content">Its stored content, which a compact transcript may have left out of <paramref name="result"/>.</param>
    ToolResultView DescribeResult(string name, string? arguments, ChatMessageView result, string? content);
}
