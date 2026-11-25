namespace AI.Acp.Agent;

using System.Text.Json;
using AI.Contracts.Resources;
using Host;

/// <summary>What a <c>session/prompt</c> sends: the message text and the resources beside it.</summary>
public sealed record PromptContent(string Text, IReadOnlyList<ChatResource> Resources);

/// <summary>Turns the content blocks of a <c>session/prompt</c> into a Host message.</summary>
public interface IPromptContentBuilder
{
    /// <summary>
    /// Text blocks become the message text. Files on this computer become workspace references the
    /// Host reads when the message is sent, a line range in the URI fragment included; anything else
    /// with content (embedded text without a file, blobs, images) is uploaded to the project.
    /// </summary>
    /// <exception cref="JsonRpc.JsonRpcException">A block this agent does not take, or an empty prompt.</exception>
    Task<PromptContent> BuildAsync(IHostApi api, Guid projectId, IReadOnlyList<JsonElement> prompt, CancellationToken cancellationToken);
}
