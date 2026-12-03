namespace AI.Acp.Tests;

using System.Text.Json;
using AI.Acp.Agent;
using AI.Acp.JsonRpc;
using Shouldly;
using Xunit;

public sealed class ClientMcpServersTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static JsonElement[] Servers(string json) => JsonSerializer.Deserialize<JsonElement[]>(json)!;

    private const string Http = """
        [{"type":"http","name":"edt","url":"http://127.0.0.1:7425/mcp",
          "headers":[{"name":"Authorization","value":"Bearer secret-token"},{"name":"X-Trace","value":"1"}]}]
        """;

    [Fact]
    public async Task RegistersAnHttpServerForTheProjectWithItsHeaders()
    {
        var api = new FakeHostApi();
        var project = api.Add("Workspace", Path.GetTempPath());
        await new ClientMcpServers().ApplyAsync(api, project, Servers(Http), Token);

        var server = api.McpServers.ShouldHaveSingleItem();
        server.Transport.ShouldBe("StreamableHttp");
        server.Url.ShouldBe("http://127.0.0.1:7425/mcp");
        server.Name.ShouldBe("edt (127.0.0.1:7425)");
        server.ProjectOnly.ShouldBeTrue();
        api.AcpHeaders[server.Id].Url.ShouldBe(server.Url);
        api.AcpHeaders[server.Id].Headers["Authorization"].ShouldBe("Bearer secret-token");
        api.AcpHeaders[server.Id].Headers["X-Trace"].ShouldBe("1");
        api.Projects[project].McpServers.ShouldHaveSingleItem().Enabled.ShouldBeTrue();
    }

    [Fact]
    public async Task KeepsTheSameServerAndWhatThePersonDecided()
    {
        var api = new FakeHostApi();
        var project = api.Add("Workspace", Path.GetTempPath());
        await new ClientMcpServers().ApplyAsync(api, project, Servers(Http), Token);
        var id = api.McpServers[0].Id;
        api.McpServers[0] = api.McpServers[0] with { Policy = "Allow" };
        api.Projects[project] = api.Projects[project] with
        {
            McpServers = [api.Projects[project].McpServers[0] with { Enabled = false }]
        };

        await new ClientMcpServers().ApplyAsync(api, project, Servers(Http.Replace("secret-token", "refreshed")), Token);
        api.AcpHeaders[id].Headers["Authorization"].ShouldBe("Bearer refreshed");

        api.McpServers.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            server => server.Id.ShouldBe(id),
            server => server.Policy.ShouldBe("Allow"));
        api.Upserts.ShouldBe(1);
        api.Projects[project].McpServers.ShouldHaveSingleItem().Enabled.ShouldBeFalse();
    }

    [Fact]
    public async Task StoresAStdioServersEnvironmentAsSecrets()
    {
        var api = new FakeHostApi();
        var project = api.Add("Workspace", Path.GetTempPath());

        await new ClientMcpServers().ApplyAsync(api, project, Servers("""
            [{"name":"tools","command":"tool-server","args":["--stdio"],"env":[{"name":"API_KEY","value":"k"}]}]
            """), Token);

        var server = api.McpServers.ShouldHaveSingleItem();
        server.Transport.ShouldBe("Stdio");
        server.Command.ShouldBe("tool-server");
        server.Arguments.ShouldBe(["--stdio"]);
        server.EnvironmentVariables.ShouldHaveSingleItem().IsSecret.ShouldBeTrue();
    }

    [Theory]
    [InlineData("""[{"type":"sse","name":"old","url":"http://127.0.0.1/sse","headers":[]}]""")]
    [InlineData("""[{"type":"http","name":"bad","url":"ftp://host/x","headers":[]}]""")]
    [InlineData("""[{"command":"x"}]""")]
    public async Task RefusesAServerItCannotUse(string json)
    {
        var api = new FakeHostApi();
        var project = api.Add("Workspace", Path.GetTempPath());

        (await Should.ThrowAsync<JsonRpcException>(() =>
            new ClientMcpServers().ApplyAsync(api, project, Servers(json), Token))).Code.ShouldBe(JsonRpcException.InvalidParams);
        api.McpServers.ShouldBeEmpty();
    }
}
