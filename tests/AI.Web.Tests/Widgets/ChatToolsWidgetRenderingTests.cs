namespace AI.Web.Tests.Widgets;

using System.Net;
using AI.Contracts.Chat;
using AI.Contracts.Chats;
using AI.Contracts.Navigation;
using AI.Contracts.Tools;
using AI.Web.Components;
using AI.Web.Navigation;
using AI.Web.Widgets;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Moq;
using Shouldly;
using Xunit;

public sealed class ChatToolsWidgetRenderingTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    [Fact]
    public async Task ShouldShowTheErrorShareInParenthesesOfTheFoldedSummary()
    {
        var html = WebUtility.HtmlDecode(await RenderAsync(collapsed: true, Messages(100, 10)));

        // Ten errors out of a hundred calls is a tenth of them, said in parentheses after the count.
        html.ShouldContain("100 calls · 10 errors (10%)");
    }

    [Fact]
    public async Task ShouldLeaveTheShareOutWhenNoCallFailed()
    {
        var html = WebUtility.HtmlDecode(await RenderAsync(collapsed: true, Messages(5, 0)));

        html.ShouldContain("5 calls");
        html.ShouldNotContain("errors");
        html.ShouldNotContain("%");
    }

    [Fact]
    public async Task ShouldReadAOneErrorSummaryInTheSingular()
    {
        var html = WebUtility.HtmlDecode(await RenderAsync(collapsed: true, Messages(1, 1)));

        html.ShouldContain("1 call · 1 error (100%)");
    }

    [Fact]
    public async Task ShouldNotReportASmallShareAsNone()
    {
        // One error in a thousand calls rounds to zero percent, yet it is not no errors at all.
        var html = WebUtility.HtmlDecode(await RenderAsync(collapsed: true, Messages(1000, 1)));

        html.ShouldContain("1 error (<1%)");
    }

    private static async Task<string> RenderAsync(bool collapsed, params ChatMessageView[] messages)
    {
        var composition = new Composition("http://127.0.0.1:52173/", publicWeb: true);
        var registrations = new ServiceCollection();
        registrations.AddTransient<IAppNavigationTargets, AppNavigationTargets>();
        registrations.AddTransient<IAppControlHints, AppControlHints>();
        registrations.AddSingleton(Mock.Of<IJSRuntime>());
        await using var services = (ServiceProvider)composition.CreateServiceProvider(composition.CreateBuilder(registrations));
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var definition = new ChatWidgetCatalog(new AppNavigationTargets()).Find(ChatWidgetCatalog.ChatTools)!;
        var widget = new ChatWidgetContext(definition, new(definition.Id, Collapsed: collapsed), () => Task.CompletedTask,
            () => Task.CompletedTask, _ => Task.CompletedTask);
        var html = string.Empty;
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<ChatToolsWidget>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    [nameof(ChatToolsWidget.Widget)] = widget,
                    [nameof(ChatToolsWidget.Messages)] = messages
                }));
            html = component.ToHtmlString();
        });
        return html;
    }

    private static ChatMessageView[] Messages(int calls, int errors) =>
    [
        User(),
        Calls(calls),
        .. Enumerable.Range(1, errors).Select(index => Error($"call-{index}"))
    ];

    private static ChatMessageView User() => new(Guid.NewGuid(), null, "User", "Do it", T0);

    private static ChatMessageView Calls(int count) =>
        new(Guid.NewGuid(), null, "Assistant", "", T0, ToolCalls:
            Enumerable.Range(1, count).Select(index => new ChatToolCall($"call-{index}", "mcp_built_in__read_text_file", "{}")).ToArray());

    private static ChatMessageView Error(string callId) =>
        new(Guid.NewGuid(), null, "Tool", "{\"isError\":true,\"error\":\"Denied\"}", T0, ToolCallId: callId);
}
