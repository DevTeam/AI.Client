namespace AI.Acp.Agent;

/// <summary>A piece of answer text to send as <c>agent_message_chunk</c>.</summary>
public sealed record TextChunk(string MessageId, string Text);

/// <summary>
/// Turns what the Host shows of a turn into answer chunks, each piece of text sent once.
/// </summary>
/// <remarks>
/// While a model step runs, the Host publishes its prose as a growing draft
/// (<c>ChatRunSnapshot.DraftContent</c>); the growth is streamed as it comes. Snapshots are coalesced,
/// though, so a short step may finish between two of them and never be seen as a draft. When the
/// turn ends the assistant messages it stored are therefore reconciled with what was streamed: a
/// message that continues a streamed step sends only the rest, one nothing was streamed for is sent
/// whole. A draft that became nothing (a step that ended in a tool call without prose) simply
/// matches no message.
/// </remarks>
public sealed class TurnText(Func<string> newMessageId)
{
    private readonly List<Step> _closed = [];
    private Step? _open;

    public TurnText() : this(() => Guid.CreateVersion7().ToString())
    {
    }

    /// <summary>The draft of the step in flight as the latest snapshot shows it; null between steps.</summary>
    public IReadOnlyList<TextChunk> ObserveDraft(string? draft)
    {
        draft ??= string.Empty;
        if (_open is { } open && draft.StartsWith(open.Text, StringComparison.Ordinal))
        {
            if (draft.Length == open.Text.Length) return [];
            var growth = draft[open.Text.Length..];
            open.Text = draft;
            return [new TextChunk(open.Id, growth)];
        }

        // Anything else is a step that ended: an empty draft between steps, or the draft of the
        // next step already in place of the last one.
        Close();
        if (draft.Length == 0) return [];
        // A snapshot taken at the wrong moment can show no draft in the middle of a step; the same
        // step coming back is continued rather than sent again.
        if (_closed is [.., var last] && draft.StartsWith(last.Text, StringComparison.Ordinal))
        {
            _closed.RemoveAt(_closed.Count - 1);
            _open = last;
            return ObserveDraft(draft);
        }

        _open = new Step(newMessageId()) { Text = draft };
        return [new TextChunk(_open.Id, draft)];
    }

    /// <summary>The answer text of the assistant messages the turn stored, in order.</summary>
    public IReadOnlyList<TextChunk> Reconcile(IEnumerable<string> storedAnswers)
    {
        Close();
        var chunks = new List<TextChunk>();
        foreach (var answer in storedAnswers.Select(text => text.Trim()).Where(text => text.Length > 0))
        {
            var match = _closed.FindIndex(step => answer.StartsWith(step.Text.Trim(), StringComparison.Ordinal));
            if (match < 0)
            {
                chunks.Add(new TextChunk(newMessageId(), answer));
                continue;
            }

            // The stored answer is trimmed; the streamed text may end in whitespace the answer
            // still has inside it ("Hello " before "from"), or that the Host trimmed off.
            var step = _closed[match];
            var streamed = step.Text.TrimStart();
            var rest = answer.StartsWith(streamed, StringComparison.Ordinal)
                ? answer[streamed.Length..]
                : answer[streamed.TrimEnd().Length..];
            if (rest.Trim().Length > 0) chunks.Add(new TextChunk(step.Id, rest));
            // Steps before the match were drafts that were never stored, such as prose the model
            // dropped when it called a tool; they cannot match a later message.
            _closed.RemoveRange(0, match + 1);
        }

        return chunks;
    }

    private void Close()
    {
        if (_open is { Text.Length: > 0 } open) _closed.Add(open);
        _open = null;
    }

    private sealed class Step(string id)
    {
        public string Id { get; } = id;

        public string Text { get; set; } = string.Empty;
    }
}
