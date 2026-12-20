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

public sealed class ChatQuestionsWidgetRenderingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ShouldShowTheQuestionItsAnswerAndTheLinkWithoutExpandingAnything()
    {
        var asking = Asking("Scope", "Which widgets should be added?");
        var answer = Answer(asking, "answered", "History and reviews");
        var showRequested = new List<Guid>();

        var html = WebUtility.HtmlDecode(await RenderAsync([User(), asking, answer], showRequested));

        // All three are in the card at once: the question, the reply, and the way back to the chat.
        html.ShouldContain("Which widgets should be added?");
        html.ShouldContain("History and reviews");
        html.ShouldContain("Show the answer in the chat");
        // Nothing to expand: no details element and no chevron to open a card with.
        html.ShouldNotContain("<details");
        html.ShouldNotContain("chat-questions-card-chevron");
        // No technical detail: no turn numbers, dates or a who-decided line to read past.
        html.ShouldNotContain("Decided by");
        html.ShouldNotContain("turn 1");
    }

    [Fact]
    public async Task ShouldOfferToShowTheStoredReplyRatherThanTheAskingMessage()
    {
        var asking = Asking("Scope", "Which widgets?");
        var answer = Answer(asking, "answered", "History");

        var html = WebUtility.HtmlDecode(await RenderAsync([User(), asking, answer], []));

        // The asking message is folded into a tool group, so the reply is the block worth scrolling
        // to; the calculator decides which id that is, the button only names the destination.
        html.ShouldContain("Show the answer in the chat");
        html.ShouldNotContain("Show the question in the chat");
    }

    [Fact]
    public async Task ShouldSayWhoDecidedWhenTheDefaultStoodIn()
    {
        var asking = Asking("Style", "Tabs or spaces?");
        var answer = Answer(asking, "answered", "Tabs", assumed: true);

        var html = WebUtility.HtmlDecode(await RenderAsync([User(), asking, answer], []));

        html.ShouldContain("assumed");
        html.ShouldContain("chat-questions-is-open");
    }

    [Fact]
    public async Task ShouldSayWhatHappenedInsteadOfAnAnswerWhenThereIsNone()
    {
        var asking = Asking("Scope", "Which widgets?");
        var answer = Answer(asking, "expired", string.Empty);

        var html = WebUtility.HtmlDecode(await RenderAsync([User(), asking, answer], []));

        html.ShouldContain("expired");
        html.ShouldContain("Nobody answered in time");
    }

    private static async Task<string> RenderAsync(IReadOnlyList<ChatMessageView> messages, List<Guid> showRequested)
    {
        var composition = new Composition("http://127.0.0.1:52173/", publicWeb: true);
        var registrations = new ServiceCollection();
        registrations.AddTransient<IAppNavigationTargets, AppNavigationTargets>();
        registrations.AddTransient<IAppControlHints, AppControlHints>();
        registrations.AddSingleton(Mock.Of<IJSRuntime>());
        await using var services = (ServiceProvider)composition.CreateServiceProvider(composition.CreateBuilder(registrations));
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var definition = new ChatWidgetCatalog(new AppNavigationTargets()).Find(ChatWidgetCatalog.ChatQuestions)!;
        var widget = new ChatWidgetContext(definition, new(definition.Id), () => Task.CompletedTask,
            () => Task.CompletedTask, _ => Task.CompletedTask,
            Actions: new ChatWidgetActions(id =>
            {
                showRequested.Add(id);
                return Task.CompletedTask;
            }, _ => Task.CompletedTask, _ => Task.CompletedTask));
        var html = string.Empty;
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<ChatQuestionsWidget>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    [nameof(ChatQuestionsWidget.Widget)] = widget,
                    [nameof(ChatQuestionsWidget.Messages)] = messages
                }));
            html = component.ToHtmlString();
        });
        return html;
    }

    private static ChatMessageView User() => new(Guid.NewGuid(), null, "User", "Do it", T0);

    private static ChatMessageView Asking(string label, string question) =>
        new(Guid.NewGuid(), null, "Assistant", "text", T0, ToolCalls:
        [
            new ChatToolCall("call-1", "mcp_app__ask_user",
                $$"""{"questions":[{"id":"{{label}}","label":"{{label}}","text":"{{question}}"}]}""")
        ]);

    private static ChatMessageView Answer(ChatMessageView asking, string outcome, string reply, bool assumed = false) =>
        new(Guid.NewGuid(), asking.Id, "Tool", "{}", T0, ToolCallId: "call-1",
            UserAnswer: new AskUserAnswer(outcome, [new AskUserAnswerItem("Scope", "Which widgets?", reply, false, Assumed: assumed)]));
}
