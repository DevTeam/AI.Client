namespace AI.Acp.Agent;

using System.Collections.Concurrent;
using System.Text.Json;
using AI.Contracts.Chats;
using AI.Contracts.Projects;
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
    ISessionOptions options,
    ISkillCommands commands,
    IUserPromptForms forms,
    TextWriter log) : IJsonRpcHandler, IDisposable
{
    private readonly ConcurrentDictionary<string, AcpSession> _sessions = new(StringComparer.Ordinal);
    private IHostApi? _api;
    private Uri? _hostAddress;
    private bool _takesForms;

    public async Task<object?> HandleRequestAsync(IJsonRpcPeer peer, string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        if (method == AcpMethods.Initialize) return await InitializeAsync(Read<InitializeParams>(parameters), cancellationToken);
        var api = _api ?? throw new JsonRpcException(JsonRpcException.InvalidRequest, "Call initialize first.");
        return method switch
        {
            AcpMethods.OpenIdeWorkspace => await OpenIdeWorkspaceAsync(api, Read<OpenIdeWorkspaceParams>(parameters), cancellationToken),
            AcpMethods.NewSession => await NewSessionAsync(api, peer, Read<NewSessionParams>(parameters), cancellationToken),
            AcpMethods.LoadSession => await LoadSessionAsync(api, peer, Read<LoadSessionParams>(parameters), cancellationToken),
            AcpMethods.Prompt => await PromptAsync(api, peer, Read<PromptParams>(parameters), cancellationToken),
            AcpMethods.SetMode => await SetModeAsync(api, Read<SetModeParams>(parameters), cancellationToken),
            AcpMethods.SetConfigOption => await SetConfigOptionAsync(api, Read<SetConfigOptionParams>(parameters), cancellationToken),
            _ => throw new JsonRpcException(JsonRpcException.MethodNotFound, $"Method '{method}' is not supported.")
        };
    }

    private async Task<object> OpenIdeWorkspaceAsync(IHostApi api, OpenIdeWorkspaceParams request, CancellationToken cancellationToken)
    {
        if (_hostAddress is not { IsLoopback: true } address)
            throw new JsonRpcException(JsonRpcException.InvalidRequest, "The IDE requires a local AI Client Host.");

        try
        {
            var project = await api.OpenIdeWorkspaceAsync(new OpenIdeWorkspaceRequest(request.WorkspaceRoot),
                cancellationToken);
            await mcpServers.ApplyAsync(api, project.Id, request.McpServers ?? [], log, cancellationToken);
            return new { ProjectId = project.Id, Url = new Uri(address, $"/?project={project.Id:D}") };
        }
        catch (HostApiException error)
        {
            throw new JsonRpcException(error.Message, error);
        }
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
            _hostAddress = address;
        }

        // Only version 1 exists; a client asking for another gets the one this agent speaks and
        // decides whether to go on.
        _ = request.ProtocolVersion;
        _takesForms = request.TakesForms;
        return new InitializeResult(
            AcpJson.ProtocolVersion,
            new AgentCapabilities(
                LoadSession: true,
                new PromptCapabilities(Image: true, Audio: false, EmbeddedContext: true),
                // Stdio servers every agent takes; HTTP ones are what an IDE plugin serves. SSE is
                // deprecated by MCP and not offered.
                new McpCapabilities(Http: true, Sse: false)),
            new Implementation("ai-client", Version(), "AI Client"),
            []);
    }

    private async Task<JsonRpcReply> NewSessionAsync(IHostApi api, IJsonRpcPeer peer, NewSessionParams request, CancellationToken cancellationToken)
    {
        var projectId = await ProjectAsync(api, request.Cwd, request.McpServers, cancellationToken);
        var chat = await api.CreateChatAsync(projectId, new CreateChatRequest("New chat", AutoTitlePending: true), cancellationToken);
        var session = new AcpSession(projectId, chat.Id);
        _sessions[session.Id] = session;
        return new JsonRpcReply(new NewSessionResult(session.Id,
                await options.ModesAsync(api, projectId, chat.Id, cancellationToken),
                await options.ConfigOptionsAsync(api, projectId, chat.Id, cancellationToken),
                projectId.ToString(),
                _hostAddress?.AbsoluteUri),
            token => AnnounceCommandsAsync(api, peer, session, token));
    }

    /// <summary>The project's skills as slash commands, sent once the client knows the session.</summary>
    private async Task AnnounceCommandsAsync(IHostApi api, IJsonRpcPeer peer, AcpSession session, CancellationToken cancellationToken) =>
        await peer.NotifyAsync(AcpMethods.SessionUpdate, new SessionNotification(session.Id,
            new AvailableCommandsUpdate(await commands.ListAsync(api, session.ProjectId, cancellationToken))), cancellationToken);

    /// <summary>
    /// A session id is a chat id; the chat is looked for in the project of <c>cwd</c>, so a chat of
    /// another workspace is not found from this one. Its history is replayed before the answer.
    /// </summary>
    private async Task<JsonRpcReply> LoadSessionAsync(IHostApi api, IJsonRpcPeer peer, LoadSessionParams request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(request.SessionId, out var chatId))
            throw new JsonRpcException(JsonRpcException.ResourceNotFound, $"Session '{request.SessionId}' does not exist.");
        var projectId = await ProjectAsync(api, request.Cwd, request.McpServers, cancellationToken);
        if (await api.GetChatAsync(projectId, chatId, cancellationToken) is null)
            throw new JsonRpcException(JsonRpcException.ResourceNotFound, $"Session '{request.SessionId}' does not exist in this workspace.");
        var transcript = await api.GetTranscriptAsync(projectId, chatId, cancellationToken);
        var session = _sessions.GetOrAdd(chatId.ToString(), _ => new AcpSession(projectId, chatId));
        await new HistoryReplay(api, peer, session, describer).ReplayAsync(transcript, cancellationToken);
        return new JsonRpcReply(new LoadSessionResult(
                await options.ModesAsync(api, projectId, chatId, cancellationToken),
                await options.ConfigOptionsAsync(api, projectId, chatId, cancellationToken),
                projectId.ToString(),
                _hostAddress?.AbsoluteUri),
            token => AnnounceCommandsAsync(api, peer, session, token));
    }

    private async Task<object> SetModeAsync(IHostApi api, SetModeParams request, CancellationToken cancellationToken)
    {
        var session = Session(request.SessionId);
        await options.SetAsync(api, session.ProjectId, session.ChatId, SessionOptions.ModeOption,
            JsonSerializer.SerializeToElement(request.ModeId), cancellationToken);
        return new { };
    }

    private async Task<SetConfigOptionResult> SetConfigOptionAsync(IHostApi api, SetConfigOptionParams request, CancellationToken cancellationToken)
    {
        var session = Session(request.SessionId);
        await options.SetAsync(api, session.ProjectId, session.ChatId, request.ConfigId, request.Value, cancellationToken);
        return new SetConfigOptionResult(await options.ConfigOptionsAsync(api, session.ProjectId, session.ChatId, cancellationToken));
    }

    private async Task<Guid> ProjectAsync(IHostApi api, string? cwd, IReadOnlyList<JsonElement>? servers, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(cwd) || !Path.IsPathFullyQualified(cwd))
            throw new JsonRpcException(JsonRpcException.InvalidParams, "cwd must be an absolute path.");
        var projectId = await projects.FindOrCreateAsync(api, cwd, cancellationToken);
        await mcpServers.ApplyAsync(api, projectId, servers ?? [], log, cancellationToken);
        return projectId;
    }

    private AcpSession Session(string? sessionId) =>
        _sessions.TryGetValue(sessionId ?? string.Empty, out var session)
            ? session
            : throw new JsonRpcException(JsonRpcException.ResourceNotFound, $"Session '{sessionId}' does not exist.");

    private async Task<PromptResult> PromptAsync(IHostApi api, IJsonRpcPeer peer, PromptParams request, CancellationToken cancellationToken)
    {
        var session = Session(request.SessionId);
        var content = await promptContent.BuildAsync(api, session.ProjectId, request.Prompt ?? [], cancellationToken);
        if (!session.TryBegin())
            throw new JsonRpcException(JsonRpcException.InvalidRequest, "A prompt is already running in this session.");
        try
        {
            return await new PromptTurn(api, peer, session, content, describer, _takesForms ? forms : null, log).RunAsync(cancellationToken);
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
