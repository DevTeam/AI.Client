namespace AI.Acp.Agent;

using System.Text;
using System.Text.Json;
using JsonRpc;

/// <summary>
/// The message text a <c>session/prompt</c> becomes. This version takes the content every ACP agent
/// must accept: text, and links to resources, which are named in the text for the model to open
/// with its file tools. Embedded resources and images are not advertised, so a client does not send them.
/// </summary>
public sealed class PromptTextBuilder : IPromptTextBuilder
{
    public string Build(IReadOnlyList<JsonElement> prompt)
    {
        var text = new StringBuilder();
        var links = new List<string>();
        foreach (var block in prompt)
        {
            var type = block.TryGetProperty("type", out var typeValue) ? typeValue.GetString() : null;
            switch (type)
            {
                case "text":
                    var value = block.TryGetProperty("text", out var textValue) ? textValue.GetString() : null;
                    if (!string.IsNullOrEmpty(value))
                    {
                        if (text.Length > 0) text.Append("\n\n");
                        text.Append(value);
                    }

                    break;
                case "resource_link":
                    var uri = block.TryGetProperty("uri", out var uriValue) ? uriValue.GetString() : null;
                    if (string.IsNullOrWhiteSpace(uri))
                        throw new JsonRpcException(JsonRpcException.InvalidParams, "A resource_link block needs a uri.");
                    links.Add(Display(uri));
                    break;
                default:
                    throw new JsonRpcException(JsonRpcException.InvalidParams,
                        $"Content of type '{type ?? "(none)"}' is not supported by this agent.");
            }
        }

        if (links.Count > 0)
        {
            if (text.Length > 0) text.Append("\n\n");
            text.Append("Referenced files:");
            foreach (var link in links) text.Append("\n- ").Append(link);
        }

        if (text.Length == 0) throw new JsonRpcException(JsonRpcException.InvalidParams, "The prompt is empty.");
        return text.ToString();
    }

    /// <summary>A <c>file:</c> URI as the local path the model's tools take; anything else as it is.</summary>
    private static string Display(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile ? parsed.LocalPath : uri;
}
