namespace AI.Web.Tests.Widgets;

using AI.Contracts.Chats;
using AI.Contracts.Resources;
using AI.Web.Widgets;
using Shouldly;
using Xunit;

public class ChatReviewStatisticsCalculatorTests
{
    private readonly ChatReviewStatisticsCalculator _calculator = new();
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ShouldCountFilesAndCommentsOfEachReview()
    {
        var message = Assistant();
        var review = DiffReview("Drawer", message.Id, ["a.cs", "b.cs"], Comment("a.cs"), Comment("a.cs"));

        var stats = _calculator.Calculate([User(), message], [review], ChatWidgetScope.Chat);

        var entry = stats.Entries.ShouldHaveSingleItem();
        entry.Comments.ShouldBe(2);
        entry.FilesWithoutComments.ShouldBe(1);
        (stats.Files, stats.Comments).ShouldBe((2, 2));
        stats.DiffReviews.ShouldBe(1);
        stats.MessageReviews.ShouldBe(0);
    }

    [Fact]
    public void ShouldOrderReviewsByTheirLastChange()
    {
        var message = Assistant();
        var older = DiffReviewAt("Older", message.Id, ["a.cs"], T0);
        var newer = DiffReviewAt("Newer", message.Id, ["b.cs"], T0.AddHours(1));

        var stats = _calculator.Calculate([User(), message], [older, newer], ChatWidgetScope.Chat);

        stats.Entries.Select(entry => entry.Review.Name).ShouldBe(["Newer", "Older"]);
    }

    [Fact]
    public void ShouldKeepOnlyReviewsSavedFromTheLastTurn()
    {
        var firstAnswer = Assistant();
        var secondAnswer = Assistant();
        var fromFirst = DiffReview("First", firstAnswer.Id, ["a.cs"]);
        var fromSecond = MessageReview("Second", secondAnswer.Id, "quoted");

        var stats = _calculator.Calculate([User(), firstAnswer, User(), secondAnswer], [fromFirst, fromSecond],
            ChatWidgetScope.LastTurn);

        stats.Entries.ShouldHaveSingleItem().Review.Name.ShouldBe("Second");
        stats.MessageReviews.ShouldBe(1);
        stats.TurnsWithReviews.ShouldBe(1);
    }

    [Fact]
    public void ShouldKeepAWholeChatReviewWhoseMessageLiesOnAnotherBranch()
    {
        var elsewhere = DiffReview("Elsewhere", Guid.NewGuid(), ["a.cs"]);

        var stats = _calculator.Calculate([User(), Assistant()], [elsewhere], ChatWidgetScope.Chat);

        stats.Entries.ShouldHaveSingleItem().Review.Name.ShouldBe("Elsewhere");
        stats.TurnsWithReviews.ShouldBe(0);
    }

    [Fact]
    public void ShouldCountAReviewsMessageCommentsLikeADiff()
    {
        var message = Assistant();
        var review = MessageReview("Answer", message.Id, "text", "more");

        var stats = _calculator.Calculate([User(), message], [review], ChatWidgetScope.Chat);

        stats.Comments.ShouldBe(2);
        stats.Entries.ShouldHaveSingleItem().FilesWithoutComments.ShouldBe(0);
        stats.Files.ShouldBe(0);
    }

    private static ChatMessageView User() => new(Guid.NewGuid(), null, "User", "text", T0);

    private static ChatMessageView Assistant() => new(Guid.NewGuid(), null, "Assistant", "text", T0);

    private static ReviewComment Comment(string path) =>
        new(Guid.NewGuid(), path, 1, 2, 1, 2, "Why?");

    private static ChatReview DiffReview(string name, Guid sourceMessageId, IReadOnlyList<string> files,
        params ReviewComment[] comments) =>
        DiffReviewAt(name, sourceMessageId, files, T0, comments);

    private static ChatReview DiffReviewAt(string name, Guid sourceMessageId, IReadOnlyList<string> files,
        DateTimeOffset updated, params ReviewComment[] comments) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), name, sourceMessageId, T0, files, comments,
            T0, updated, 1);

    private static ChatReview MessageReview(string name, Guid sourceMessageId, params string[] quotes) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), name, sourceMessageId, T0, [], [],
            T0, T0, 1, ChatReviewKind.Message,
            quotes.Select((quote, index) => new MessageReviewComment(Guid.NewGuid(), index * 10, index * 10 + 4, quote, "Careful"))
                .ToArray());
}
