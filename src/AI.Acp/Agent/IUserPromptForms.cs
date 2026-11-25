namespace AI.Acp.Agent;

using System.Text.Json;
using System.Text.Json.Nodes;
using AI.Contracts.Runs;

/// <summary>
/// An <c>ask_user</c> prompt as an ACP form elicitation (<c>elicitation/create</c>, mode <c>form</c>),
/// and the client's answer back as the Host's response.
/// </summary>
public interface IUserPromptForms
{
    /// <summary>The <c>elicitation/create</c> parameters for <paramref name="prompt"/> in a session.</summary>
    JsonObject Request(string sessionId, UserPrompt prompt);

    /// <summary>
    /// The Host's answer for the client's result: what was filled in for an accepted form, the prompt
    /// dismissed for a declined or cancelled one.
    /// </summary>
    UserPromptResponse Response(UserPrompt prompt, JsonElement result);
}
