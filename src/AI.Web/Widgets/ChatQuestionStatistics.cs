namespace AI.Web.Widgets;

using System.Text.Json;
using AI.Contracts.Chats;
using AI.Contracts.Tools;

/// <summary>How a question put to the person ended.</summary>
public enum ChatQuestionOutcome
{
    /// <summary>The person answered: chose options, picked values or wrote text.</summary>
    Answered,

    /// <summary>The person left the question open and the assistant's default stood in for an answer.</summary>
    Assumed,

    /// <summary>The person closed the question without answering it and the run went on.</summary>
    Dismissed,

    /// <summary>The person refused to answer, so the action depending on the question did not run.</summary>
    Declined,

    /// <summary>Nobody answered in time; the card's default applied if it had one.</summary>
    Expired,

    /// <summary>The call is still waiting for the person.</summary>
    Pending,

    /// <summary>A reply is stored but cannot be read, as for history too old to parse.</summary>
    Unrecorded,
}

/// <summary>One question of one <c>ask_user</c> call, as the person saw it.</summary>
/// <param name="MessageId">The assistant message that asked; the transcript folds it into its tool group.</param>
/// <param name="AnswerMessageId">
/// The stored reply, drawn as the person's own bubble. It is the card the widget scrolls to,
/// because the asking message itself has no block of its own in a compact transcript.
/// </param>
/// <param name="Label">The question's short chip, when it has one.</param>
/// <param name="Question">The question as it was put, read from the call's own arguments.</param>
/// <param name="Answer">The reply as one line; empty when there was none or the person left it open.</param>
/// <param name="Remember">True when the person asked the assistant to remember the answer.</param>
/// <param name="IsPath">Whether the answer is picked paths or values, which read best in monospace.</param>
/// <param name="Turn">1-based turn of the visible branch the question was asked in.</param>
/// <param name="At">When the asking message was recorded.</param>
public sealed record ChatQuestionEntry(
    Guid MessageId,
    Guid? AnswerMessageId,
    string? Label,
    string Question,
    string Answer,
    ChatQuestionOutcome Outcome,
    bool Remember,
    bool IsPath,
    int Turn,
    DateTimeOffset At)
{
    /// <summary>The person answered on their own; a default that stood in is not their decision.</summary>
    public bool IsAnswered => Outcome == ChatQuestionOutcome.Answered;

    /// <summary>Where a row of the widget goes: the reply when one is stored, the asking message otherwise.</summary>
    public Guid TargetMessageId => AnswerMessageId ?? MessageId;
}

/// <summary>
/// Every question the chat put to the person on the visible branch. A question is a decision the
/// run could not make alone, so the list records what the work depended on: what was asked, what
/// came back, and — the part a transcript hides — where a default stood in and where a question
/// was never resolved.
/// </summary>
/// <param name="Entries">The questions in scope, oldest first.</param>
/// <param name="Calls">How many <c>ask_user</c> calls asked them, in scope.</param>
/// <param name="Turns">How many turns the scope covers.</param>
/// <param name="TurnsWithQuestions">Turns in which the person was asked something.</param>
public sealed record ChatQuestionStatistics(
    IReadOnlyList<ChatQuestionEntry> Entries,
    int Calls,
    int Turns,
    int TurnsWithQuestions)
{
    public static ChatQuestionStatistics Empty { get; } = new([], 0, 0, 0);

    public bool HasEntries => Entries.Count > 0;

    /// <summary>Questions the person answered on their own, not counting defaults.</summary>
    public int Answered => Entries.Count(entry => entry.IsAnswered);

    public int Assumed => Entries.Count(entry => entry.Outcome == ChatQuestionOutcome.Assumed);

    public int Remembered => Entries.Count(entry => entry.Remember);

    public int Count(ChatQuestionOutcome outcome) => Entries.Count(entry => entry.Outcome == outcome);

    /// <summary>Questions that decided nothing: closed without an answer, refused, expired, still waiting, or unreadable.</summary>
    public int Unresolved => Entries.Count(entry =>
        entry.Outcome is ChatQuestionOutcome.Dismissed or ChatQuestionOutcome.Declined or ChatQuestionOutcome.Expired
            or ChatQuestionOutcome.Pending or ChatQuestionOutcome.Unrecorded);
}

/// <summary>
/// Builds the question figures from the visible branch. Each question is paired with its reply
/// through the call id, and the reply itself is the one the Host read from the call and its result
/// and stored on the result message, so a dismissed question, a defaulted one and a remembered one
/// are all visible without the client parsing tool output.
/// </summary>
public interface IChatQuestionStatisticsCalculator
{
    /// <param name="branch">The visible branch, root to leaf.</param>
    /// <param name="scope">Whole chat or last turn.</param>
    /// <param name="isRunning">True while the last turn is still going: a call without a result is then waiting, not lost.</param>
    ChatQuestionStatistics Calculate(IReadOnlyList<ChatMessageView> branch, ChatWidgetScope scope, bool isRunning);
}

public sealed class ChatQuestionStatisticsCalculator : IChatQuestionStatisticsCalculator
{
    public ChatQuestionStatistics Calculate(IReadOnlyList<ChatMessageView> branch, ChatWidgetScope scope, bool isRunning)
    {
        ArgumentNullException.ThrowIfNull(branch);
        var (turns, turnOf) = SplitTurns(branch);
        if (turns.Count == 0) return ChatQuestionStatistics.Empty;

        var results = branch
            .Where(message => message.Role == "Tool" && message.ToolCallId is not null)
            .GroupBy(message => message.ToolCallId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

        var entries = new List<ChatQuestionEntry>();
        var calls = 0;
        foreach (var message in branch)
        {
            if (message.Role != "Assistant") continue;
            var turn = turnOf[message.Id];
            foreach (var call in message.ToolCalls ?? [])
            {
                if (!AskUserAnswers.IsAskUserCall(call.Name)) continue;
                results.TryGetValue(call.Id, out var result);
                // A call of the live turn that has no result yet is waiting for the person; the same
                // shape in a finished turn is a run that stopped, which the card records as such.
                var pending = result is null && isRunning && turn == turns.Count;
                var asked = Questions(call.Arguments);
                if (asked.Count == 0) asked.Add((null, call.Id));
                if (scope == ChatWidgetScope.LastTurn && turn != turns.Count) continue;
                calls++;
                var reply = result?.UserAnswer;
                for (var index = 0; index < asked.Count; index++)
                {
                    var (label, question) = asked[index];
                    var item = reply is not null && index < reply.Answers.Count ? reply.Answers[index] : null;
                    var outcome = OutcomeOf(reply, item, pending);
                    entries.Add(new ChatQuestionEntry(message.Id, result?.Id, label, question, item?.Answer ?? string.Empty, outcome,
                        item?.Remember ?? false, item?.IsPath ?? false, turn, message.CreatedAt));
                }
            }
        }

        return new ChatQuestionStatistics(entries, calls, turns.Count, entries.Select(entry => entry.Turn).Distinct().Count());
    }

    private static ChatQuestionOutcome OutcomeOf(AskUserAnswer? reply, AskUserAnswerItem? item, bool pending)
    {
        if (reply is null) return pending ? ChatQuestionOutcome.Pending : ChatQuestionOutcome.Unrecorded;
        return reply.Outcome switch
        {
            "answered" => item is { Assumed: true } ? ChatQuestionOutcome.Assumed : ChatQuestionOutcome.Answered,
            "dismissed" => ChatQuestionOutcome.Dismissed,
            "declined" => ChatQuestionOutcome.Declined,
            "expired" => ChatQuestionOutcome.Expired,
            _ => ChatQuestionOutcome.Unrecorded
        };
    }

    /// <summary>The questions the call asked, from its own arguments; a question without text keeps its label.</summary>
    private static List<(string? Label, string Question)> Questions(string arguments)
    {
        var questions = new List<(string?, string)>();
        if (string.IsNullOrWhiteSpace(arguments)) return questions;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("questions", out var asked)
                || asked.ValueKind != JsonValueKind.Array) return questions;
            foreach (var question in asked.EnumerateArray())
            {
                var label = Text(question, "label");
                questions.Add((label, Text(question, "text") ?? label ?? "Question"));
            }
        }
        catch (JsonException)
        {
            // Arguments the Host cannot parse were never shown to the person as questions.
        }
        return questions;
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var found)
            && found.ValueKind == JsonValueKind.String
            ? found.GetString()
            : null;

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
