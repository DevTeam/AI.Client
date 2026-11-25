namespace AI.Acp.Agent;

using System.Text.Json;

/// <summary>The message text the content blocks of a <c>session/prompt</c> become.</summary>
public interface IPromptTextBuilder
{
    /// <exception cref="JsonRpc.JsonRpcException">A block this agent does not take, or an empty prompt.</exception>
    string Build(IReadOnlyList<JsonElement> prompt);
}
