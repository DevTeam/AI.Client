namespace AI.Application.Tests.Settings;

using AI.Application.Settings;
using AI.Contracts.Settings;
using Moq;
using Shouldly;
using Xunit;

public class GlobalSettingsServiceTests
{
    [Fact]
    public void OlderSettingsEnableTheBackgroundAssistant()
    {
        var automation = System.Text.Json.JsonSerializer.Deserialize<ChatAutomationSettings>("{}");
        automation!.BackgroundAssistant.ShouldBeTrue();
    }

    private readonly Mock<IGlobalSettingsRepository> _repository = new(MockBehavior.Strict);
    private readonly Mock<IGlobalSecretStore> _secretStore = new(MockBehavior.Strict);
    private readonly Mock<IConnectionModelsResolver> _modelsResolver = new(MockBehavior.Strict);

    [Fact]
    public async Task ShouldSelectFirstEnabledConnectionAsDefault()
    {
        var firstId = Guid.CreateVersion7();
        var secondId = Guid.CreateVersion7();
        GlobalSettings? saved = null;
        _repository.Setup(item => item.SaveAsync(It.IsAny<GlobalSettings>(), CancellationToken.None))
            .Callback<GlobalSettings, CancellationToken>((settings, _) => saved = settings)
            .Returns(Task.CompletedTask);
        _repository.Setup(item => item.LoadAsync(CancellationToken.None))
            .ReturnsAsync(() => saved ?? new GlobalSettings([], [], []));
        _secretStore.Setup(item => item.ExistsAsync("connection", It.IsAny<Guid>(), CancellationToken.None))
            .ReturnsAsync(false);

        var result = await CreateInstance().SaveAsync(
            new SaveGlobalSettingsRequest(
                [
                    new ConnectionSettings(firstId, "Disabled", "https://one/v1", "one", false, false, false),
                    new ConnectionSettings(secondId, "Enabled", "https://two/v1", "two", true, false, false)
                ],
                [],
                []),
            CancellationToken.None);

        result.Connections.Single(item => item.Id == secondId).IsDefault.ShouldBeTrue();
    }

    [Fact]
    public async Task ShouldRejectDuplicateConnectionNames()
    {
        var request = new SaveGlobalSettingsRequest(
            [
                new ConnectionSettings(Guid.CreateVersion7(), "Company", "https://one/v1", "one", true, true, false),
                new ConnectionSettings(Guid.CreateVersion7(), "company", "https://two/v1", "two", true, false, false)
            ],
            [],
            []);

        var action = () => CreateInstance().SaveAsync(request, CancellationToken.None);

        await action.ShouldThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ShouldLetSeveralConnectionsShareTheSubtaskMark()
    {
        // Unlike the default, this mark is a set: a fan-out of subtasks is dealt out over every
        // connection wearing it, which is the whole reason for marking more than one.
        var result = await SaveAsync(
            new ConnectionSettings(Guid.CreateVersion7(), "One", "https://one/v1", "one", true, true, false, ForSubtasks: true),
            new ConnectionSettings(Guid.CreateVersion7(), "Two", "https://two/v1", "two", true, false, false, ForSubtasks: true));

        result.Connections.Count(item => item.ForSubtasks).ShouldBe(2);
    }

    [Fact]
    public async Task ShouldNotSendSubtasksToAConnectionThatIsTurnedOff()
    {
        var offId = Guid.CreateVersion7();
        var result = await SaveAsync(
            new ConnectionSettings(offId, "Off", "https://one/v1", "one", false, false, false, ForSubtasks: true),
            new ConnectionSettings(Guid.CreateVersion7(), "On", "https://two/v1", "two", true, false, false));

        result.Connections.Single(item => item.Id == offId).ForSubtasks.ShouldBeFalse();
    }

    [Fact]
    public async Task ShouldKeepARatingCoarseAndAbsentWhenNobodyGaveOne()
    {
        var id = Guid.CreateVersion7();
        // Zero is not a judgement anyone made; storing it would have the model read a
        // rating where none exists.
        var result = await SaveAsync(new ConnectionSettings(id, "One", "https://one/v1", "one", true, true, false,
            Capability: 0, GoodFor: "  vision  "));

        var connection = result.Connections.Single(item => item.Id == id);
        connection.Capability.ShouldBeNull();
        connection.GoodFor.ShouldBe("vision");
    }

    [Fact]
    public async Task ShouldKeepConfiguredReasoningEffortAndRejectUnknownValue()
    {
        var connection = new ConnectionSettings(Guid.CreateVersion7(), "One", "https://one/v1", "one",
            true, true, false, ReasoningEffort: "low");
        var saved = await SaveAsync(connection);
        saved.Connections.Single().ReasoningEffort.ShouldBe("low");

        var action = () => CreateInstance().SaveAsync(new SaveGlobalSettingsRequest(
            [connection with { ReasoningEffort = "custom" }], [], []), CancellationToken.None);
        await action.ShouldThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData(1023L, null)]
    [InlineData(32768L, 32768L)]
    [InlineData(null, 40000L)]
    public async Task ShouldRejectInvalidContextLimitOverrides(long? contextWindow, long? reservedOutput)
    {
        var connection = new ConnectionSettings(Guid.CreateVersion7(), "One", "https://one/v1", "one",
            true, true, false, ContextWindowTokens: contextWindow, ReservedOutputTokens: reservedOutput);

        var action = () => CreateInstance().SaveAsync(
            new SaveGlobalSettingsRequest([connection], [], []), CancellationToken.None);

        await action.ShouldThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ShouldResolveModelsUsingTheSavedCredentialAndTheTypedBaseUrl()
    {
        var id = Guid.CreateVersion7();
        var expected = new[] { new ResolvedModelInfo("alpha"), new ResolvedModelInfo("beta") };
        _repository.Setup(item => item.LoadAsync(CancellationToken.None))
            .ReturnsAsync(new GlobalSettings(
                [new ConnectionSettings(id, "One", "https://saved.example/v1/", "model", true, true, true)],
                [], []));
        _secretStore.Setup(item => item.GetAsync("connection", id, CancellationToken.None))
            .ReturnsAsync("secret");
        string? capturedBaseUrl = null;
        string? capturedKey = null;
        _modelsResolver.Setup(item => item.ResolveAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, string?, CancellationToken>((baseUrl, key, _) =>
            {
                capturedBaseUrl = baseUrl;
                capturedKey = key;
            })
            .ReturnsAsync(expected);

        var models = await CreateInstance().ResolveConnectionModelsAsync(
            id, new ResolveConnectionModelsRequest(" https://llm.example/v1/ "), CancellationToken.None);

        models.ShouldBe(expected);
        capturedBaseUrl.ShouldBe("https://llm.example/v1/");
        capturedKey.ShouldBe("secret");
    }

    [Fact]
    public async Task ShouldPreferTheTypedKeyOverTheSavedOne()
    {
        var id = Guid.CreateVersion7();
        string? capturedKey = null;
        _modelsResolver.Setup(item => item.ResolveAsync("https://llm.example/v1", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, string?, CancellationToken>((_, key, _) => capturedKey = key)
            .ReturnsAsync([]);

        await CreateInstance().ResolveConnectionModelsAsync(
            id, new ResolveConnectionModelsRequest("https://llm.example/v1", "typed"), CancellationToken.None);

        capturedKey.ShouldBe("typed");
    }

    [Fact]
    public async Task ShouldResolveModelsForAConnectionThatIsNotSavedYet()
    {
        _repository.Setup(item => item.LoadAsync(CancellationToken.None))
            .ReturnsAsync(new GlobalSettings([], [], []));
        _modelsResolver.Setup(item => item.ResolveAsync("https://llm.example/v1", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ResolvedModelInfo("alpha")]);

        var models = await CreateInstance().ResolveConnectionModelsAsync(
            Guid.CreateVersion7(), new ResolveConnectionModelsRequest("https://llm.example/v1"), CancellationToken.None);

        models.Select(item => item.Id).ShouldBe(["alpha"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ShouldRejectAnEmptyBaseUrlOnModelsResolve(string baseUrl)
    {
        var action = () => CreateInstance().ResolveConnectionModelsAsync(
            Guid.CreateVersion7(), new ResolveConnectionModelsRequest(baseUrl), CancellationToken.None);

        await action.ShouldThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ShouldKeepChatAutomationWhenConnectionsAreSaved()
    {
        GlobalSettings saved = new([], [], [], new ChatAutomationSettings(AutoTitle: false, SuggestReplies: true));
        _repository.Setup(item => item.SaveAsync(It.IsAny<GlobalSettings>(), CancellationToken.None))
            .Callback<GlobalSettings, CancellationToken>((settings, _) => saved = settings)
            .Returns(Task.CompletedTask);
        _repository.Setup(item => item.LoadAsync(CancellationToken.None)).ReturnsAsync(() => saved);
        _repository.Setup(item => item.UpdateAsync(
                It.IsAny<Func<GlobalSettings, CancellationToken, Task<GlobalSettings>>>(), CancellationToken.None))
            .Returns(async (Func<GlobalSettings, CancellationToken, Task<GlobalSettings>> update, CancellationToken token) =>
            {
                saved = await update(saved, token);
                return saved;
            });
        _secretStore.Setup(item => item.ExistsAsync("connection", It.IsAny<Guid>(), CancellationToken.None))
            .ReturnsAsync(false);
        var service = CreateInstance();

        await service.SaveAsync(new SaveGlobalSettingsRequest(
            [new ConnectionSettings(Guid.CreateVersion7(), "One", "https://one/v1", "one", true, true, false)], [], []),
            CancellationToken.None);
        saved.ChatAutomation.ShouldBe(new ChatAutomationSettings(AutoTitle: false, SuggestReplies: true));

        var result = await service.SetChatAutomationAsync(new ChatAutomationSettings(AutoTitle: true, SuggestReplies: false),
            CancellationToken.None);

        result.ChatAutomation.ShouldBe(new ChatAutomationSettings(AutoTitle: true, SuggestReplies: false));
        saved.Connections.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ShouldTurnChatAutomationOnForSettingsWrittenBeforeIt()
    {
        _repository.Setup(item => item.LoadAsync(CancellationToken.None)).ReturnsAsync(new GlobalSettings([], [], []));

        var result = await CreateInstance().GetAsync(CancellationToken.None);

        result.ChatAutomation.ShouldBe(new ChatAutomationSettings(AutoTitle: true, SuggestReplies: true));
    }

    [Fact]
    public async Task ShouldAllowTwentyFourHourToolTimeoutButRejectLonger()
    {
        GlobalSettings saved = new([], [], []);
        _repository.Setup(item => item.UpdateAsync(
                It.IsAny<Func<GlobalSettings, CancellationToken, Task<GlobalSettings>>>(), CancellationToken.None))
            .Returns(async (Func<GlobalSettings, CancellationToken, Task<GlobalSettings>> update, CancellationToken token) =>
            {
                saved = await update(saved, token);
                return saved;
            });
        _repository.Setup(item => item.LoadAsync(CancellationToken.None)).ReturnsAsync(() => saved);
        var service = CreateInstance();
        var policy = new McpToolPolicySettings(Guid.NewGuid(), "tool", "schema", "Ask",
            McpToolPolicySettings.DefaultMaxCallsPerRun, McpToolPolicySettings.MaxTimeoutSeconds);

        var result = await service.SetToolPolicyAsync(policy, CancellationToken.None);
        result.ToolPolicies.ShouldHaveSingleItem().TimeoutSeconds.ShouldBe(86400);

        await Should.ThrowAsync<ArgumentException>(() =>
            service.SetToolPolicyAsync(policy with { TimeoutSeconds = 86401 }, CancellationToken.None));
    }

    [Fact]
    public async Task ShouldDuplicateConnectionWithItsKeyUnderAGeneratedName()
    {
        var id = Guid.CreateVersion7();
        // The stored document carries the flag as last saved (false); the key itself lives in the
        // secret store, where GetAsync finds it. That is the shape a real settings.json has.
        GlobalSettings saved = new([
            new ConnectionSettings(id, "OpenAI", "https://one/v1", "one", true, true, false, Capability: 4, GoodFor: "vision"),
        ], [], []);
        _repository.Setup(item => item.LoadAsync(CancellationToken.None)).ReturnsAsync(() => saved);
        _repository.Setup(item => item.UpdateAsync(
                It.IsAny<Func<GlobalSettings, CancellationToken, Task<GlobalSettings>>>(), CancellationToken.None))
            .Returns(async (Func<GlobalSettings, CancellationToken, Task<GlobalSettings>> update, CancellationToken token) =>
            {
                saved = await update(saved, token);
                return saved;
            });
        var secrets = new Dictionary<Guid, string> { [id] = "secret-key" };
        var copiedTo = Guid.Empty;
        _secretStore.Setup(item => item.GetAsync("connection", id, CancellationToken.None))
            .ReturnsAsync(() => secrets.GetValueOrDefault(id));
        _secretStore.Setup(item => item.SetAsync("connection", It.IsAny<Guid>(), "secret-key", CancellationToken.None))
            .Callback<string, Guid, string?, CancellationToken>((_, connectionId, value, _) =>
            {
                copiedTo = connectionId;
                if (value is not null) secrets[connectionId] = value;
            })
            .Returns(Task.CompletedTask);
        _secretStore.Setup(item => item.GetAsync("connection", It.Is<Guid>(other => other != id), CancellationToken.None))
            .ReturnsAsync((string _, Guid connectionId, CancellationToken _) => secrets.GetValueOrDefault(connectionId));
        _secretStore.Setup(item => item.ExistsAsync("connection", It.IsAny<Guid>(), CancellationToken.None))
            .ReturnsAsync((string _, Guid connectionId, CancellationToken _) => secrets.ContainsKey(connectionId));

        var result = await CreateInstance().DuplicateConnectionAsync(id, CancellationToken.None);

        var copy = result.Connections.Single(item => item.Id != id);
        copy.Id.ShouldNotBe(id);
        copy.Name.ShouldBe("OpenAI (2)");
        copy.BaseUrl.ShouldBe("https://one/v1");
        copy.Model.ShouldBe("one");
        copy.Capability.ShouldBe(4);
        copy.GoodFor.ShouldBe("vision");
        copy.HasCredential.ShouldBeTrue();
        copy.IsDefault.ShouldBeFalse();
        // The key was written into the copy's own slot, not just claimed in the answer.
        copiedTo.ShouldBe(copy.Id);
        secrets[copy.Id].ShouldBe("secret-key");
    }

    [Fact]
    public async Task ShouldFailDuplicatingAnUnknownConnection()
    {
        _repository.Setup(item => item.LoadAsync(CancellationToken.None)).ReturnsAsync(new GlobalSettings([], [], []));

        var action = () => CreateInstance().DuplicateConnectionAsync(Guid.CreateVersion7(), CancellationToken.None);

        await action.ShouldThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task ShouldKeepUniqueNamesWhenSeveralCopiesAreMade()
    {
        var id = Guid.CreateVersion7();
        GlobalSettings saved = new([
            new ConnectionSettings(id, "OpenAI", "https://one/v1", "one", true, true, false),
            new ConnectionSettings(Guid.CreateVersion7(), "OpenAI (2)", "https://one/v1", "one", true, false, false),
        ], [], []);
        _repository.Setup(item => item.LoadAsync(CancellationToken.None)).ReturnsAsync(() => saved);
        _repository.Setup(item => item.UpdateAsync(
                It.IsAny<Func<GlobalSettings, CancellationToken, Task<GlobalSettings>>>(), CancellationToken.None))
            .Returns(async (Func<GlobalSettings, CancellationToken, Task<GlobalSettings>> update, CancellationToken token) =>
            {
                saved = await update(saved, token);
                return saved;
            });
        _secretStore.Setup(item => item.GetAsync("connection", id, CancellationToken.None)).ReturnsAsync((string?)null);
        _secretStore.Setup(item => item.ExistsAsync("connection", It.IsAny<Guid>(), CancellationToken.None))
            .ReturnsAsync(false);

        var result = await CreateInstance().DuplicateConnectionAsync(id, CancellationToken.None);

        result.Connections.Count.ShouldBe(3);
        result.Connections.ShouldContain(item => item.Name == "OpenAI (3)");
    }

    private async Task<GlobalSettings> SaveAsync(params ConnectionSettings[] connections)
    {
        GlobalSettings? saved = null;
        _repository.Setup(item => item.SaveAsync(It.IsAny<GlobalSettings>(), CancellationToken.None))
            .Callback<GlobalSettings, CancellationToken>((settings, _) => saved = settings)
            .Returns(Task.CompletedTask);
        _repository.Setup(item => item.LoadAsync(CancellationToken.None)).ReturnsAsync(() => saved ?? new GlobalSettings([], [], []));
        _secretStore.Setup(item => item.ExistsAsync("connection", It.IsAny<Guid>(), CancellationToken.None))
            .ReturnsAsync(false);
        return await CreateInstance().SaveAsync(new SaveGlobalSettingsRequest(connections, [], []), CancellationToken.None);
    }

    private GlobalSettingsService CreateInstance() => new(
        _repository.Object, _secretStore.Object, new ConnectionContextLimitsResolver(), _modelsResolver.Object,
        Mock.Of<IBackgroundAssistant>(), new ConnectionNames());
}
