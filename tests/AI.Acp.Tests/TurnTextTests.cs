namespace AI.Acp.Tests;

using AI.Acp.Agent;
using Shouldly;
using Xunit;

public sealed class TurnTextTests
{
    private int _ids;

    private TurnText NewText() => new(() => "m" + ++_ids);

    [Fact]
    public void StreamsEachGrowthOfADraftOnce()
    {
        var text = NewText();

        text.ObserveDraft("Hel").ShouldBe([new TextChunk("m1", "Hel")]);
        text.ObserveDraft("Hel").ShouldBeEmpty();
        text.ObserveDraft("Hello").ShouldBe([new TextChunk("m1", "lo")]);
    }

    [Fact]
    public void StartsANewMessageForTheNextStep()
    {
        var text = NewText();
        text.ObserveDraft("Looking at the file.");

        text.ObserveDraft(null).ShouldBeEmpty();
        text.ObserveDraft("Done").ShouldBe([new TextChunk("m2", "Done")]);
    }

    [Fact]
    public void ContinuesAStepThatBrieflyShowedNoDraft()
    {
        var text = NewText();
        text.ObserveDraft("Hello ");
        text.ObserveDraft(null);

        text.ObserveDraft("Hello from the model.").ShouldBe([new TextChunk("m1", "from the model.")]);
        text.Reconcile(["Hello from the model."]).ShouldBeEmpty();
    }

    [Fact]
    public void ReplacedDraftIsANewStep()
    {
        var text = NewText();
        text.ObserveDraft("First step");

        text.ObserveDraft("Second").ShouldBe([new TextChunk("m2", "Second")]);
    }

    [Fact]
    public void SendsNothingAgainForAnAnswerStreamedInFull()
    {
        var text = NewText();
        text.ObserveDraft("Hello, world");

        text.Reconcile(["Hello, world"]).ShouldBeEmpty();
    }

    [Fact]
    public void SendsTheRestOfAPartlyStreamedAnswerAsTheSameMessage()
    {
        var text = NewText();
        text.ObserveDraft("Hello");

        text.Reconcile(["Hello, world"]).ShouldBe([new TextChunk("m1", ", world")]);
    }

    [Fact]
    public void SendsAnAnswerNeverSeenAsADraftWhole()
    {
        var text = NewText();

        text.Reconcile(["Quick answer"]).ShouldBe([new TextChunk("m1", "Quick answer")]);
    }

    [Fact]
    public void SkipsADraftThatWasNeverStored()
    {
        var text = NewText();
        text.ObserveDraft("Let me check");
        text.ObserveDraft(null);
        text.ObserveDraft("The answer is 42");

        text.Reconcile(["The answer is 42."]).ShouldBe([new TextChunk("m2", ".")]);
    }

    [Fact]
    public void KeepsTheSpaceAStreamedPieceEndedWith()
    {
        var text = NewText();
        text.ObserveDraft("Hello ");

        text.Reconcile(["Hello from the model."]).ShouldBe([new TextChunk("m1", "from the model.")]);
    }

    [Fact]
    public void IgnoresWhitespaceTheHostTrimmed()
    {
        var text = NewText();
        text.ObserveDraft("Hello\n");

        text.Reconcile(["Hello"]).ShouldBeEmpty();
    }
}
