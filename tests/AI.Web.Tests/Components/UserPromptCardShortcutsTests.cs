namespace AI.Web.Tests.Components;

using System.Reflection;
using AI.Contracts.Runs;
using AI.Web.Components;
using Shouldly;
using Xunit;

/// <summary>
/// The card's own <c>@onkeydown</c> hears a key only while the focus is inside the card, and a
/// question shown beside the chat never takes the focus. The document listener in
/// <c>js/userPromptKeys.js</c> hands the key over instead, through <see cref="UserPromptCard.OnPromptShortcut"/>,
/// which is what these tests exercise.
/// </summary>
public sealed class UserPromptCardShortcutsTests
{
    private static readonly UserPromptQuestion Question = new("go", "Apply the fix?", null,
        [new UserPromptOption("Yes", "Patch the file", true), new UserPromptOption("No", null),
            new UserPromptOption("Explain", null)], false, true);

    [Fact]
    public async Task ShouldSendTheOptionThatThePressedDigitNames()
    {
        var (card, sent) = Create(new UserPrompt(Guid.NewGuid(), [Question], 300, ReplyButtons: true));

        await card.OnPromptShortcut("3");

        sent.ShouldHaveSingleItem().Answers.ShouldHaveSingleItem().Selected.ShouldBe([2]);
    }

    [Fact]
    public async Task ShouldIgnoreADigitPastTheLastOption()
    {
        var (card, sent) = Create(new UserPrompt(Guid.NewGuid(), [Question], 300, ReplyButtons: true));

        await card.OnPromptShortcut("7");

        sent.ShouldBeEmpty();
    }

    /// <summary>A form is ticked by number in the question that holds the focus; a digit alone sends nothing.</summary>
    [Fact]
    public async Task ShouldNotSendAFormQuestionFromADigitAlone()
    {
        var (card, sent) = Create(new UserPrompt(Guid.NewGuid(), [Question], 300));

        await card.OnPromptShortcut("1");

        sent.ShouldBeEmpty();
    }

    /// <summary>
    /// A question waiting beside the chat takes the focus, so a keyboard and a screen reader find it.
    /// It does not take it from a half-written message, nor while it is about to send its own
    /// defaults — the focus is what pauses that countdown.
    /// </summary>
    [Theory]
    [InlineData("overlay", false, 30, true)]
    [InlineData("chat", false, 30, false)]
    [InlineData("overlay", true, 30, false)]
    public void ShouldClaimTheFocusOnlyForAnOverlayThatDoesNotSendItself(string presentation, bool submitDefaults, int timeout, bool expected)
    {
        var (card, _) = Create(new UserPrompt(Guid.NewGuid(), [Question], timeout, presentation, SubmitDefaults: submitDefaults));

        Claims(card).ShouldBe(expected);
    }

    private static bool Claims(UserPromptCard card) =>
        (bool)typeof(UserPromptCard).GetProperty("ClaimsFocus", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(card)!;

    /// <summary>
    /// The card without a browser or a renderer: its parameters and its initial state are set the way
    /// the renderer would set them, so the key path runs as it does in the page.
    /// </summary>
    private static (UserPromptCard Card, List<UserPromptResponse> Sent) Create(UserPrompt prompt)
    {
        var sent = new List<UserPromptResponse>();
        var card = new UserPromptCard();
        Set(card, nameof(UserPromptCard.Prompt), prompt);
        Set(card, nameof(UserPromptCard.OnAnswer), (Func<UserPromptResponse, Task<bool>>)(response =>
        {
            sent.Add(response);
            return Task.FromResult(true);
        }));
        typeof(UserPromptCard).GetMethod("OnParametersSet", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(card, null);
        return (card, sent);
    }

    private static void Set(UserPromptCard card, string parameter, object value) =>
        typeof(UserPromptCard).GetProperty(parameter, BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(card, value);
}
