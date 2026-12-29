namespace AI.Server.Tests.Hosting;

using AI.Application.Projects;
using AI.FileSystem;
using AI.Contracts.Chats;
using AI.Contracts.Runs;
using AI.Contracts.Schedules;
using AI.Contracts.Settings;
using AI.Domain.Chats;
using AI.Domain.Projects;
using AI.Domain.Runs;
using AI.Infrastructure.Storage;
using AI.Server.Hosting;
using Moq;
using Shouldly;
using System.Net.Http.Json;
using Xunit;

[Trait("Category", "Integration")]
public sealed class ServerStartupTests
{
    [Fact]
    public async Task ChatListMarksAConversationWithASchedule()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Path.Combine(AppContext.BaseDirectory, "startup-schedule-list-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = await ServerHost.StartAsync(new ServerOptions(directory, "http://127.0.0.1:0", false,
                StopOnProcessSignals: false), token);
            using var http = new HttpClient { BaseAddress = server.Address };
            var projectResponse = await http.PostAsJsonAsync("/api/projects",
                new AI.Contracts.Projects.CreateProjectRequest("Project", ""), token);
            projectResponse.EnsureSuccessStatusCode();
            var project = (await projectResponse.Content.ReadFromJsonAsync<AI.Contracts.Projects.ProjectDetails>(token))!;
            var chatResponse = await http.PostAsJsonAsync($"/api/projects/{project.Id}/chats",
                new CreateChatRequest("Chat"), token);
            chatResponse.EnsureSuccessStatusCode();
            var chat = (await chatResponse.Content.ReadFromJsonAsync<ChatDetails>(token))!;
            var day = DateTimeOffset.UtcNow.AddDays(2).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var request = new SetChatScheduleRequest(new ChatScheduleSettings("Check the build",
                new ScheduleRecurrence(ScheduleFrequency.Once, day, "09:00"), "UTC"));

            using var scheduleResponse = await http.PutAsJsonAsync(
                $"/api/projects/{project.Id}/chats/{chat.Id}/branches/{chat.Id}/schedule", request, token);
            scheduleResponse.EnsureSuccessStatusCode();
            var listed = await http.GetFromJsonAsync<ChatSummary[]>($"/api/projects/{project.Id}/chats", token);

            var summary = listed.ShouldNotBeNull().ShouldHaveSingleItem();
            summary.Kind.ShouldBe("conversation");
            summary.HasSchedule.ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SubmitsAndReplacesABranchWithTheProductionComposition()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Path.Combine(AppContext.BaseDirectory, "startup-submit-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = await ServerHost.StartAsync(new ServerOptions(directory, "http://127.0.0.1:0", false,
                StopOnProcessSignals: false), token);
            using var http = new HttpClient { BaseAddress = server.Address };
            using var projectResponse = await http.PostAsJsonAsync("/api/projects",
                new AI.Contracts.Projects.CreateProjectRequest("Project", ""), token);
            projectResponse.EnsureSuccessStatusCode();
            var project = await projectResponse.Content.ReadFromJsonAsync<AI.Contracts.Projects.ProjectDetails>(token);
            project.ShouldNotBeNull();
            using var chatResponse = await http.PostAsJsonAsync($"/api/projects/{project.Id}/chats",
                new CreateChatRequest("Chat"), token);
            chatResponse.EnsureSuccessStatusCode();
            var chat = await chatResponse.Content.ReadFromJsonAsync<ChatDetails>(token);
            chat.ShouldNotBeNull();
            var sourceId = Guid.NewGuid();
            using var appendResponse = await http.PostAsJsonAsync($"/api/projects/{project.Id}/chats/{chat.Id}/messages",
                new AppendChatMessageRequest(sourceId, null, "User", "First", chat.Revision), token);
            appendResponse.EnsureSuccessStatusCode();
            using var submitResponse = await http.PostAsJsonAsync($"/api/projects/{project.Id}/chats/{chat.Id}/submit",
                new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Queued", ChatSubmitMode.Queue, chat.Id), token);
            submitResponse.EnsureSuccessStatusCode();
            using var replaceResponse = await http.PostAsJsonAsync($"/api/projects/{project.Id}/chats/{chat.Id}/submit",
                new SubmitChatMessageRequest(Guid.NewGuid(), Guid.NewGuid(), "Replacement", ChatSubmitMode.Replace,
                    chat.Id, ReplaceSourceId: sourceId), token);
            replaceResponse.EnsureSuccessStatusCode();
            ChatRunSnapshot? run = null;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var runs = await http.GetFromJsonAsync<ChatRunSnapshot[]>("/api/runs", token);
                run = runs?.SingleOrDefault(item => item.ChatId == chat.Id);
                if (run?.Status == ChatRunStatus.Failed) break;
                await Task.Delay(50, token);
            }
            run.ShouldNotBeNull().Status.ShouldBe(ChatRunStatus.Failed);
            run.Error.ShouldBe("Choose an enabled connection for this chat.");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PublishesTheBoundAddressWhileRunning()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Path.Combine(AppContext.BaseDirectory, "startup-address-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, AI.Contracts.HostProtocol.AddressFileName);
        var options = new ServerOptions(directory, "http://127.0.0.1:0", false, StopOnProcessSignals: false);
        try
        {
            var server = await ServerHost.StartAsync(options, token);
            try
            {
                await Should.ThrowAsync<DataDirectoryInUseException>(async () =>
                {
                    await using var duplicate = await ServerHost.StartAsync(options, token);
                });
                var published = System.Text.Json.JsonSerializer.Deserialize<AI.Contracts.PublishedHost>(
                    await File.ReadAllTextAsync(path, token),
                    System.Text.Json.JsonSerializerOptions.Web);

                published.ShouldNotBeNull().Address.ShouldBe(server.Address);
                published.BuildId.ShouldBe(new HostDescriptor().BuildId);
                server.Address.Port.ShouldNotBe(0);
                using var http = new HttpClient { BaseAddress = published.Address };
                using var health = await http.GetAsync("/api/health", token);
                health.EnsureSuccessStatusCode();
                var reported = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(
                    await health.Content.ReadAsStringAsync(token), System.Text.Json.JsonSerializerOptions.Web);
                reported.GetProperty("buildId").GetString().ShouldBe(published.BuildId);
            }
            finally
            {
                await server.DisposeAsync();
            }

            File.Exists(path).ShouldBeFalse();
            await using var restarted = await ServerHost.StartAsync(options, token);
            File.Exists(path).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesToStopTheHostForAForeignOrigin()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Path.Combine(AppContext.BaseDirectory, "startup-stop-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = await ServerHost.StartAsync(new ServerOptions(directory, "http://127.0.0.1:0", false,
                StopOnProcessSignals: false), token);
            using var http = new HttpClient { BaseAddress = server.Address };
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/host/stop");
            request.Headers.Add("Origin", "https://untrusted.invalid");

            using var denied = await http.SendAsync(request, token);

            // A page that the Host has never opened must not be able to end a run in progress.
            denied.StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
            using var health = await http.GetAsync("/api/health", token);
            health.EnsureSuccessStatusCode();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestartsWithASavedChatRun()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Path.Combine(AppContext.BaseDirectory, "startup-run-" + Guid.NewGuid().ToString("N"));
        var options = new ServerOptions(directory, "http://127.0.0.1:0", false, StopOnProcessSignals: false);
        try
        {
            var projectId = Guid.NewGuid();
            var chatId = Guid.NewGuid();
            var location = new Mock<IUserStorageLocation>();
            location.SetupGet(item => item.RootDirectory).Returns(Path.Combine(directory, "users", AI.Domain.Users.UserId.Local.Value.ToString("N")));
            var files = new SystemFileSystem();
            using (var chats = new JsonChatRepository(files, new ChatStoragePaths(location.Object), new ChatDocumentSerializer()))
            {
                var chat = new ChatThread(new ChatId(chatId), new ProjectId(projectId), "Chat", DateTimeOffset.UnixEpoch);
                (await chats.SaveAsync(chat, 0, token)).IsSaved.ShouldBeTrue();
            }
            using (var runs = new JsonChatRunRepository(files, new ChatRunStoragePaths(location.Object)))
                await runs.SaveAsync(new ChatRunState(projectId, chatId, chatId), token);

            await using var server = await ServerHost.StartAsync(options, token);
            using var http = new HttpClient { BaseAddress = server.Address };
            using var response = await http.GetAsync("/api/health", token);
            response.EnsureSuccessStatusCode();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task UpdatePreferencesAreHostOwnedAndForeignOriginsCannotInstall()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Path.Combine(AppContext.BaseDirectory, "startup-updates-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = await ServerHost.StartAsync(new ServerOptions(directory, "http://127.0.0.1:0", false, StopOnProcessSignals: false), token);
            using var http = new HttpClient { BaseAddress = server.Address };
            var state = await http.GetFromJsonAsync<AI.Contracts.Updates.UpdateState>("api/updates", token);
            state.ShouldNotBeNull().Product.ShouldBe("Host");
            state.Preferences.InstallAutomatically.ShouldBeTrue();
            var preferences = new AI.Contracts.Updates.UpdatePreferences(false, false, false, AI.Contracts.Updates.UpdateChannel.Stable);
            using var save = await http.PutAsJsonAsync("api/updates/preferences", preferences, token);
            save.EnsureSuccessStatusCode();
            state = await http.GetFromJsonAsync<AI.Contracts.Updates.UpdateState>("api/updates", token);
            state.ShouldNotBeNull().Preferences.ShouldBe(preferences);
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/updates/install");
            request.Headers.Add("Origin", "https://untrusted.invalid");
            using var denied = await http.SendAsync(request, token);
            denied.StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
    [Fact]
    public async Task ProductionServiceProviderBuildsRoutesAndResolvesExternalMcpDiscovery()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Path.Combine(AppContext.BaseDirectory, "startup-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = await ServerHost.StartAsync(new ServerOptions(directory, "http://127.0.0.1:0", false,
                StopOnProcessSignals: false), token);
            using var http = new HttpClient { BaseAddress = server.Address };
            using var health = await http.GetAsync("/api/health", token);
            health.EnsureSuccessStatusCode();
            var defaults = await http.GetFromJsonAsync<McpToolInfo[]>("/api/mcp/default/tools", token);
            defaults.ShouldNotBeNull().ShouldContain(tool => tool.ServerId == McpComponents.Assist.Id && tool.Name == "find_symbol");
            using var discovery = await http.PostAsJsonAsync("/api/mcp/tools/discover",
                new DiscoverMcpToolsRequest(DefaultMcpServer.Settings), token);
            discovery.EnsureSuccessStatusCode();
            var catalog = await discovery.Content.ReadFromJsonAsync<McpToolInfo[]>(token);
            catalog.ShouldNotBeNull().ShouldContain(tool => tool.Name == "cs_run");
            catalog.ShouldNotContain(tool => tool.Name == "apply_change" || tool.Name == "sessions_list");
            using var assistDiscovery = await http.PostAsJsonAsync("/api/mcp/tools/discover",
                new DiscoverMcpToolsRequest(McpComponents.Assist.Settings), token);
            assistDiscovery.EnsureSuccessStatusCode();
            var assistTools = await assistDiscovery.Content.ReadFromJsonAsync<McpToolInfo[]>(token);
            assistTools.ShouldNotBeNull().ShouldAllBe(tool => tool.ServerId == McpComponents.Assist.Id);
            assistTools.Select(tool => tool.Name).Order().ShouldBe(AI.Contracts.Tools.AssistToolInfo.Catalog.Keys.Order());
            catalog.ShouldAllBe(tool => tool.ServerId == DefaultMcpServer.Id);
            catalog.ShouldContain(tool => tool.Name == "mcp_bundle");
            const string bundles = "/api/settings/mcp-bundles";
            using var content = new ByteArrayContent(AI.Infrastructure.Tests.Storage.McpBundleTests.Sample());
            content.Headers.ContentType = new("application/octet-stream");
            using var preview = await http.PostAsync(bundles, content, token);
            preview.EnsureSuccessStatusCode();
            var plan = (await preview.Content.ReadFromJsonAsync<McpBundleInfo>(token)).ShouldNotBeNull();
            plan.Id.ShouldBe(Guid.Empty);
            content.Headers.Add("X-Mcpb-Sha256", plan.Sha256);
            using var install = await http.PostAsync(bundles, content, token);
            install.EnsureSuccessStatusCode();
            var bundle = (await install.Content.ReadFromJsonAsync<McpBundleInfo>(token)).ShouldNotBeNull();
            bundle.Id.ShouldNotBe(Guid.Empty);
            (await http.GetFromJsonAsync<McpBundleInfo[]>(bundles, token)).ShouldNotBeNull().ShouldContain(b => b.Id == bundle.Id);
            using var remove = await http.DeleteAsync($"{bundles}/{bundle.Id}", token);
            remove.EnsureSuccessStatusCode();

            // The built-in server's executable stands in for any external stdio server here.
            var command = "AI.Mcp.BuiltIn" + (OperatingSystem.IsWindows() ? ".exe" : "");
            var settings = new McpServerSettings(Guid.NewGuid(), "External", "Stdio", true, "Ask", null,
                command, [], Path.Combine(AppContext.BaseDirectory, "mcp"), [], false);
            using var response = await http.PostAsJsonAsync("/api/mcp/tools/discover",
                new DiscoverMcpToolsRequest(settings), token);
            response.EnsureSuccessStatusCode();
            var tools = await response.Content.ReadFromJsonAsync<McpToolInfo[]>(token);
            tools.ShouldNotBeNull().ShouldContain(tool => tool.Name == "cs_run");
            tools.ShouldAllBe(tool => tool.ServerId == settings.Id);

            var global = (await http.GetFromJsonAsync<GlobalSettings>("/api/settings", token)).ShouldNotBeNull();
            var component = global.McpServers.Single(item => item.Id == McpComponents.Assist.Id);
            component.ComponentVersion.ShouldBe((await ComponentFixture.AssistAsync()).ShouldNotBeNull().Manifest.ShouldNotBeNull().Version);
            AI.Contracts.Skills.SkillIcons.IsPath(component.ComponentIcon!).ShouldBeTrue();
            foreach (var enabled in new[] { false, true })
            {
                using var update = await http.PutAsJsonAsync($"/api/settings/mcp/{component.Id}",
                    new SettingsItemChange<McpServerSettings>(component with { Enabled = enabled }, component), token);
                update.EnsureSuccessStatusCode();
                component = component with { Enabled = enabled };
                using var skill = await http.GetAsync("/api/skills/resolve?id=code-map", token);
                skill.StatusCode.ShouldBe(enabled ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.NotFound);
            }
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
