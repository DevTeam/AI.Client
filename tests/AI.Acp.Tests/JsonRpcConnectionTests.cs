namespace AI.Acp.Tests;

using System.Text.Json;
using AI.Acp.JsonRpc;
using AI.Acp.Protocol;
using Shouldly;
using Xunit;

public sealed class JsonRpcConnectionTests
{
    [Fact]
    public async Task AnswersRequestsAndTakesNotifications()
    {
        var handler = new EchoHandler();

        var lines = await RunAsync(handler,
            """{"jsonrpc":"2.0","id":1,"method":"echo","params":{"value":"hi"}}""",
            """{"jsonrpc":"2.0","method":"note","params":{}}""",
            """{"jsonrpc":"2.0","id":"two","method":"missing","params":{}}""");

        lines.Length.ShouldBe(2);
        var answers = lines.Select(line => JsonElement.Parse(line)).ToArray();
        var echo = answers.Single(item => item.GetProperty("id").ValueKind == JsonValueKind.Number);
        echo.GetProperty("result").GetProperty("value").GetString().ShouldBe("hi");
        var missing = answers.Single(item => item.GetProperty("id").ValueKind == JsonValueKind.String);
        missing.GetProperty("error").GetProperty("code").GetInt32().ShouldBe(JsonRpcException.MethodNotFound);
        handler.Notes.ShouldBe(1);
    }

    [Fact]
    public async Task ReportsAParseError()
    {
        var lines = await RunAsync(new EchoHandler(), "{ not json");

        JsonElement.Parse(lines.ShouldHaveSingleItem())
            .GetProperty("error").GetProperty("code").GetInt32().ShouldBe(-32700);
    }

    [Fact]
    public async Task WritesOneLinePerMessage()
    {
        var lines = await RunAsync(new EchoHandler(), """{"jsonrpc":"2.0","id":1,"method":"echo","params":{"value":"a\nb"}}""");

        JsonElement.Parse(lines.ShouldHaveSingleItem())
            .GetProperty("result").GetProperty("value").GetString().ShouldBe("a\nb");
    }

    private static async Task<string[]> RunAsync(IJsonRpcHandler handler, params string[] input)
    {
        using var reader = new StringReader(string.Join("\n", input) + "\n");
        await using var writer = new StringWriter();
        using var connection = new JsonRpcConnection(reader, writer, TextWriter.Null, handler, AcpJson.Options);
        await connection.RunAsync(TestContext.Current.CancellationToken);
        return writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private sealed class EchoHandler : IJsonRpcHandler
    {
        public int Notes { get; private set; }

        public Task<object?> HandleRequestAsync(IJsonRpcPeer peer, string method, JsonElement parameters, CancellationToken cancellationToken) =>
            method == "echo"
                ? Task.FromResult<object?>(new { value = parameters.GetProperty("value").GetString() })
                : throw new JsonRpcException(JsonRpcException.MethodNotFound, "No such method.");

        public Task HandleNotificationAsync(IJsonRpcPeer peer, string method, JsonElement parameters, CancellationToken cancellationToken)
        {
            Notes++;
            return Task.CompletedTask;
        }
    }
}
