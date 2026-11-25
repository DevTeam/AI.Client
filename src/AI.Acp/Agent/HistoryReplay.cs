namespace AI.Acp.Agent;

using AI.Contracts.Chats;
using Host;
using JsonRpc;
using Protocol;

/// <summary>
/// Sends a chat's stored conversation as <c>session/update</c> notifications, as <c>session/load</c>
/// requires: the person's messages as <c>user_message_chunk</c>, answers as
/// <c>agent_message_chunk</c>, and tool calls with their results and file diffs as in a live turn.
/// </summary>
internal sealed class HistoryReplay(IHostApi api, IJsonRpcPeer peer, AcpSession session, IToolCallDescriber describer)
{
    public async Task ReplayAsync(ChatDetails transcript, CancellationToken cancellationToken)
    {
        var tools = new TurnTools(describer);
        foreach (var message in transcript.Messages)
        {
            if (message is { Role: "User", ContentOmitted: false, Content.Length: > 0 })
                await SendAsync(new UserMessageChunk(message.Id.ToString(), new TextContent(message.Content)), cancellationToken);
            else if (message is { Role: "Assistant", ContentOmitted: false } && !string.IsNullOrWhiteSpace(message.Content))
                await SendAsync(new AgentMessageChunk(message.Id.ToString(), new TextContent(message.Content.Trim())), cancellationToken);

            var updates = await tools.ObserveMessagesAsync([message],
                tool => api.GetMessageContentAsync(session.ProjectId, session.ChatId, tool.Id, cancellationToken));
            foreach (var update in updates) await SendAsync(update, cancellationToken);
            // A turn keeps its file changes on its last answer.
            if (message.WorkspaceChanges is { } changes)
                foreach (var update in tools.ObserveChanges(changes)) await SendAsync(update, cancellationToken);
        }
    }

    private Task SendAsync(object update, CancellationToken cancellationToken) =>
        peer.NotifyAsync(AcpMethods.SessionUpdate, new SessionNotification(session.Id, update), cancellationToken);
}
