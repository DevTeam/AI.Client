namespace AI.Acp.Agent;

using System.Collections.Concurrent;
using System.Text.Json;
using AI.Contracts.Chats;
using Host;
using JsonRpc;
using Protocol;

/// <summary>
/// The agent side of one ACP connection: it answers the client's requests by driving the Host.
/// </summary>
internal sealed class AcpAgent(
    IHostConnector connector,
    IHostApiFactory apiFactory,
    IWorkspaceProjects projects,
    IPromptContentBuilder promptContent,
    IToolCallDescriber describer,
    IClientMcpServers mcpServers,
    TextWriter log) : IJsonRpcHandler, IDisposable
{
    private readonly ConcurrentDictionary<string, AcpSession> _sessions = new(StringComparer.Ordinal);
    private IHostApi? _api;

    public async Task<object?> HandleRequestAsync(IJsonRpcPeer peer, string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        if (method == AcpMethods.Initialize) return await InitializeAsync(Read<InitializeParams>(parameters), cancellationToken);
        var api = _api ?? throw new JsonRpcException(JsonRpcException.InvalidRequest, "Call initialize first.");
        return method switch
        {
            AcpMethods.NewSession => await NewSessionAsync(api, Read<NewSessionParams>(parameters), cancellationToken),
            AcpMethods.Prompt => await PromptAsync(api, peer, Read<PromptParams>(parameters), cancellationToken),
            _ => throw new JsonRpcException(JsonRpcException.MethodNotFound, $"Method '{method}' is not supported.")
        };
    }

    public async Task HandleNotificationAsync(IJsonRpcPeer peer, string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        if (method != AcpMethods.Cancel || _api is not { } api) return;
        var cancel = Read<CancelParams>(parameters);
        // Stopping the run ends the turn; the pending session/prompt then answers "cancelled".
        if (_sessions.TryGetValue(cancel.SessionId, out var session) && session.RequestCancel())
            await api.StopAsync(session.ProjectId, session.ChatId, session.ChatId, cancellationToken);
    }

    public void Dispose() => _api?.Dispose();

    private async Task<InitializeResult> InitializeAsync(InitializeParams request, CancellationToken cancellationToken)
    {
        if (_api is null)
        {
            Uri address;
            try
            {
                address = await connector.ConnectAsync(cancellationToken);
            }
            catch (HostUnavailableException error)
            {
                throw new JsonRpcException(error.Message, error);
            }

            _api = apiFactory.Create(address);
        }

        // Only version 1 exists; a client asking for another gets the one this agent speaks and
        // decides whether to go on.
        _ = request.ProtocolVersion;
        return new InitializeResult(
            AcpJson.ProtocolVersion,
            new AgentCapabilities(
                LoadSession: false,
                new PromptCapabilities(Image: true, Audio: false, EmbeddedContext: true),
                // Stdio servers every agent takes; HTTP ones are what an IDE plugin serves. SSE is
                // deprecated by MCP and not offered.
                new McpCapabilities(Http: true, Sse: false)),
            new Implementation("ai-client", Version(), "AI Client"),
            []);
    }

    private async Task<NewSessionResult> NewSessionAsync(IHostApi api, NewSessionParams request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Cwd) || !Path.IsPathFullyQualified(request.Cwd))
            throw new JsonRpcException(JsonRpcException.InvalidParams, "cwd must be an absolute path.");
        var projectId = await projects.FindOrCreateAsync(api, request.Cwd, cancellationToken);
        await mcpServers.ApplyAsync(api, projectId, request.McpServers ?? [], log, cancellationToken);
        var chat = await api.CreateChatAsync(projectId, new CreateChatRequest("New chat", AutoTitlePending: true), cancellationToken);
        var session = new AcpSession(projectId, chat.Id);
        _sessions[session.Id] = session;
        return new NewSessionResult(session.Id);
    }

    private async Task<PromptResult> PromptAsync(IHostApi api, IJsonRpcPeer peer, PromptParams request, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(request.SessionId ?? string.Empty, out var session))
            throw new JsonRpcException(JsonRpcException.ResourceNotFound, $"Session '{request.SessionId}' does not exist.");
        var content = await promptContent.BuildAsync(api, session.ProjectId, request.Prompt ?? [], cancellationToken);
        if (!session.TryBegin())
            throw new JsonRpcException(JsonRpcException.InvalidRequest, "A prompt is already running in this session.");
        try
        {
            return await new PromptTurn(api, peer, session, content, describer, log).RunAsync(cancellationToken);
        }
        catch (HostApiException error)
        {
            throw new JsonRpcException(error.Message, error);
        }
        finally
        {
            session.End();
        }
    }

    private static T Read<T>(JsonElement parameters)
    {
        try
        {
            return parameters.ValueKind == JsonValueKind.Object
                ? parameters.Deserialize<T>(AcpJson.Options) ?? throw new JsonException()
                : throw new JsonException();
        }
        catch (JsonException)
        {
            throw new JsonRpcException(JsonRpcException.InvalidParams, $"The parameters are not a valid {typeof(T).Name}.");
        }
    }

    private static string Version() =>
        typeof(AcpAgent).Assembly.GetName().Version?.ToString() ?? "0.0.0";
}
