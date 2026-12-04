namespace AI.Server.Tests.Application.Settings;

using AI.Application.Settings;
using Shouldly;
using Xunit;

/// <summary>
/// The review skill asks the model for one JSON object, and the Host has to read the answer it gets
/// rather than the answer the skill asked for. In this very session the model wrapped its
/// recommendations in a Markdown fence, the Host read the raw text as JSON, and the suggestion never
/// became a card — the assistant looked silent although it had answered.
/// </summary>
public sealed class AssistantReviewAnswerTests
{
    private readonly AssistantReviewAnswer _reader = new();

    // Verbatim from the background assistant's chat of this session: a fence around the object.
    private const string FencedAnswer = "```json\n" +
        "{\"suggestions\":[{\"observationId\":\"a78e0bc9-f662-4fbd-b95a-080ca89fa0bb\"," +
        "\"title\":\"Прерванный тест grep_files можно продолжить\",\"message\":\"Чат остановлен.\"," +
        "\"action\":\"resume\"}]}\n```";

    [Fact]
    public void ReadsTheObjectTheModelWrappedInAFence()
    {
        var reply = _reader.Read(FencedAnswer);

        var suggestion = reply.ShouldNotBeNull().Suggestions.ShouldNotBeNull().ShouldHaveSingleItem().ShouldNotBeNull();
        suggestion.ObservationId.ShouldBe(Guid.Parse("a78e0bc9-f662-4fbd-b95a-080ca89fa0bb"));
        suggestion.Title.ShouldBe("Прерванный тест grep_files можно продолжить");
        suggestion.Action.ShouldBe("resume");
    }

    [Fact]
    public void ReadsAPlainObjectAndAnIntroducedOne()
    {
        _reader.Read("{\"suggestions\":[]}").ShouldNotBeNull().Suggestions.ShouldBeEmpty();
        _reader.Read("Here is {context} and {} before my review:\n{\"suggestions\":[]}\nThat is all.")
            .ShouldNotBeNull().Suggestions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("I reviewed the observations and nothing needs attention.")]
    [InlineData("{\"suggestions\":[")] // cut short mid-object
    public void ReturnsNothingWhenTheAnswerHoldsNoCompleteObject(string answer) =>
        _reader.Read(answer).ShouldBeNull();

    [Fact]
    public void DropsAProposalThatSaysNothingButKeepsItsNeighbours()
    {
        var reply = _reader.Read("{\"suggestions\":[{\"observationId\":\"" +
                Guid.NewGuid() + "\",\"title\":\" \",\"message\":\"Text\",\"action\":\"none\"},{\"observationId\":\"" +
                Guid.NewGuid() + "\",\"title\":\"Title\",\"message\":\"Text\",\"action\":\"none\"}]}");

        reply.ShouldNotBeNull().Suggestions.ShouldNotBeNull().ShouldHaveSingleItem().ShouldNotBeNull()
            .Title.ShouldBe("Title");
    }

    /// <summary>
    /// The real answer of this session carried a 597-character message, and the old 500-character
    /// limit threw the whole proposal away. A long explanation is shortened instead: the card is the
    /// only place the person learns about that observation.
    /// </summary>
    [Fact]
    public void ShortensALongMessageInsteadOfDiscardingTheProposal()
    {
        var message = string.Join(" ", Enumerable.Repeat("evidence", 120));
        var reply = _reader.Read("{\"suggestions\":[{\"observationId\":\"" + Guid.NewGuid() +
            "\",\"title\":\"Title\",\"message\":\"" + message + "\",\"action\":\"none\"}]}");

        var suggestion = reply.ShouldNotBeNull().Suggestions.ShouldNotBeNull().ShouldHaveSingleItem().ShouldNotBeNull();
        suggestion.Message.ShouldNotBeNull().Length.ShouldBeLessThanOrEqualTo(AssistantReviewAnswer.MessageLimit);
        suggestion.Message!.ShouldEndWith("…");
        suggestion.Message.ShouldStartWith("evidence evidence");
    }

    [Fact]
    public void KeepsBracesInsideAStringFromEndingTheObjectEarly()
    {
        var observationId = Guid.NewGuid();
        var reply = _reader.Read("```json\n{\"suggestions\":[{\"observationId\":\"" + observationId +
            "\",\"title\":\"Title\",\"message\":\"Plan {step} is pending\",\"action\":\"none\"}]}\n```");

        var suggestion = reply.ShouldNotBeNull().Suggestions.ShouldNotBeNull().ShouldHaveSingleItem().ShouldNotBeNull();
        suggestion.ObservationId.ShouldBe(observationId);
        suggestion.Message.ShouldBe("Plan {step} is pending");
    }
}
