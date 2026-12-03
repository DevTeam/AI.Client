namespace AI.Acp.Tests;

using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

/// <summary>
/// An OpenAI-compatible endpoint that answers every request with <see cref="Answer"/>. A streamed
/// request whose messages mention <see cref="SlowWord"/> sends one piece and then waits until the
/// request is aborted, which is how a test catches a turn in flight. A streamed request with tools and
/// no tool result yet makes a tool call when its last user message asks for one: after
/// <see cref="WriteMarker"/> a path, written by the built-in <c>write_file</c> with
/// <see cref="WrittenText"/>; after <see cref="CallMarker"/> a tool name, called without arguments on
/// the first offered server other than the built-in one. Every request's tool names are kept in
/// <see cref="OfferedTools"/>.
/// </summary>
internal sealed class FakeModel : IAsyncDisposable
{
    public const string Answer = "Hello from the fake model.";
    public const string SlowWord = "slowly";
    public const string FirstSlowPiece = "Thinking";
    public const string WriteMarker = "write-file:";
    public const string WrittenText = "Written by the fake model.";
    public const string CallMarker = "call-tool:";
    public const string AskMarker = "ask-color";

    private const string WriteTool = "mcp_built_in__write_file";
    private const string SearchTool = "mcp_app__tool_search";
    private const string AskTool = "mcp_app__ask_user";
    private const string CallTool = "mcp_app__call_tool";

    private readonly WebApplication _app;
    private readonly List<string[]> _offered = [];

    private FakeModel(WebApplication app)
    {
        _app = app;
        app.MapPost("/v1/chat/completions", AnswerAsync);
        app.MapPost("/mcp", (Delegate)AnswerMcpAsync);
        app.MapPost("/mcp-redirect", () => Results.Redirect("/mcp", preserveMethod: true));
        app.MapGet("/v1/models", () => Results.Json(new { data = new[] { new { id = "fake" } } }));
    }

    /// <summary>The base URL a connection points at, ending in <c>/v1</c>.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>The tool names of each streamed request that offered tools, in order.</summary>
    public IReadOnlyList<string[]> OfferedTools
    {
        get
        {
            lock (_offered) return [.. _offered];
        }
    }

    public static async Task<FakeModel> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var model = new FakeModel(builder.Build());
        await model._app.StartAsync(cancellationToken);
        var address = model._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        model.Address = new Uri(address.TrimEnd('/') + "/v1");
        return model;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private static async Task<IResult> AnswerMcpAsync(HttpContext context)
    {
        if (context.Request.Headers["X-Api-Key"] != "editor-key" ||
            context.Request.Headers.Authorization != "Basic editor-auth")
            return Results.Unauthorized();

        using var request = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
        var root = request.RootElement;
        if (!root.TryGetProperty("id", out var requestId)) return Results.Accepted();
        var id = requestId.Clone();

        object? result = root.GetProperty("method").GetString() switch
        {
            "initialize" => new
            {
                protocolVersion = "2025-11-25",
                capabilities = new { tools = new { } },
                serverInfo = new { name = "header-test", version = "1.0" }
            },
            "tools/list" => new { tools = new[] { new { name = "header_check", inputSchema = new { type = "object" } } } },
            _ => null
        };
        return result is not null
            ? Results.Json(new { jsonrpc = "2.0", id, result })
            : Results.Json(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Unsupported method" } });
    }

    private async Task AnswerAsync(HttpContext context)
    {
        using var request = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
        var stream = request.RootElement.TryGetProperty("stream", out var streamValue) && streamValue.GetBoolean();
        var slow = request.RootElement.GetProperty("messages").GetRawText().Contains(SlowWord, StringComparison.Ordinal);
        if (!stream)
        {
            await context.Response.WriteAsJsonAsync(new
            {
                id = "fake",
                choices = new[] { new { index = 0, message = new { role = "assistant", content = Answer }, finish_reason = "stop" } }
            }, context.RequestAborted);
            return;
        }

        context.Response.ContentType = "text/event-stream";
        var tools = request.RootElement.TryGetProperty("tools", out var offered)
            ? offered.EnumerateArray().Select(tool => tool.GetProperty("function").GetProperty("name").GetString()!).ToArray()
            : [];
        if (tools.Length > 0)
        {
            lock (_offered) _offered.Add(tools);
        }

        if (Scripted(request.RootElement, tools) is var (tool, arguments))
        {
            var id = tool == WriteTool ? "call_write" : tool == SearchTool ? "call_search" : "call_scripted";
            var call = new { index = 0, id, type = "function", function = new { name = tool, arguments } };
            await WriteAsync(context, new
            {
                id = "fake",
                choices = new[] { new { index = 0, delta = new { tool_calls = new[] { call } }, finish_reason = (string?)null } }
            });
            await WriteAsync(context, new { id = "fake", choices = new[] { new { index = 0, delta = new { }, finish_reason = "tool_calls" } } });
            await context.Response.WriteAsync("data: [DONE]\n\n", context.RequestAborted);
            return;
        }

        if (slow)
        {
            await WriteAsync(context, Delta(FirstSlowPiece));
            await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            return;
        }

        foreach (var piece in new[] { "Hello ", "from the ", "fake model." }) await WriteAsync(context, Delta(piece));
        await WriteAsync(context, new { id = "fake", choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } } });
        await context.Response.WriteAsync("data: [DONE]\n\n", context.RequestAborted);
    }

    /// <summary>
    /// The tool call a request scripts, as its provider-facing name and its arguments. A call asked
    /// for with <see cref="CallMarker"/><c>server-id/tool</c> goes the way a model reaches a tool that is
    /// not in its list: <c>tool_search</c> limited to that server, then <c>call_tool</c> with the name found.
    /// </summary>
    private static (string Tool, string Arguments)? Scripted(JsonElement request, string[] tools)
    {
        if (tools.Length == 0) return null;
        var messages = request.GetProperty("messages").EnumerateArray().ToArray();
        var results = messages.Where(message => message.GetProperty("role").GetString() == "tool").ToArray();
        var user = messages.LastOrDefault(message => message.GetProperty("role").GetString() == "user");
        var text = user.ValueKind == JsonValueKind.Object && user.TryGetProperty("content", out var content) ? content.ToString() : null;
        if (text?.Contains(AskMarker, StringComparison.Ordinal) == true)
        {
            // ask_user is offered when the selection picks it; otherwise it is found by tool_search
            // first, as a model would, and called directly or through call_tool.
            var questions = new
            {
                questions = new[]
                {
                    new { id = "color", text = "Which color?", options = new[] { new { label = "Red", recommended = true }, new { label = "Blue", recommended = false } }, allowOther = false }
                }
            };
            var asked = messages.Any(message => message.TryGetProperty("tool_calls", out var calls)
                                                && calls.GetRawText().Contains("ask_user", StringComparison.Ordinal)
                                                && !calls.GetRawText().Contains(SearchTool, StringComparison.Ordinal));
            if (asked) return null;
            if (tools.Contains(AskTool)) return (AskTool, JsonSerializer.Serialize(questions));
            if (results.Length == 0) return (SearchTool, JsonSerializer.Serialize(new { query = "ask_user" }));
            if (tools.Contains(CallTool)) return (CallTool, JsonSerializer.Serialize(new { name = AskTool, arguments = questions }));
            return null;
        }

        if (results.Length == 0 && After(text, WriteMarker) is { } path)
            return (WriteTool, JsonSerializer.Serialize(new { path, content = WrittenText }));
        if (After(text, CallMarker)?.Split('/') is not [var server, var name]) return null;
        if (results.Length == 0)
            return (SearchTool, JsonSerializer.Serialize(new { query = name, server }));
        if (results.Length == 1
            && System.Text.RegularExpressions.Regex.Match(results[0].GetProperty("content").ToString(), $@"mcp_\w+?__{name}") is
                { Success: true } match
            && !match.Value.StartsWith("mcp_built_in__", StringComparison.Ordinal))
            return (CallTool, JsonSerializer.Serialize(new { name = match.Value, arguments = new { } }));
        return null;
    }

    private static string? After(string? text, string marker)
    {
        var start = text?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
        return start < 0 ? null : text![(start + marker.Length)..].Trim().Split('\n')[0].Trim();
    }

    private static object Delta(string content) =>
        new { id = "fake", choices = new[] { new { index = 0, delta = new { content }, finish_reason = (string?)null } } };

    private static async Task WriteAsync(HttpContext context, object chunk)
    {
        await context.Response.WriteAsync($"data: {JsonSerializer.Serialize(chunk)}\n\n", context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }
}
