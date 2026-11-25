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
/// request is aborted, which is how a test catches a turn in flight. A streamed request with tools
/// whose last user message holds <see cref="WriteMarker"/> followed by a path, and that has no tool
/// result yet, calls the built-in <c>write_file</c> on that path with <see cref="WrittenText"/>.
/// </summary>
internal sealed class FakeModel : IAsyncDisposable
{
    public const string Answer = "Hello from the fake model.";
    public const string SlowWord = "slowly";
    public const string FirstSlowPiece = "Thinking";
    public const string WriteMarker = "write-file:";
    public const string WrittenText = "Written by the fake model.";

    private readonly WebApplication _app;

    private FakeModel(WebApplication app, Uri address)
    {
        _app = app;
        Address = address;
    }

    /// <summary>The base URL a connection points at, ending in <c>/v1</c>.</summary>
    public Uri Address { get; }

    public static async Task<FakeModel> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.MapPost("/v1/chat/completions", AnswerAsync);
        app.MapGet("/v1/models", () => Results.Json(new { data = new[] { new { id = "fake" } } }));
        await app.StartAsync(cancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new FakeModel(app, new Uri(address.TrimEnd('/') + "/v1"));
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private static async Task AnswerAsync(HttpContext context)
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
        if (WriteTarget(request.RootElement) is { } path)
        {
            var arguments = JsonSerializer.Serialize(new { path, content = WrittenText });
            await WriteAsync(context, new
            {
                id = "fake",
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        delta = new
                        {
                            tool_calls = new[]
                            {
                                new { index = 0, id = "call_write", type = "function", function = new { name = "mcp_built_in__write_file", arguments } }
                            }
                        },
                        finish_reason = (string?)null
                    }
                }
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

    private static string? WriteTarget(JsonElement request)
    {
        if (!request.TryGetProperty("tools", out var tools) || tools.GetArrayLength() == 0) return null;
        var messages = request.GetProperty("messages").EnumerateArray().ToArray();
        if (messages.Any(message => message.GetProperty("role").GetString() == "tool")) return null;
        var user = messages.LastOrDefault(message => message.GetProperty("role").GetString() == "user");
        var text = user.ValueKind == JsonValueKind.Object && user.TryGetProperty("content", out var content) ? content.ToString() : null;
        var start = text?.IndexOf(WriteMarker, StringComparison.Ordinal) ?? -1;
        return start < 0 ? null : text![(start + WriteMarker.Length)..].Trim().Split('\n')[0].Trim();
    }

    private static object Delta(string content) =>
        new { id = "fake", choices = new[] { new { index = 0, delta = new { content }, finish_reason = (string?)null } } };

    private static async Task WriteAsync(HttpContext context, object chunk)
    {
        await context.Response.WriteAsync($"data: {JsonSerializer.Serialize(chunk)}\n\n", context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }
}
