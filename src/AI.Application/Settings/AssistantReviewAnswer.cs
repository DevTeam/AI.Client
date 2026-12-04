namespace AI.Application.Settings;

using System.Text.Json;

/// <summary>
/// The proposals of one assistant review, read from whatever the model actually answered.
/// </summary>
/// <remarks>
/// The review skill asks for a JSON object, and the model usually complies — but it also wraps that
/// object in a Markdown fence or introduces it with a sentence. Reading only the raw text threw those
/// answers away, so a review that produced a perfectly good suggestion ended with no card at all.
/// </remarks>
public interface IAssistantReviewAnswer
{
    AssistantReviewReply? Read(string answer);
}

public sealed class AssistantReviewAnswer : IAssistantReviewAnswer
{
    public const int TitleLimit = 120;
    public const int MessageLimit = 1_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The answer's proposals, with the text a card can show; null when the answer holds no JSON
    /// object the Host can read. A proposal without a title or a message is dropped, because the
    /// card has nothing to say for it.
    /// </summary>
    public AssistantReviewReply? Read(string answer)
    {
        foreach (var (start, end) in ObjectRanges(answer))
        {
            try
            {
                var reply = JsonSerializer.Deserialize<AssistantReviewReply>(answer.AsSpan(start, end - start), Json);
                if (reply?.Suggestions is { } suggestions)
                    return reply with { Suggestions = suggestions.Select(Normalize).OfType<AssistantReviewProposal>().ToArray() };
            }
            catch (JsonException)
            {
                // The introduction may contain braces of its own.
            }
        }
        return null;
    }

    // The first complete JSON object of the text: a fence, an introduction or a closing remark
    // around it are not part of it. Braces inside strings do not count, so a message that quotes one
    // does not end the object early.
    private static IEnumerable<(int Start, int End)> ObjectRanges(string answer)
    {
        var start = 0;
        var depth = 0;
        var inString = false;
        for (var index = 0; index < answer.Length; index++)
        {
            var character = answer[index];
            if (depth == 0)
            {
                if (character == '{')
                {
                    start = index;
                    depth = 1;
                }
                continue;
            }
            if (inString)
            {
                if (character == '\\') index++;
                else if (character == '"') inString = false;
                continue;
            }
            switch (character)
            {
                case '"': inString = true; break;
                case '{': depth++; break;
                case '}' when --depth == 0: yield return (start, index + 1); break;
            }
        }
    }

    internal static AssistantReviewProposal? Normalize(AssistantReviewProposal? proposal)
    {
        if (proposal is null) return null;
        var title = Clamp(proposal.Title?.Trim(), TitleLimit);
        // A long explanation is shortened, not discarded: the card is the only place the person
        // learns about this observation, and losing the whole card over its length repeats the
        // very failure this class exists to avoid.
        var message = Clamp(proposal.Message?.Trim(), MessageLimit);
        return string.IsNullOrEmpty(title) || string.IsNullOrEmpty(message)
            ? null
            : proposal with { Title = title, Message = message };
    }

    private static string? Clamp(string? text, int limit)
    {
        if (text is null || text.Length <= limit) return text;
        var end = limit - 1;
        var cut = text.LastIndexOf(' ', end);
        if (cut > limit / 2) end = cut;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end].TrimEnd() + "…";
    }
}

public sealed record AssistantReviewReply(AssistantReviewProposal?[]? Suggestions);

public sealed record AssistantReviewProposal(Guid ObservationId, string? Title, string? Message, string? Action);
