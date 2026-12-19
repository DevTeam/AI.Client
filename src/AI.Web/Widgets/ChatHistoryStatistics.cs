namespace AI.Web.Widgets;

using AI.Contracts.Chats;

/// <summary>One summary that stands in for earlier messages of the visible branch.</summary>
/// <param name="Checkpoint">The stored summary, as the Host keeps it.</param>
/// <param name="Turn">The 1-based number of the turn the covered message falls in, on the visible branch.</param>
/// <param name="IsActive">
/// True for the summary the model's view of the branch starts from: of the summaries on the path,
/// the one whose covered message is deepest.
/// </param>
/// <param name="Compression">
/// Source characters divided by summary characters, so 4 means the summary is a quarter of what it
/// replaced. Null when the summary is empty and nothing can be divided.
/// </param>
public sealed record ChatHistoryEntry(
    HistoryCheckpoint Checkpoint,
    int Turn,
    bool IsActive,
    double? Compression)
{
    public HistoryCheckpointOrigin Origin => Checkpoint.Origin;
}

/// <summary>
/// The summaries that shape what the model reads on the visible branch. Unexpectedly, a summary is
/// not tied to a turn: it covers every message up to one, so it applies to every branch whose path
/// passes through that message, and a fork taken before it keeps the full history. That is why the
/// list is filtered by the path rather than by time.
/// </summary>
/// <param name="Entries">The summaries on the visible branch, oldest first.</param>
/// <param name="Active">The summary the model's view starts from, or null when the branch is read whole.</param>
/// <param name="Turns">How many turns the selected scope covers.</param>
/// <param name="SourceCharacters">Characters of everything the summaries in scope replaced, summed.</param>
/// <param name="SummaryCharacters">Characters of the summaries in scope, summed.</param>
public sealed record ChatHistoryStatistics(
    IReadOnlyList<ChatHistoryEntry> Entries,
    ChatHistoryEntry? Active,
    int Turns,
    long SourceCharacters,
    long SummaryCharacters)
{
    public static ChatHistoryStatistics Empty { get; } = new([], null, 0, 0, 0);

    public bool HasEntries => Entries.Count > 0;

    /// <summary>Messages the active summary replaces, counting an earlier summary as one message.</summary>
    public int CoveredMessages => Active?.Checkpoint.CoveredMessages ?? 0;

    public int Manual => Entries.Count(entry => entry.Origin == HistoryCheckpointOrigin.Manual);

    public int ByModel => Entries.Count(entry => entry.Origin == HistoryCheckpointOrigin.Model);

    public int Automatic => Entries.Count(entry => entry.Origin == HistoryCheckpointOrigin.Automatic);

    /// <summary>Source characters over summary characters for everything in scope; null when nothing was summarized.</summary>
    public double? Compression => SummaryCharacters > 0 ? SourceCharacters / (double)SummaryCharacters : null;
}

/// <summary>Builds the summary figures of the visible branch from the chat's stored summaries.</summary>
public interface IChatHistoryStatisticsCalculator
{
    /// <param name="branch">The visible branch, root to leaf.</param>
    /// <param name="checkpoints">Every summary stored for the chat, in any order.</param>
    /// <param name="scope">Whole chat or last turn.</param>
    ChatHistoryStatistics Calculate(IReadOnlyList<ChatMessageView> branch, IReadOnlyList<HistoryCheckpoint> checkpoints,
        ChatWidgetScope scope);
}

/// <summary>
/// Selects the summaries that apply to the visible branch. A summary applies when the message it
/// covers is on the path being read; the deepest such message is the one the model's history starts
/// from, the same rule the Usage widget uses for its Undo button, so the two can never disagree.
/// </summary>
public sealed class ChatHistoryStatisticsCalculator : IChatHistoryStatisticsCalculator
{
    public ChatHistoryStatistics Calculate(IReadOnlyList<ChatMessageView> branch, IReadOnlyList<HistoryCheckpoint> checkpoints,
        ChatWidgetScope scope)
    {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(checkpoints);
        var turns = SplitTurns(branch);
        if (turns.Count == 0) return ChatHistoryStatistics.Empty;

        var position = new Dictionary<Guid, int>();
        var turnOf = new Dictionary<Guid, int>();
        var index = 0;
        for (var turn = 0; turn < turns.Count; turn++)
        {
            foreach (var message in turns[turn])
            {
                position[message.Id] = index++;
                turnOf[message.Id] = turn + 1;
            }
        }

        // A summary of a message this branch does not pass through — a fork taken before it — is
        // not part of what the model reads here.
        var onPath = checkpoints
            .Where(checkpoint => position.ContainsKey(checkpoint.UpToMessageId))
            .DistinctBy(checkpoint => checkpoint.Id)
            .OrderBy(checkpoint => position[checkpoint.UpToMessageId])
            .ThenBy(checkpoint => checkpoint.CreatedAt)
            .ToArray();
        if (scope == ChatWidgetScope.LastTurn)
            onPath = onPath.Where(checkpoint => turnOf[checkpoint.UpToMessageId] == turns.Count).ToArray();

        var activeId = Active(checkpoints, position);
        var entries = onPath.Select(checkpoint => new ChatHistoryEntry(checkpoint, turnOf[checkpoint.UpToMessageId],
            checkpoint.Id == activeId,
            checkpoint.Summary.Length > 0 ? checkpoint.SourceCharacters / (double)checkpoint.Summary.Length : null)).ToArray();
        return new ChatHistoryStatistics(entries, entries.FirstOrDefault(entry => entry.IsActive), turns.Count,
            entries.Sum(entry => entry.Checkpoint.SourceCharacters), entries.Sum(entry => entry.Checkpoint.Summary.Length));
    }

    /// <summary>
    /// The summary the model's view starts from on this path, counted over every stored summary:
    /// narrowing the list to the last turn must not turn a summary of an earlier turn into none.
    /// </summary>
    private static Guid? Active(IReadOnlyList<HistoryCheckpoint> checkpoints, Dictionary<Guid, int> position)
    {
        HistoryCheckpoint? deepest = null;
        foreach (var checkpoint in checkpoints)
        {
            if (!position.TryGetValue(checkpoint.UpToMessageId, out var at)) continue;
            if (deepest is null || at > position[deepest.UpToMessageId]
                || at == position[deepest.UpToMessageId] && checkpoint.CreatedAt > deepest.CreatedAt)
                deepest = checkpoint;
        }
        return deepest?.Id;
    }

    // A turn starts at a person's message; whatever comes before the first one belongs to it.
    private static List<List<ChatMessageView>> SplitTurns(IReadOnlyList<ChatMessageView> branch)
    {
        var turns = new List<List<ChatMessageView>>();
        foreach (var message in branch)
        {
            if (message.StartsTurn || turns.Count == 0) turns.Add([]);
            turns[^1].Add(message);
        }
        return turns;
    }
}
