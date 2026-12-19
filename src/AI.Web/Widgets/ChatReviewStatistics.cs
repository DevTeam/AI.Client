namespace AI.Web.Widgets;

using AI.Contracts.Chats;
using AI.Contracts.Resources;

/// <summary>A review of this chat, as the Reviews widget lists it.</summary>
/// <param name="Review">The stored review with its comments.</param>
/// <param name="OpenComments">Comments still to settle: every comment of a saved review, since the review itself records no resolved state.</param>
/// <param name="FilesWithoutComments">Files the review covers that nobody has commented on yet.</param>
public sealed record ChatReviewEntry(ChatReview Review, int OpenComments, int FilesWithoutComments)
{
    public ChatReviewKind Kind => Review.Kind;

    /// <summary>The comments of a review anchored to messages, counted the same way as a diff's.</summary>
    public int Comments => Review.MessageComments?.Count ?? Review.Comments.Count;

    public bool TouchesSourceMessage(Guid messageId) => Review.SourceMessageId == messageId;
}

/// <summary>
/// The named reviews of the open chat. A review is what the person saved to come back to: a set of
/// changed files with comments, or a stretch of the assistant's answer with comments on it. The
/// widget counts what is in them so an unfinished review is visible without opening it.
/// </summary>
/// <param name="Entries">The reviews in scope, most recently updated first.</param>
/// <param name="Files">Distinct files any review in scope covers.</param>
/// <param name="Comments">Comments any review in scope holds.</param>
/// <param name="Turns">How many turns the scope covers.</param>
/// <param name="TurnsWithReviews">Turns whose messages a review in scope was saved from.</param>
public sealed record ChatReviewStatistics(
    IReadOnlyList<ChatReviewEntry> Entries,
    int Files,
    int Comments,
    int Turns,
    int TurnsWithReviews)
{
    public static ChatReviewStatistics Empty { get; } = new([], 0, 0, 0, 0);

    public bool HasEntries => Entries.Count > 0;

    public int DiffReviews => Entries.Count(entry => entry.Kind == ChatReviewKind.Diff);

    public int MessageReviews => Entries.Count(entry => entry.Kind == ChatReviewKind.Message);

    public int FilesWithoutComments => Entries.Sum(entry => entry.FilesWithoutComments);
}

/// <summary>
/// Builds the review figures of the chat. Reviews are named chat resources, not messages: they are
/// listed for the whole chat, and the last-turn scope keeps the ones saved from the last turn, which
/// is the rule the other widgets use for anything anchored to a message.
/// </summary>
public interface IChatReviewStatisticsCalculator
{
    /// <param name="branch">The visible branch, root to leaf.</param>
    /// <param name="reviews">The chat's stored reviews.</param>
    /// <param name="scope">Whole chat or last turn.</param>
    ChatReviewStatistics Calculate(IReadOnlyList<ChatMessageView> branch, IReadOnlyList<ChatReview> reviews, ChatWidgetScope scope);
}

public sealed class ChatReviewStatisticsCalculator : IChatReviewStatisticsCalculator
{
    public ChatReviewStatistics Calculate(IReadOnlyList<ChatMessageView> branch, IReadOnlyList<ChatReview> reviews, ChatWidgetScope scope)
    {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(reviews);
        var (turns, turnOf) = SplitTurns(branch);
        if (turns.Count == 0) return ChatReviewStatistics.Empty;

        // A review whose source message is on another branch still belongs to the chat, so it stays
        // in the whole-chat list: the widget must not hide work the person saved.
        var inScope = reviews.DistinctBy(review => review.Id);
        if (scope == ChatWidgetScope.LastTurn)
        {
            inScope = inScope.Where(review =>
                turnOf.TryGetValue(review.SourceMessageId, out var turn) && turn == turns.Count);
        }

        var entries = inScope
            .OrderByDescending(review => review.UpdatedAt)
            .ThenBy(review => review.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(review => new ChatReviewEntry(review, review.MessageComments?.Count ?? review.Comments.Count,
                review.Files.Count(path => !(review.Comments.Any(comment => comment.Path == path)))))
            .ToArray();
        return new ChatReviewStatistics(entries,
            entries.SelectMany(entry => entry.Review.Files).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            entries.Sum(entry => entry.Comments),
            turns.Count,
            entries.Where(entry => turnOf.ContainsKey(entry.Review.SourceMessageId)).Select(entry => turnOf[entry.Review.SourceMessageId])
                .Distinct().Count());
    }

    // A turn starts at a person's message; whatever comes before the first one belongs to it.
    private static (List<List<ChatMessageView>> Turns, Dictionary<Guid, int> TurnOf) SplitTurns(IReadOnlyList<ChatMessageView> branch)
    {
        var turns = new List<List<ChatMessageView>>();
        var turnOf = new Dictionary<Guid, int>();
        foreach (var message in branch)
        {
            if (message.StartsTurn || turns.Count == 0) turns.Add([]);
            turns[^1].Add(message);
            turnOf[message.Id] = turns.Count;
        }
        return (turns, turnOf);
    }
}
