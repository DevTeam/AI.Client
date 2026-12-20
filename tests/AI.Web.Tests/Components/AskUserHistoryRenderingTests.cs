namespace AI.Web.Tests.Components;

using AI.Contracts.Tools;
using AI.Web.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

public sealed class AskUserHistoryRenderingTests
{
    [Fact]
    public async Task AnsweredQuestionsShouldReadAsThePersonsReply()
    {
        var html = await RenderAsync(new AskUserAnswer("answered", [
            new AskUserAnswerItem("Install", "How should the server be installed?", "Portable binary", false),
            new AskUserAnswerItem("Location", "Where should its files go?", "D:\\MCP", true),
            new AskUserAnswerItem("Tests", "Run the tests?", "", false)]));

        html.ShouldContain("workspace-message user user-answer");
        html.ShouldContain("<span class=\"user-prompt-chip\">Install</span>");
        html.ShouldContain("How should the server be installed?");
        html.ShouldContain(">Portable binary</p>");
        html.ShouldContain("user-answer-value is-path\">D:\\MCP</p>");
        html.ShouldContain("user-answer-value is-open\">Left to the assistant; its choice is in its reply</p>");
        html.ShouldNotContain("is-unanswered");
    }

    [Theory]
    [InlineData("dismissed", "You left it to the assistant", "is-unanswered\"", "Left to the assistant; its choice is in its reply")]
    [InlineData("declined", "You declined the question; the assistant stopped", "is-declined", "Not answered")]
    [InlineData("expired", "No answer in time; the assistant decided", "is-expired", "No answer; the assistant&#x27;s choice is in its reply")]
    public async Task QuestionWithoutAnAnswerShouldSayWhatHappenedAndWhichQuestionWasLeft(string outcome, string text, string mark, string open)
    {
        var html = await RenderAsync(new AskUserAnswer(outcome, [new AskUserAnswerItem(null, "Which?", "", false)]));

        html.ShouldContain(text);
        html.ShouldContain(mark);
        // The question stays, so the person knows what to look for in the assistant's reply.
        html.ShouldContain("Which?");
        html.ShouldContain($"user-answer-value is-open\">{open}</p>");
    }

    private static async Task<string> RenderAsync(AskUserAnswer answer) => await RenderAsync(answer, Guid.Empty);

    /// <summary>
    /// A reply is a transcript block like any other, so a widget row can scroll to it. Without its
    /// id the row found nothing and the person saw neither the question nor the answer.
    /// </summary>
    [Fact]
    public async Task ShouldCarryTheMessageAnchorAWidgetRowScrollsTo()
    {
        var messageId = Guid.NewGuid();

        var html = await RenderAsync(new AskUserAnswer("answered",
            [new AskUserAnswerItem("Install", "How should the server be installed?", "Portable binary", false)]), messageId);

        html.ShouldContain($"id=\"message-{messageId}\"");
    }

    [Fact]
    public async Task ShouldNotRenderAnEmptyAnchorWithoutAMessage()
    {
        var html = await RenderAsync(new AskUserAnswer("answered",
            [new AskUserAnswerItem(null, "Which?", "This one", false)]));

        html.ShouldContain("workspace-message user user-answer");
        html.ShouldNotContain("message-00000000");
    }

    private static async Task<string> RenderAsync(AskUserAnswer answer, Guid messageId)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<AskUserAnswerCard>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    [nameof(AskUserAnswerCard.Answer)] = answer,
                    [nameof(AskUserAnswerCard.MessageId)] = messageId
                }));
            return component.ToHtmlString();
        });
    }
}
