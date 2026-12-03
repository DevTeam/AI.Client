namespace AI.Acp.Tests;

using System.IO.Pipelines;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AI.Acp.Host;
using AI.Contracts.Chats;
using AI.Contracts.Projects;
using AI.Contracts.Resources;
using AI.Contracts.Runs;
using AI.Contracts.Settings;
using AI.Server.Hosting;
using Shouldly;
using Xunit;

/// <summary>
/// The adapter against a real Host started in this process and a scripted model, over the same
/// line-delimited JSON-RPC an editor sends on stdin.
/// </summary>
[Trait("Category", "Integration")]
public sealed class AcpEndToEndTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ai-acp-e2e-" + Guid.NewGuid().ToString("N"));
    private FakeModel? _model;
    private IRunningServer? _server;
    private Guid _connectionId;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Workspace => Path.Combine(_root, "workspace");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Workspace);
        _model = await FakeModel.StartAsync(Token);
        _server = await ServerHost.StartAsync(new ServerOptions(Path.Combine(_root, "data"), "http://127.0.0.1:0", false,
            StopOnProcessSignals: false), Token);
        using var http = new HttpClient { BaseAddress = _server.Address };
        var connection = new ConnectionSettings(Guid.NewGuid(), "Fake", _model.Address.ToString(), "fake", true, true, false);
        _connectionId = connection.Id;
        using var response = await http.PutAsJsonAsync($"/api/settings/connections/{connection.Id}",
            new SettingsItemChange<ConnectionSettings>(connection, null), Token);
        response.EnsureSuccessStatusCode();
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null) await _server.DisposeAsync();
        if (_model is not null) await _model.DisposeAsync();
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A log file the Host just closed can stay locked for a moment on Windows.
        }
    }

    [Fact]
    public async Task OpensOneIdeProjectForTheWorkspaceAndSharesItsChatsWithAcp()
    {
        var external = Directory.CreateDirectory(Path.Combine(_root, "external")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(Workspace, "nested")).FullName;
        await using var first = await AcpClient.StartAsync(_server!.Address);
        await using var second = await AcpClient.StartAsync(_server.Address);
        await Task.WhenAll(first.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 }),
            second.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 }));
        var request = new JsonObject { ["workspaceRoot"] = Workspace, ["projectDirectories"] = new JsonArray(external, nested) };
        // An older IDE client can still send project directories; they have no effect on the grant.
        var opened = await Task.WhenAll(first.RequestAsync("_ai-client/open_workspace", request),
            second.RequestAsync("_ai-client/open_workspace", new JsonObject { ["workspaceRoot"] = Workspace }));

        var id = Guid.Parse(opened[0]["projectId"]!.GetValue<string>());
        opened[1]["projectId"]!.GetValue<string>().ShouldBe(id.ToString());
        opened[0]["url"]!.GetValue<string>().ShouldBe(new Uri(_server.Address, $"/?project={id:D}").AbsoluteUri);
        using var http = new HttpClient { BaseAddress = _server.Address };
        (await http.GetFromJsonAsync<ProjectSummary[]>("api/projects", Token)).ShouldHaveSingleItem().IsIdeWorkspace.ShouldBeTrue();
        var project = (await http.GetFromJsonAsync<ProjectDetails>($"api/projects/{id}", Token))!;
        project.IdeWorkspaceRoot.ShouldBe(Workspace);
        var grant = project.DirectoryGrants.ShouldHaveSingleItem();
        grant.CanonicalRoot.ShouldBe(Workspace);
        grant.Recursive.ShouldBeTrue();
        grant.ToolNames.ShouldBe(["delete", "edit", "read", "write"]);
        (await http.GetFromJsonAsync<ChatSummary[]>($"api/projects/{id}/chats", Token)).ShouldBeEmpty();
        var session = await first.RequestAsync("session/new", new JsonObject { ["cwd"] = Workspace });
        session["projectId"]!.GetValue<string>().ShouldBe(id.ToString());
        using var delete = await http.DeleteAsync($"api/projects/{id}?revision={project.Revision}", Token);
        delete.StatusCode.ShouldBe(System.Net.HttpStatusCode.Conflict);
        (await delete.Content.ReadFromJsonAsync<ProjectDeleteResult>(Token)).ShouldBe(ProjectDeleteResult.WorkspaceBound(project.Revision));
        (await http.GetFromJsonAsync<ChatSummary[]>($"api/projects/{id}/chats", Token))
            .ShouldHaveSingleItem().Id.ToString().ShouldBe(session["sessionId"]!.GetValue<string>());
    }

    [Fact]
    public async Task DeletesAnEmptyIdeProjectAndCreatesItAgainWhenTheWorkspaceReopens()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        var opened = await client.RequestAsync("_ai-client/open_workspace", new JsonObject { ["workspaceRoot"] = Workspace });
        var id = Guid.Parse(opened["projectId"]!.GetValue<string>());
        using var http = new HttpClient { BaseAddress = _server.Address };
        var project = await http.GetFromJsonAsync<ProjectDetails>($"api/projects/{id}", Token);

        using var delete = await http.DeleteAsync($"api/projects/{id}?revision={project!.Revision}", Token);
        delete.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
        (await http.GetFromJsonAsync<ProjectSummary[]>("api/projects", Token)).ShouldBeEmpty();
        Directory.Exists(Workspace).ShouldBeTrue();

        var reopened = await client.RequestAsync("_ai-client/open_workspace", new JsonObject { ["workspaceRoot"] = Workspace });
        reopened["projectId"]!.GetValue<string>().ShouldBe(id.ToString());
        (await http.GetFromJsonAsync<ProjectSummary[]>("api/projects", Token)).ShouldHaveSingleItem().Id.ShouldBe(id);
    }

    [Fact]
    public async Task SharesWebChatHistoryAndRestrictsFileAccessToTheWorkspace()
    {
        var external = Directory.CreateDirectory(Path.Combine(_root, "external")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(Workspace, "nested", "project")).FullName;
        var target = Path.Combine(nested, "shared.txt");
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        var workspace = await client.RequestAsync("_ai-client/open_workspace",
            new JsonObject { ["workspaceRoot"] = Workspace });
        var projectId = Guid.Parse(workspace["projectId"]!.GetValue<string>());
        var session = await client.RequestAsync("session/new", new JsonObject { ["cwd"] = Workspace });
        var sessionId = session["sessionId"]!.GetValue<string>();
        await client.RequestAsync("session/prompt", Prompt(sessionId, "Chat created through ACP"));

        using var http = new HttpClient { BaseAddress = _server.Address };
        using var host = new HostApiFactory().Create(_server.Address);
        var chat = await host.CreateChatAsync(projectId,
            new CreateChatRequest("Web chat", ApprovalMode: ToolApprovalMode.FullAccess), Token);
        var prompt = $"{FakeModel.WriteMarker}{target}";
        await host.SubmitAsync(projectId, chat.Id,
            new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), prompt), Token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await foreach (var update in host.SubscribeRunsAsync(timeout.Token))
        {
            var completed = update.Runs.FirstOrDefault(run => run.ChatId == chat.Id
                && run.Status is ChatRunStatus.Completed or ChatRunStatus.Failed or ChatRunStatus.Interrupted);
            if (completed is null) continue;
            completed.Status.ShouldBe(ChatRunStatus.Completed, completed.Error);
            break;
        }

        var chats = await http.GetFromJsonAsync<ChatSummary[]>($"api/projects/{projectId}/chats", Token);
        chats.ShouldNotBeNull().Select(item => item.Id).Order().ShouldBe(new[] { Guid.Parse(sessionId), chat.Id }.Order());
        (await host.GetTranscriptAsync(projectId, Guid.Parse(sessionId), Token)).Messages
            .ShouldContain(message => message.Content == "Chat created through ACP");
        await client.RequestAsync("session/load", new JsonObject { ["sessionId"] = chat.Id.ToString(), ["cwd"] = Workspace });
        client.Updates(chat.Id.ToString()).ShouldContain(update => update["sessionUpdate"]!.GetValue<string>() == "user_message_chunk"
            && update["content"]!["text"]!.GetValue<string>() == prompt);

        (await File.ReadAllTextAsync(target, Token)).ShouldBe(FakeModel.WrittenText);
        var previewUrl = $"api/projects/{projectId}/resources/preview-text?path={Uri.EscapeDataString(target)}";
        (await http.GetFromJsonAsync<FilePreviewText>(previewUrl, Token)).ShouldNotBeNull().Text.ShouldBe(FakeModel.WrittenText);

        var externalFile = Path.Combine(external, "outside.txt");
        await File.WriteAllTextAsync(externalFile, "Existing file outside the workspace", Token);
        using var denied = await http.GetAsync(
            $"api/projects/{projectId}/resources/preview-text?path={Uri.EscapeDataString(externalFile)}", Token);
        denied.StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);

        client.PermissionAnswer = "allow";
        var deniedPath = Path.Combine(external, "denied.txt");
        await client.RequestAsync("session/prompt", Prompt(sessionId, $"{FakeModel.WriteMarker}{deniedPath}"));
        var failedWrite = client.Updates(sessionId).Any(update => update["toolCallId"]?.GetValue<string>() == "call_write"
            && update["status"]?.GetValue<string>() == "failed");
        failedWrite.ShouldBeTrue();
        File.Exists(deniedPath).ShouldBeFalse();
    }

    [Fact]
    public async Task AdoptsAnExistingWorkspaceAndRemovesOnlyLegacyAutomaticGrants()
    {
        using var http = new HttpClient { BaseAddress = _server!.Address };
        using var created = await http.PostAsJsonAsync("api/projects", new CreateProjectRequest("Existing workspace", ""), Token);
        created.EnsureSuccessStatusCode();
        var existing = (await created.Content.ReadFromJsonAsync<ProjectDetails>(Token))!;
        var manual = Directory.CreateDirectory(Path.Combine(_root, "manual")).FullName;
        var external = Directory.CreateDirectory(Path.Combine(_root, "external")).FullName;
        var manualGrant = new DirectoryGrantSettings(Guid.NewGuid(), "Personal", manual, true, ["read"]);
        var rootGrant = new DirectoryGrantSettings(Guid.NewGuid(), "Workspace", Workspace, false, ["read"]);
        // Earlier versions derived a stable grant id for each automatically granted directory.
        var key = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? external.ToUpperInvariant() : external;
        var legacyId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"ide-workspace-grant:{existing.Id:N}\n{key}")).AsSpan(0, 16));
        var legacyGrant = new DirectoryGrantSettings(legacyId, "External", external, true, ["delete", "edit", "read", "write"]);
        using var updated = await http.PutAsJsonAsync($"api/projects/{existing.Id}/security",
            new UpdateProjectSecurityRequest(existing.Revision, [rootGrant, legacyGrant, manualGrant], [], []), Token);
        updated.EnsureSuccessStatusCode();

        await using var client = await AcpClient.StartAsync(_server.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        var opened = await client.RequestAsync("_ai-client/open_workspace", new JsonObject { ["workspaceRoot"] = Workspace });
        opened["projectId"]!.GetValue<string>().ShouldBe(existing.Id.ToString());
        var project = (await http.GetFromJsonAsync<ProjectDetails>($"api/projects/{existing.Id}", Token))!;
        project.DirectoryGrants.Count.ShouldBe(2);
        var workspaceGrant = project.DirectoryGrants.Single(grant => grant.Id == rootGrant.Id);
        workspaceGrant.Recursive.ShouldBeTrue();
        workspaceGrant.ToolNames.ShouldContain("write");
        project.DirectoryGrants.Single(grant => grant.Id == manualGrant.Id).ToolNames.ShouldBe(["read"]);
    }

    [Fact]
    public async Task RejectsAutomaticWorkspaceGrantsFromABrowser()
    {
        using var http = new HttpClient { BaseAddress = _server!.Address };
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/projects/ide-workspace")
        {
            Content = JsonContent.Create(new OpenIdeWorkspaceRequest(Workspace))
        };
        request.Headers.Referrer = _server.Address;
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        using var response = await http.SendAsync(request, Token);
        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
        (await http.GetFromJsonAsync<ProjectSummary[]>("api/projects", Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnswersAPromptInAProjectForTheWorkingDirectory()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);

        var initialized = await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        initialized["protocolVersion"]!.GetValue<int>().ShouldBe(1);
        initialized["agentInfo"]!["name"]!.GetValue<string>().ShouldBe("ai-client");
        var sessionId = (await client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() }))["sessionId"]!.GetValue<string>();

        var result = await client.RequestAsync("session/prompt", Prompt(sessionId, "Say hello"));
        result["stopReason"]!.GetValue<string>().ShouldBe("end_turn");
        client.AnswerText(sessionId).ShouldBe(FakeModel.Answer);
        using var http = new HttpClient { BaseAddress = _server.Address };
        var projects = await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token);
        var project = await http.GetFromJsonAsync<ProjectDetails>($"/api/projects/{projects.ShouldHaveSingleItem().Id}", Token);
        project.ShouldNotBeNull().DirectoryGrants.ShouldHaveSingleItem().Recursive.ShouldBeTrue();

        // A second session in the same directory reuses the project.
        await client.RequestAsync("session/new", new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() });
        (await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task TellsTheClientWhereItsChatCanBeOpenedInFull()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });

        var session = await client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() });

        // The additions a client uses for "Open in AI Client": the project the working directory became and
        // the Host's own address, which an editor cannot work out for itself. Both are extra fields, so an
        // ACP client that knows nothing of them still reads the answer.
        var sessionId = session["sessionId"]!.GetValue<string>();
        using var http = new HttpClient { BaseAddress = _server.Address };
        var project = (await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token)).ShouldHaveSingleItem();
        session["projectId"]!.GetValue<string>().ShouldBe(project.Id.ToString());
        session["hostAddress"]!.GetValue<string>().ShouldBe(_server.Address.AbsoluteUri);

        // A session id is the chat id, so the page the address points at opens this very chat.
        Guid.TryParse(sessionId, out var chatId).ShouldBeTrue(sessionId);
        (await http.GetFromJsonAsync<ChatDetails>($"/api/projects/{project.Id}/chats/{chatId}", Token)).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("allow", true)]
    [InlineData("deny", false)]
    public async Task ShowsAToolCallAndRunsItOnlyWhenTheClientAllowsIt(string answer, bool allowed)
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        client.PermissionAnswer = answer;
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        var sessionId = (await client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() }))["sessionId"]!.GetValue<string>();
        using var http = new HttpClient { BaseAddress = _server.Address };
        var project = (await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token)).ShouldHaveSingleItem();
        // Ask mode puts every call before the person, here the client.
        using (var mode = await http.PutAsJsonAsync($"/api/projects/{project.Id}/chats/{sessionId}/approval-mode",
                   new AI.Contracts.Chats.UpdateChatApprovalModeRequest(AI.Contracts.Chats.ToolApprovalMode.Ask), Token))
            mode.EnsureSuccessStatusCode();
        var target = Path.Combine(Workspace, "note.txt");

        var result = await client.RequestAsync("session/prompt", Prompt(sessionId, $"Please {FakeModel.WriteMarker}{target}"));

        result["stopReason"]!.GetValue<string>().ShouldBe("end_turn");
        var request = client.PermissionRequests.ShouldHaveSingleItem();
        request["toolCall"]!["kind"]!.GetValue<string>().ShouldBe("edit");
        request["options"]!.AsArray().Select(option => option!["kind"]!.GetValue<string>()).ShouldContain("allow_once");
        var updates = client.Updates(sessionId);
        updates.ShouldContain(update => update["sessionUpdate"]!.GetValue<string>() == "tool_call"
                                        && update["toolCallId"]!.GetValue<string>() == "call_write"
                                        && update["kind"]!.GetValue<string>() == "edit");
        var call = updates.Where(update => update["toolCallId"]?.GetValue<string>() == "call_write").ToArray();
        call.Last(update => update["status"] is not null)["status"]!.GetValue<string>().ShouldBe(allowed ? "completed" : "failed");
        File.Exists(target).ShouldBe(allowed);
        if (allowed)
        {
            (await File.ReadAllTextAsync(target, Token)).ShouldBe(FakeModel.WrittenText);
            // The turn's diff of the file arrives on the call that wrote it.
            string.Concat(call.Last(update => update["content"] is not null)["content"]!.AsArray()
                    .Select(block => block!["content"]!["text"]!.GetValue<string>()))
                .ShouldContain("+" + FakeModel.WrittenText);
        }

        client.AnswerText(sessionId).ShouldBe(FakeModel.Answer);
    }

    [Fact]
    public async Task OffersTheClientsMcpServerOnlyInTheProjectOfItsSession()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        client.PermissionAnswer = "allow";
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        // The built-in server's executable stands in for an IDE's stdio MCP server.
        var builtIn = Path.Combine(AppContext.BaseDirectory, "mcp", "AI.Mcp.BuiltIn" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        JsonArray Servers() => new(new JsonObject { ["name"] = "edt", ["command"] = builtIn, ["args"] = new JsonArray(), ["env"] = new JsonArray() });
        var sessionId = (await client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = Servers() }))["sessionId"]!.GetValue<string>();

        using var http = new HttpClient { BaseAddress = _server.Address };
        var server = (await http.GetFromJsonAsync<GlobalSettings>("/api/settings", Token))!.McpServers.Where(item => item.ProjectOnly).ShouldHaveSingleItem();

        // The model finds the server's tool through tool_search, as for any tool not in its list.
        var result = await client.RequestAsync("session/prompt",
            Prompt(sessionId, $"Please {FakeModel.CallMarker}{server.Id}/list_allowed_directories"));

        result["stopReason"]!.GetValue<string>().ShouldBe("end_turn");
        var call = client.Updates(sessionId).Where(update => update["toolCallId"]?.GetValue<string>() == "call_scripted").ToArray();
        call.ShouldNotBeEmpty();
        call.Last(update => update["status"] is not null)["status"]!.GetValue<string>().ShouldBe("completed");
        server.Name.ShouldStartWith("edt");
        server.Transport.ShouldBe("Stdio");
        server.ProjectOnly.ShouldBeTrue();
        var project = (await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token)).ShouldHaveSingleItem();
        (await http.GetFromJsonAsync<ProjectDetails>($"/api/projects/{project.Id}", Token))!.McpServers
            .ShouldHaveSingleItem().ShouldSatisfyAllConditions(binding => binding.Id.ShouldBe(server.Id), binding => binding.Enabled.ShouldBeTrue());

        // The same server passed again is the same server.
        await client.RequestAsync("session/new", new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = Servers() });
        (await http.GetFromJsonAsync<GlobalSettings>("/api/settings", Token))!.McpServers.Where(item => item.ProjectOnly).ShouldHaveSingleItem().Id.ShouldBe(server.Id);
        (await http.GetFromJsonAsync<ProjectDetails>($"/api/projects/{project.Id}", Token))!.McpServers.ShouldHaveSingleItem();

        // Another project does not offer it.
        var elsewhere = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        var otherSession = (await client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = elsewhere, ["mcpServers"] = new JsonArray() }))["sessionId"]!.GetValue<string>();
        (await client.RequestAsync("session/prompt",
                Prompt(otherSession, $"Please {FakeModel.CallMarker}{server.Id}/list_allowed_directories")))["stopReason"]!
            .GetValue<string>().ShouldBe("end_turn");
        // The search there finds nothing on that server, so nothing is called.
        var otherCalls = client.Updates(otherSession).Select(update => update["toolCallId"]?.GetValue<string>()).ToArray();
        otherCalls.ShouldContain("call_search");
        otherCalls.ShouldNotContain("call_scripted");
    }

    [Theory]
    [InlineData("/mcp", true)]
    [InlineData("/mcp-redirect", false)]
    public async Task UsesTheClientsMcpHttpHeadersOnlyAtTheConfiguredEndpoint(string path, bool succeeds)
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        await client.RequestAsync("session/new", new JsonObject
        {
            ["cwd"] = Workspace,
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["type"] = "http", ["name"] = "header-test", ["url"] = new Uri(_model!.Address, path).AbsoluteUri,
                ["headers"] = new JsonArray(
                    new JsonObject { ["name"] = "X-Api-Key", ["value"] = "editor-key" },
                    new JsonObject { ["name"] = "Authorization", ["value"] = "Basic editor-auth" })
            })
        });

        using var http = new HttpClient { BaseAddress = _server.Address };
        var settingsJson = await http.GetStringAsync("/api/settings", Token);
        settingsJson.ShouldNotContain("editor-key");
        settingsJson.ShouldNotContain("editor-auth");
        var settings = JsonSerializer.Deserialize<GlobalSettings>(settingsJson, JsonSerializerOptions.Web).ShouldNotBeNull();
        var server = settings.McpServers.Where(item => item.ProjectOnly).ShouldHaveSingleItem();
        using var response = await http.PostAsJsonAsync("/api/mcp/tools/discover", new DiscoverMcpToolsRequest(server), Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        response.IsSuccessStatusCode.ShouldBe(succeeds, body);
        body.ShouldContain(succeeds ? "header_check" : "307");
    }

    [Fact]
    public async Task SendsASelectionAndAnImageAsAttachments()
    {
        var file = Path.Combine(Workspace, "module.bsl");
        await File.WriteAllTextAsync(file, "first\nsecond\nthird\n", Token);
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        var sessionId = (await client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() }))["sessionId"]!.GetValue<string>();
        // A 1x1 PNG.
        const string pixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
        var prompt = new JsonArray(
            new JsonObject { ["type"] = "text", ["text"] = "Explain the selection" },
            new JsonObject
            {
                ["type"] = "resource",
                ["resource"] = new JsonObject { ["uri"] = new Uri(file).AbsoluteUri, ["text"] = "unsaved selection" }
            },
            new JsonObject { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = pixel });

        var result = await client.RequestAsync("session/prompt", new JsonObject { ["sessionId"] = sessionId, ["prompt"] = prompt });

        result["stopReason"]!.GetValue<string>().ShouldBe("end_turn");
        using var http = new HttpClient { BaseAddress = _server.Address };
        var project = (await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token)).ShouldHaveSingleItem();
        var chat = await http.GetFromJsonAsync<AI.Contracts.Chats.ChatDetails>($"/api/projects/{project.Id}/chats/{sessionId}/transcript", Token);
        var message = chat.ShouldNotBeNull().Messages.First(item => item.Role == "User");
        message.Content.ShouldBe("Explain the selection");
        var resources = message.Resources.ShouldNotBeNull();
        var selection = resources.Single(item => item.Name == "module.bsl");
        selection.Source.ShouldBe(ChatResourceSource.Upload);
        var asset = await http.GetFromJsonAsync<ResourceAssetText>(
            $"/api/projects/{project.Id}/assets/{selection.AssetId.ShouldNotBeNull()}/text", Token);
        asset.ShouldNotBeNull().Text.ShouldBe("unsaved selection");
        resources.ShouldContain(item => item.Kind == AI.Contracts.Resources.ChatResourceKind.Image && item.AssetId != null);
    }

    [Fact]
    public async Task OffersAndChangesTheApprovalMode()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });

        var created = await client.RequestAsync("session/new", new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() });

        var sessionId = created["sessionId"]!.GetValue<string>();
        created["modes"]!["currentModeId"]!.GetValue<string>().ShouldBe("auto");
        created["modes"]!["availableModes"]!.AsArray().Select(mode => mode!["id"]!.GetValue<string>())
            .ShouldBe(["ask", "auto", "full-access"]);
        var option = created["configOptions"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == "mode")!;
        option["category"]!.GetValue<string>().ShouldBe("mode");
        option["type"]!.GetValue<string>().ShouldBe("select");

        var changed = await client.RequestAsync("session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "mode", ["value"] = "ask" });
        changed["configOptions"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == "mode")!["currentValue"]!
            .GetValue<string>().ShouldBe("ask");
        await client.RequestAsync("session/set_mode", new JsonObject { ["sessionId"] = sessionId, ["modeId"] = "full-access" });

        using var http = new HttpClient { BaseAddress = _server.Address };
        var project = (await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token)).ShouldHaveSingleItem();
        (await http.GetFromJsonAsync<AI.Contracts.Chats.ChatDetails>($"/api/projects/{project.Id}/chats/{sessionId}", Token))!
            .ApprovalMode.ShouldBe(AI.Contracts.Chats.ToolApprovalMode.FullAccess);
        (await Should.ThrowAsync<AcpClient.ErrorException>(() => client.RequestAsync("session/set_mode",
            new JsonObject { ["sessionId"] = sessionId, ["modeId"] = "reckless" }))).Code.ShouldBe(-32602);
    }

    [Fact]
    public async Task OffersAndChangesTheModelAndReasoning()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        var created = await client.RequestAsync("session/new", new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        JsonNode Option(JsonNode options, string id) => options.AsArray().Single(item => item!["id"]!.GetValue<string>() == id)!;

        var model = Option(created["configOptions"]!, "model");
        model["category"]!.GetValue<string>().ShouldBe("model");
        model["currentValue"]!.GetValue<string>().ShouldBe("default");
        model["options"]!.AsArray().Select(item => item!["value"]!.GetValue<string>()).ShouldBe(["default", _connectionId.ToString()]);
        Option(created["configOptions"]!, "reasoning")["category"]!.GetValue<string>().ShouldBe("thought_level");

        await client.RequestAsync("session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "model", ["value"] = _connectionId.ToString() });
        var changed = await client.RequestAsync("session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "reasoning", ["value"] = "high" });

        Option(changed["configOptions"]!, "model")["currentValue"]!.GetValue<string>().ShouldBe(_connectionId.ToString());
        Option(changed["configOptions"]!, "reasoning")["currentValue"]!.GetValue<string>().ShouldBe("high");
        using var http = new HttpClient { BaseAddress = _server.Address };
        var project = (await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token)).ShouldHaveSingleItem();
        var chat = (await http.GetFromJsonAsync<AI.Contracts.Chats.ChatDetails>($"/api/projects/{project.Id}/chats/{sessionId}", Token))!;
        chat.ConnectionId.ShouldBe(_connectionId);
        chat.ReasoningEffort.ShouldBe("high");
        (await Should.ThrowAsync<AcpClient.ErrorException>(() => client.RequestAsync("session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "model", ["value"] = Guid.NewGuid().ToString() }))).Code.ShouldBe(-32602);
    }

    [Fact]
    public async Task LoadsASessionByReplayingItsConversation()
    {
        string sessionId;
        await using (var first = await AcpClient.StartAsync(_server!.Address))
        {
            await first.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
            sessionId = (await first.RequestAsync("session/new",
                new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() }))["sessionId"]!.GetValue<string>();
            await first.RequestAsync("session/prompt", Prompt(sessionId, "Say hello"));
        }

        await using var client = await AcpClient.StartAsync(_server.Address);
        var initialized = await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        initialized["agentCapabilities"]!["loadSession"]!.GetValue<bool>().ShouldBeTrue();

        var loaded = await client.RequestAsync("session/load",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() });

        loaded["modes"].ShouldNotBeNull();
        var replay = client.Updates(sessionId);
        replay.Select(update => update["sessionUpdate"]!.GetValue<string>()).ShouldBe(["user_message_chunk", "agent_message_chunk"]);
        replay[0]["content"]!["text"]!.GetValue<string>().ShouldBe("Say hello");
        replay[1]["content"]!["text"]!.GetValue<string>().ShouldBe(FakeModel.Answer);
        // The loaded session takes prompts as if it had never been closed.
        (await client.RequestAsync("session/prompt", Prompt(sessionId, "Again")))["stopReason"]!.GetValue<string>().ShouldBe("end_turn");
        (await Should.ThrowAsync<AcpClient.ErrorException>(() => client.RequestAsync("session/load",
            new JsonObject { ["sessionId"] = Guid.NewGuid().ToString(), ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() })))
            .Code.ShouldBe(-32002);
    }

    [Fact]
    public async Task OffersSkillsAsCommandsAndRunsOne()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        var sessionId = (await client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() }))["sessionId"]!.GetValue<string>();
        using var http = new HttpClient { BaseAddress = _server.Address };
        var project = (await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token)).ShouldHaveSingleItem();
        var skill = (await http.GetFromJsonAsync<AI.Contracts.Skills.SkillDefinition[]>($"/api/skills?projectId={project.Id}", Token))!
            .First(item => item is { Enabled: true, Kind: AI.Contracts.Skills.SkillKinds.Playbook });

        await client.WaitForUpdateAsync(sessionId, "available_commands_update");
        client.Updates(sessionId).First(update => update["sessionUpdate"]!.GetValue<string>() == "available_commands_update")
            ["availableCommands"]!.AsArray().Select(command => command!["name"]!.GetValue<string>()).ShouldContain(skill.Id);

        (await client.RequestAsync("session/prompt", Prompt(sessionId, $"/{skill.Id} the parser")))["stopReason"]!
            .GetValue<string>().ShouldBe("end_turn");
        var chat = await http.GetFromJsonAsync<AI.Contracts.Chats.ChatDetails>($"/api/projects/{project.Id}/chats/{sessionId}/transcript", Token);
        var message = chat.ShouldNotBeNull().Messages.First(item => item.Role == "User");
        message.Content.ShouldBe("the parser");
        message.Resources.ShouldNotBeNull().ShouldContain(item => item.Kind == AI.Contracts.Resources.ChatResourceKind.Skill && item.Path == skill.Id);
    }

    [Fact]
    public async Task AsksTheModelsQuestionThroughAFormElicitation()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        client.PermissionAnswer = "allow";
        client.ElicitationAnswer = new JsonObject { ["action"] = "accept", ["content"] = new JsonObject { ["q1"] = "Blue" } };
        await client.RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = 1,
            ["clientCapabilities"] = new JsonObject { ["elicitation"] = new JsonObject { ["form"] = new JsonObject() } }
        });
        var sessionId = (await client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() }))["sessionId"]!.GetValue<string>();

        var result = await client.RequestAsync("session/prompt", Prompt(sessionId, $"Please {FakeModel.AskMarker}"));

        result["stopReason"]!.GetValue<string>().ShouldBe("end_turn");
        var form = client.Elicitations.ShouldHaveSingleItem();
        form["mode"]!.GetValue<string>().ShouldBe("form");
        form["requestedSchema"]!["properties"]!["q1"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["Red", "Blue"]);
        using var http = new HttpClient { BaseAddress = _server.Address };
        var project = (await http.GetFromJsonAsync<ProjectSummary[]>("/api/projects", Token)).ShouldHaveSingleItem();
        var chat = await http.GetFromJsonAsync<AI.Contracts.Chats.ChatDetails>($"/api/projects/{project.Id}/chats/{sessionId}/transcript", Token);
        var answer = chat.ShouldNotBeNull().Messages.Select(message => message.UserAnswer).OfType<AI.Contracts.Tools.AskUserAnswer>().ShouldHaveSingleItem();
        JsonSerializer.Serialize(answer).ShouldContain("Blue");
    }

    [Fact]
    public async Task CancelEndsTheTurnAsCancelled()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });
        var sessionId = (await client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = Workspace, ["mcpServers"] = new JsonArray() }))["sessionId"]!.GetValue<string>();

        var prompt = client.RequestAsync("session/prompt", Prompt(sessionId, $"Answer {FakeModel.SlowWord}"));
        await client.WaitForTextAsync(sessionId, FakeModel.FirstSlowPiece);
        await client.NotifyAsync("session/cancel", new JsonObject { ["sessionId"] = sessionId });

        (await prompt)["stopReason"]!.GetValue<string>().ShouldBe("cancelled");
    }

    [Fact]
    public async Task RefusesAnUnknownSessionAndARelativeDirectory()
    {
        await using var client = await AcpClient.StartAsync(_server!.Address);
        await client.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = 1 });

        (await Should.ThrowAsync<AcpClient.ErrorException>(() => client.RequestAsync("session/prompt", Prompt("missing", "Hi"))))
            .Code.ShouldBe(-32002);
        (await Should.ThrowAsync<AcpClient.ErrorException>(() => client.RequestAsync("session/new",
            new JsonObject { ["cwd"] = "relative", ["mcpServers"] = new JsonArray() }))).Code.ShouldBe(-32602);
    }

    private static JsonObject Prompt(string sessionId, string text) => new()
    {
        ["sessionId"] = sessionId,
        ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text })
    };

    /// <summary>An editor's side of the connection, talking to the adapter through in-memory pipes.</summary>
    private sealed class AcpClient : IAsyncDisposable
    {
        private readonly Pipe _toAgent = new();
        private readonly Pipe _fromAgent = new();
        private readonly StreamWriter _writer;
        private readonly Task _agent;
        private readonly Task _reading;
        private readonly Dictionary<int, TaskCompletionSource<JsonNode>> _pending = [];
        private readonly List<JsonNode> _updates = [];
        private readonly List<JsonNode> _permissionRequests = [];
        private readonly List<JsonNode> _elicitations = [];
        private readonly Lock _sync = new();
        private int _nextId;

        private AcpClient(Uri host)
        {
            _writer = new StreamWriter(_toAgent.Writer.AsStream(), new UTF8Encoding(false)) { AutoFlush = true };
            _agent = new AcpComposition().Server.RunAsync(new FixedConnector(host), _toAgent.Reader.AsStream(),
                _fromAgent.Writer.AsStream(), TextWriter.Null, CancellationToken.None);
            _reading = ReadAsync();
        }

        public static Task<AcpClient> StartAsync(Uri host) => Task.FromResult(new AcpClient(host));

        /// <summary>The result this client answers an elicitation with; null declines it.</summary>
        public JsonObject? ElicitationAnswer { get; set; }

        public IReadOnlyList<JsonNode> Elicitations
        {
            get
            {
                lock (_sync) return [.. _elicitations];
            }
        }

        /// <summary>The option this client picks when asked for permission; null cancels the request.</summary>
        public string? PermissionAnswer { get; set; }

        public IReadOnlyList<JsonNode> PermissionRequests
        {
            get
            {
                lock (_sync) return [.. _permissionRequests];
            }
        }

        public IReadOnlyList<JsonNode> Updates(string sessionId)
        {
            lock (_sync)
            {
                return [.. _updates.Where(update => update["sessionId"]!.GetValue<string>() == sessionId)
                    .Select(update => update["update"]!)];
            }
        }

        public async Task<JsonNode> RequestAsync(string method, JsonObject parameters)
        {
            var answer = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
            int id;
            lock (_sync)
            {
                id = ++_nextId;
                _pending[id] = answer;
            }

            await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
            var message = await answer.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
            if (message["error"] is { } error)
                throw new ErrorException(error["code"]!.GetValue<int>(), error["message"]!.GetValue<string>());
            return message["result"]!;
        }

        public Task NotifyAsync(string method, JsonObject parameters) =>
            SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

        public string AnswerText(string sessionId)
        {
            lock (_sync)
            {
                return string.Concat(_updates
                    .Where(update => update["sessionId"]!.GetValue<string>() == sessionId
                                     && update["update"]!["sessionUpdate"]!.GetValue<string>() == "agent_message_chunk")
                    .Select(update => update["update"]!["content"]!["text"]!.GetValue<string>()));
            }
        }

        public async Task WaitForUpdateAsync(string sessionId, string kind)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            while (!Updates(sessionId).Any(update => update["sessionUpdate"]!.GetValue<string>() == kind))
                await Task.Delay(50, timeout.Token);
        }

        public async Task WaitForTextAsync(string sessionId, string text)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            while (!AnswerText(sessionId).Contains(text, StringComparison.Ordinal))
                await Task.Delay(50, timeout.Token);
        }

        public async ValueTask DisposeAsync()
        {
            await _toAgent.Writer.CompleteAsync();
            await _agent.WaitAsync(TimeSpan.FromSeconds(30), Token);
            await _fromAgent.Writer.CompleteAsync();
            await _reading.WaitAsync(TimeSpan.FromSeconds(30), Token);
            await _writer.DisposeAsync();
        }

        private async Task SendAsync(JsonObject message) =>
            await _writer.WriteAsync(message.ToJsonString() + "\n");

        private async Task ReadAsync()
        {
            using var reader = new StreamReader(_fromAgent.Reader.AsStream(), Encoding.UTF8);
            while (await reader.ReadLineAsync() is { } line)
            {
                var message = JsonNode.Parse(line)!;
                if (message["method"]?.GetValue<string>() == "elicitation/create")
                {
                    lock (_sync) _elicitations.Add(message["params"]!.DeepClone());
                    await SendAsync(new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = message["id"]!.DeepClone(),
                        ["result"] = ElicitationAnswer?.DeepClone() ?? new JsonObject { ["action"] = "decline" }
                    });
                    continue;
                }

                if (message["method"]?.GetValue<string>() == "session/request_permission")
                {
                    lock (_sync) _permissionRequests.Add(message["params"]!.DeepClone());
                    var outcome = PermissionAnswer is { } option
                        ? new JsonObject { ["outcome"] = "selected", ["optionId"] = option }
                        : new JsonObject { ["outcome"] = "cancelled" };
                    await SendAsync(new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = message["id"]!.DeepClone(),
                        ["result"] = new JsonObject { ["outcome"] = outcome }
                    });
                    continue;
                }

                lock (_sync)
                {
                    if (message["method"]?.GetValue<string>() == "session/update")
                        _updates.Add(message["params"]!);
                    else if (message["id"] is { } id && id.GetValueKind() == JsonValueKind.Number
                             && _pending.Remove(id.GetValue<int>(), out var answer))
                        answer.SetResult(message);
                }
            }
        }

        public sealed class ErrorException(int code, string message) : Exception(message)
        {
            public int Code { get; } = code;
        }
    }

    private sealed class FixedConnector(Uri address) : IHostConnector
    {
        public Task<Uri> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(address);
    }
}
