namespace AI.Acp.Agent;

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AI.Contracts.Runs;

/// <remarks>
/// Form schemas are flat objects of primitive properties, so each question becomes one property, or
/// two for a range and for options with a typed alternative. Properties are named by the question's
/// position (<c>q1</c>, <c>q2</c>, …): question ids are the model's and need not be valid keys.
/// </remarks>
public sealed class UserPromptForms : IUserPromptForms
{
    public JsonObject Request(string sessionId, UserPrompt prompt)
    {
        var properties = new JsonObject();
        for (var index = 0; index < prompt.Questions.Count; index++)
        {
            var question = prompt.Questions[index];
            var key = Key(index);
            var title = question.Label ?? question.Text;
            switch (Shape(question))
            {
                case Kind.Choice:
                    properties[key] = Property("string", title, question.Text, Labels(question));
                    if (question.AllowOther) properties[key + "_other"] = Property("string", "Other", "Your own answer instead of an option");
                    break;
                case Kind.Choices:
                    properties[key] = new JsonObject
                    {
                        ["type"] = "array", ["title"] = title, ["description"] = question.Text,
                        ["items"] = new JsonObject { ["type"] = "string", ["enum"] = Labels(question) }
                    };
                    break;
                case Kind.Number:
                    properties[key] = Number(title, question);
                    break;
                case Kind.Range:
                    properties[key + "_from"] = Number($"{title} (from)", question);
                    properties[key + "_to"] = Number($"{title} (to)", question);
                    break;
                default:
                    properties[key] = Property("string", title, question.PathKind is null ? question.Text
                        : $"{question.Text} ({(question.PathKind == "directories" ? "absolute paths, one per line" : "an absolute path")})");
                    break;
            }
        }

        return new JsonObject
        {
            ["sessionId"] = sessionId,
            ["mode"] = "form",
            ["message"] = prompt.Questions.Count == 1 ? prompt.Questions[0].Text : "The agent asks:",
            ["requestedSchema"] = new JsonObject { ["type"] = "object", ["properties"] = properties }
        };
    }

    public UserPromptResponse Response(UserPrompt prompt, JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("action", out var action) || action.GetString() != "accept")
            return new UserPromptResponse(prompt.Id, UserPromptOutcome.Dismissed, []);
        var content = result.TryGetProperty("content", out var filled) && filled.ValueKind == JsonValueKind.Object ? filled : default;
        var answers = new List<UserPromptAnswer>();
        for (var index = 0; index < prompt.Questions.Count; index++)
        {
            var question = prompt.Questions[index];
            var key = Key(index);
            var answer = Shape(question) switch
            {
                Kind.Choice => new UserPromptAnswer(question.Id, Positions(question, [Text(content, key)]), Text(content, key + "_other")),
                Kind.Choices => new UserPromptAnswer(question.Id, Positions(question, Texts(content, key)), null),
                Kind.Number => new UserPromptAnswer(question.Id, [], null, Values: Numbers(content, key)),
                Kind.Range => new UserPromptAnswer(question.Id, [], null, Values: [.. Numbers(content, key + "_from"), .. Numbers(content, key + "_to")]),
                Kind.Values => new UserPromptAnswer(question.Id, [], null, Values: Text(content, key) is { } value ? [value] : []),
                _ when question.PathKind == "directories" => new UserPromptAnswer(question.Id, [], null,
                    Paths: Text(content, key)?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? []),
                _ => new UserPromptAnswer(question.Id, [], Text(content, key))
            };
            answers.Add(answer);
        }

        return new UserPromptResponse(prompt.Id, UserPromptOutcome.Answered, answers);
    }

    private enum Kind { Choice, Choices, Number, Range, Values, Text }

    /// <summary>What a question asks for, as far as a flat form can ask it.</summary>
    private static Kind Shape(UserPromptQuestion question) => question.Input?.Kind switch
    {
        UserPromptInputKind.Number or UserPromptInputKind.Scale => Kind.Number,
        UserPromptInputKind.Range => Kind.Range,
        UserPromptInputKind.Color => Kind.Values,
        UserPromptInputKind.Text => Kind.Text,
        _ when question.PickerKind is not null => Kind.Values,
        _ when question.PathKind is not null || question.Options.Count == 0 => Kind.Text,
        _ when question.MultiSelect || question.Input?.Kind == UserPromptInputKind.Rank => Kind.Choices,
        _ => Kind.Choice
    };

    private static string Key(int index) => "q" + (index + 1).ToString(CultureInfo.InvariantCulture);

    private static JsonArray Labels(UserPromptQuestion question) => [.. question.Options.Select(option => (JsonNode?)option.Label)];

    private static JsonObject Property(string type, string title, string description, JsonArray? choices = null)
    {
        var property = new JsonObject { ["type"] = type, ["title"] = title, ["description"] = description };
        if (choices is not null) property["enum"] = choices;
        return property;
    }

    private static JsonObject Number(string title, UserPromptQuestion question)
    {
        var property = Property("number", title, question.Text);
        if (question.Input?.Min is { } min) property["minimum"] = min;
        if (question.Input?.Max is { } max) property["maximum"] = max;
        return property;
    }

    private static int[] Positions(UserPromptQuestion question, IEnumerable<string?> labels) =>
        [.. labels.OfType<string>()
            .Select(label => question.Options.ToList().FindIndex(option => option.Label == label))
            .Where(position => position >= 0)
            .Distinct()];

    private static string? Text(JsonElement content, string key) =>
        content.ValueKind == JsonValueKind.Object && content.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;

    private static IEnumerable<string?> Texts(JsonElement content, string key) =>
        content.ValueKind == JsonValueKind.Object && content.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString())
            : [];

    private static string[] Numbers(JsonElement content, string key) =>
        content.ValueKind == JsonValueKind.Object && content.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number
            ? [value.GetDouble().ToString(CultureInfo.InvariantCulture)]
            : [];
}
