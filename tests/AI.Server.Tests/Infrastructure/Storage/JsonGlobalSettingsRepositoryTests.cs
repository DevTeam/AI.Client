using AI.Infrastructure.Storage;
using Moq;

namespace AI.Infrastructure.Tests.Storage;

using AI.Contracts.Settings;
using AI.Infrastructure.Settings;
using Shouldly;
using Xunit;

public sealed class JsonGlobalSettingsRepositoryTests
{
    [Fact]
    public void StandardComponentsUseOnlyTheirPackagedCommandAndArguments()
    {
        var component = new McpComponent(Guid.NewGuid(), "Sample", "sample", "Server.dll", ["serve"]);
        var validator = new McpComponentValidator(new AI.FileSystem.SystemPath());
        var file = Path.Combine(AppContext.BaseDirectory, component.EntryPoint);
        var launch = validator.Launch(component, file).ShouldNotBeNull();
        launch.Command.ShouldBe("dotnet");
        launch.Arguments.ShouldBe(new[] { file, "serve" });
        launch.WorkingDirectory.ShouldBe(Path.GetDirectoryName(file));
        var native = component with { EntryPoint = "server" };
        validator.Launch(native, "server").ShouldNotBeNull().Command.ShouldBe("server");
        validator.Launch(McpComponents.Assist, file).ShouldBeNull();
    }

    [Fact]
    public async Task ComponentAvailabilityControlsSettingsAndDedicatedSkills()
    {
        var files = new MemoryFileSystem();
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(item => item.RootDirectory).Returns("data");
        using var repository = new JsonGlobalSettingsRepository(files, new GlobalSettingsPaths(location.Object), ComponentFixture.Create());
        var settings = await repository.LoadAsync(CancellationToken.None);
        var installed = await ComponentFixture.Create().GetAsync(CancellationToken.None);
        var skills = installed.Values.SelectMany(item => item.Skills).ToArray();
        var resources = typeof(AI.Application.Skills.BuiltInSkillCatalog).Assembly.GetManifestResourceNames();
        foreach (var id in new[] { "code-map", "code-impact", "code-diagnose", "code-change" })
        {
            resources.ShouldNotContain(name => name.EndsWith("." + id + ".SKILL.md", StringComparison.Ordinal));
            skills.Any(skill => skill.Id == id).ShouldBe((await ComponentFixture.AssistAsync())?.Manifest != null);
        }
        foreach (var component in McpComponents.All)
        {
            settings.McpServers.Any(s => s.Id == component.Id).ShouldBe(installed.ContainsKey(component.Id));
            foreach (var name in installed.GetValueOrDefault(component.Id)?.Manifest?.Skills ?? [])
                skills.Any(skill => skill.Id == name).ShouldBe(installed.ContainsKey(component.Id));
        }
        if (await ComponentFixture.AssistAsync() != null) return;
        var paths = new GlobalSettingsPaths(location.Object);
        var previous = settings with
        {
            McpServers = [.. settings.McpServers, McpComponents.Assist.Settings with { Enabled = false }],
            ToolPolicies = [new(McpComponents.Assist.Id, "apply_change", "hash", "Deny", 3, 60)]
        };
        files.Files[paths.SettingsPath] = System.Text.Json.JsonSerializer.Serialize(previous);
        var minimal = await repository.LoadAsync(CancellationToken.None);
        minimal.ToolPolicies.ShouldBeEmpty();
        minimal.McpServers.ShouldNotContain(s => s.Id == McpComponents.Assist.Id);
        await repository.SaveAsync(minimal, CancellationToken.None);
        var retained = System.Text.Json.JsonSerializer.Deserialize<GlobalSettings>(files.Files[paths.SettingsPath])!;
        retained.McpServers.Single(s => s.Id == McpComponents.Assist.Id).Enabled.ShouldBeFalse();
        retained.ToolPolicies.Single().Decision.ShouldBe("Deny");
    }

    [Fact]
    public async Task ComponentInheritsDisabledServerAndOnlyItsOwnRulesOnce()
    {
        var files = new MemoryFileSystem();
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(item => item.RootDirectory).Returns("data");
        using var repository = new JsonGlobalSettingsRepository(files, new GlobalSettingsPaths(location.Object), ComponentFixture.Create());
        var token = CancellationToken.None;
        await repository.SaveAsync(new([], [DefaultMcpServer.Settings with { Enabled = false }],
            [new(DefaultMcpServer.Id, "apply_change", "hash", "Deny", 3, 60),
             new(DefaultMcpServer.Id, "cs_run", "script", "Ask", 4, 60)]), token);
        var migrated = await repository.LoadAsync(token);
        migrated.McpServers.Single(server => server.Id == McpComponents.Assist.Id).Enabled.ShouldBeFalse();
        migrated.ToolPolicies.Single(p => p.Name == "cs_run").ServerId.ShouldBe(DefaultMcpServer.Id);
        migrated.ToolPolicies.Single(p => p.Name == "apply_change").ShouldBe(
            new McpToolPolicySettings(McpComponents.Assist.Id, "apply_change", "hash", "Deny", 3, 60));
        await repository.SaveAsync(migrated with
        {
            McpServers = migrated.McpServers.Select(s => s.Id == McpComponents.Assist.Id ? s with { Enabled = true } : s).ToArray()
        }, token);
        var saved = await repository.LoadAsync(token);
        saved.McpServers.Single(s => s.Id == McpComponents.Assist.Id).Enabled.ShouldBeTrue();
        saved.ToolPolicies.Count.ShouldBe(2);
    }

    [Fact]
    public async Task ShouldKeepBothConcurrentItemUpdates()
    {
        var fileSystem = new MemoryFileSystem();
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(item => item.RootDirectory).Returns("data");
        using var repository = new JsonGlobalSettingsRepository(fileSystem, new GlobalSettingsPaths(location.Object), ComponentFixture.Create());
        var connection = new ConnectionSettings(Guid.NewGuid(), "Model", "https://example.test/v1", "model", true, true, false);
        var server = new McpServerSettings(Guid.NewGuid(), "Server", "StreamableHttp", true, "Ask",
            "https://example.test/mcp", null, [], null, [], false);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = repository.UpdateAsync(async (settings, token) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(token);
            return settings with { Connections = [.. settings.Connections, connection] };
        }, CancellationToken.None);
        await entered.Task;
        var second = repository.UpdateAsync((settings, _) => Task.FromResult(settings with
        {
            McpServers = [.. settings.McpServers, server]
        }), CancellationToken.None);
        release.SetResult();
        await Task.WhenAll(first, second);

        var saved = await repository.LoadAsync(CancellationToken.None);
        saved.Connections.ShouldHaveSingleItem().ShouldBe(connection);
        saved.McpServers.ShouldContain(item => item.Id == server.Id);
    }

    [Fact]
    public async Task ShouldDropLegacyCostRatingWhenSavingWithoutLosingPrices()
    {
        var fileSystem = new MemoryFileSystem();
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(i => i.RootDirectory).Returns("data");
        var paths = new GlobalSettingsPaths(location.Object);
        fileSystem.Files[paths.SettingsPath] = """
            {
              "Connections": [{
                "Id": "11111111-1111-1111-1111-111111111111",
                "Name": "Legacy",
                "BaseUrl": "https://example.test/v1",
                "Model": "model",
                "Enabled": true,
                "IsDefault": true,
                "HasCredential": false,
                "Capability": 4,
                "Cost": 2,
                "Prices": { "Input": 1.5, "Output": 6, "CachedInput": 0.3 }
              }],
              "McpServers": [],
              "ToolPolicies": []
            }
            """;
        using var repository = new JsonGlobalSettingsRepository(fileSystem, paths, ComponentFixture.Create());

        var settings = await repository.LoadAsync(CancellationToken.None);
        var connection = settings.Connections.ShouldHaveSingleItem();
        connection.Capability.ShouldBe(4);
        connection.Prices.ShouldBe(new AI.Contracts.Usage.TokenPrices(1.5m, 6m, 0.3m));

        await repository.SaveAsync(settings, CancellationToken.None);

        fileSystem.Files[paths.SettingsPath].ShouldNotContain("\"Cost\"");
        var reloaded = await repository.LoadAsync(CancellationToken.None);
        reloaded.Connections.ShouldHaveSingleItem().ShouldBe(connection);
    }

    [Fact]
    public async Task ShouldLoadConnectionWrittenBeforeContextLimitOverridesExisted()
    {
        var fileSystem = new MemoryFileSystem();
        var location = new Mock<IUserStorageLocation>();
        location.SetupGet(i => i.RootDirectory).Returns("data");
        var paths = new GlobalSettingsPaths(location.Object);
        fileSystem.Files[paths.SettingsPath] = """
            {
              "Connections": [{
                "Id": "11111111-1111-1111-1111-111111111111",
                "Name": "Legacy",
                "BaseUrl": "https://example.test/v1",
                "Model": "model",
                "Enabled": true,
                "IsDefault": true,
                "HasCredential": false
              }],
              "McpServers": [],
              "ToolPolicies": []
            }
            """;
        using var repository = new JsonGlobalSettingsRepository(fileSystem, paths, ComponentFixture.Create());

        var settings = await repository.LoadAsync(CancellationToken.None);

        var connection = settings.Connections.ShouldHaveSingleItem();
        connection.ContextWindowTokens.ShouldBeNull();
        connection.ReservedOutputTokens.ShouldBeNull();
    }
}
