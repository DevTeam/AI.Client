namespace AI.Acp.Tests;

using System.Text.Json;
using AI.Acp.Agent;
using AI.Contracts.Runs;
using Shouldly;
using Xunit;

public sealed class UserPromptFormsTests
{
    private static readonly string[] Picked = ["b", "a"];

    private static UserPromptQuestion Question(string id, IReadOnlyList<string>? options = null, bool multiSelect = false,
        bool allowOther = false, string? pathKind = null, UserPromptInput? input = null) =>
        new(id, $"Question {id}?", null, [.. (options ?? []).Select(label => new UserPromptOption(label, null))], multiSelect, allowOther,
            pathKind, Input: input);

    private static UserPrompt Prompt(params UserPromptQuestion[] questions) => new(Guid.NewGuid(), questions, 0);

    private static JsonElement Accept(object content) =>
        JsonSerializer.SerializeToElement(new { action = "accept", content });

    [Fact]
    public void AsksEachQuestionAsAFlatProperty()
    {
        var prompt = Prompt(
            Question("color", ["Red", "Blue"], allowOther: true),
            Question("tags", ["a", "b"], multiSelect: true),
            Question("size", input: new UserPromptInput(UserPromptInputKind.Number, 1, 10)),
            Question("span", input: new UserPromptInput(UserPromptInputKind.Range)),
            Question("name"));

        var request = new UserPromptForms().Request("s1", prompt);

        request["sessionId"]!.GetValue<string>().ShouldBe("s1");
        request["mode"]!.GetValue<string>().ShouldBe("form");
        var properties = request["requestedSchema"]!["properties"]!.AsObject();
        properties.Select(property => property.Key).ShouldBe(["q1", "q1_other", "q2", "q3", "q4_from", "q4_to", "q5"]);
        properties["q1"]!["enum"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["Red", "Blue"]);
        properties["q2"]!["type"]!.GetValue<string>().ShouldBe("array");
        properties["q3"]!["maximum"]!.GetValue<double>().ShouldBe(10);
        properties["q5"]!["type"]!.GetValue<string>().ShouldBe("string");
    }

    [Fact]
    public void ReadsAnAcceptedFormBack()
    {
        var prompt = Prompt(
            Question("color", ["Red", "Blue"], allowOther: true),
            Question("tags", ["a", "b"], multiSelect: true),
            Question("size", input: new UserPromptInput(UserPromptInputKind.Number)),
            Question("span", input: new UserPromptInput(UserPromptInputKind.Range)),
            Question("dirs", pathKind: "directories"),
            Question("name"));

        var response = new UserPromptForms().Response(prompt, Accept(new Dictionary<string, object>
        {
            ["q1"] = "Blue", ["q1_other"] = "teal", ["q2"] = Picked, ["q3"] = 4, ["q4_from"] = 1, ["q4_to"] = 5,
            ["q5"] = "C:\\one\nC:\\two", ["q6"] = "Ann"
        }));

        response.Outcome.ShouldBe(UserPromptOutcome.Answered);
        var answers = response.Answers;
        answers[0].Selected.ShouldBe([1]);
        answers[0].Other.ShouldBe("teal");
        answers[1].Selected.ShouldBe([1, 0]);
        answers[2].Values.ShouldBe(["4"]);
        answers[3].Values.ShouldBe(["1", "5"]);
        answers[4].Paths.ShouldBe(["C:\\one", "C:\\two"]);
        answers[5].Other.ShouldBe("Ann");
    }

    [Theory]
    [InlineData("decline")]
    [InlineData("cancel")]
    public void DismissesAPromptTheClientDidNotAnswer(string action)
    {
        var prompt = Prompt(Question("color", ["Red"]));

        var response = new UserPromptForms().Response(prompt, JsonSerializer.SerializeToElement(new { action }));

        response.Outcome.ShouldBe(UserPromptOutcome.Dismissed);
        response.Answers.ShouldBeEmpty();
    }
}
