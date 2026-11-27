namespace AI.Application.Tests.Schemas;

using System.Reflection;
using System.Text.Json;
using AI.Application.Schemas;
using Json.Schema;
using Shouldly;
using Xunit;

public class JsonSchemaCacheTests
{
    /// <summary>A tool schema as an MCP server writes it: unlabelled, with an extension annotation.</summary>
    private const string ServerSchema = """
        {"type":"object","properties":{"path":{"type":"string","x-mcp-header":"Path"}},"required":["path"]}
        """;

    /// <summary>A schema as the product itself writes it, for a skill's parameters.</summary>
    private const string SkillSchema = """
        {"type":"object","properties":{"chat_id":{"oneOf":[{"const":"current"},{"type":"string","format":"uuid"}]}},
         "required":["chat_id"],"additionalProperties":false}
        """;

    private static readonly EvaluationOptions ListOutput = new() { OutputFormat = OutputFormat.List };

    [Fact]
    public void ShouldAnswerTheSameInstanceForTheSameDocument()
    {
        var cache = new JsonSchemaCache();

        var first = cache.GetOrBuildServerSchema(JsonElement.Parse(ServerSchema));
        var second = cache.GetOrBuildServerSchema(JsonElement.Parse(ServerSchema));

        first.ShouldBeSameAs(second);
        cache.Count.ShouldBe(1);
    }

    /// <summary>
    /// The leak this cache exists for: a build lands in the registry of its build options, and the
    /// default options use the process-wide one, so a schema built per call stayed there forever.
    /// </summary>
    [Fact]
    public void ShouldNotRegisterBuiltSchemasInTheGlobalRegistry()
    {
        var cache = new JsonSchemaCache();
        var before = GlobalRegistrationCount();
        for (var i = 0; i < 200; i++)
            _ = cache.GetOrBuildServerSchema(JsonElement.Parse(Server("call " + i)));

        cache.Count.ShouldBe(200);
        GlobalRegistrationCount().ShouldBe(before);
    }

    [Fact]
    public void ShouldKeepUnknownKeywordsOfAServerSchema()
    {
        var cache = new JsonSchemaCache();

        var valid = cache.GetOrBuildServerSchema(JsonElement.Parse(ServerSchema))
            .Evaluate(JsonElement.Parse("""{"path":"C:\\file.txt"}"""), ListOutput);

        valid.IsValid.ShouldBeTrue();
    }

    /// <summary>
    /// A skill schema is written by the product, so it is read strictly: an unknown keyword is a
    /// mistake the author must see rather than an annotation to keep.
    /// </summary>
    [Fact]
    public void ShouldRejectAnUnknownKeywordInAProductSchema() =>
        Should.Throw<JsonSchemaException>(() =>
            new JsonSchemaCache().GetOrBuild(JsonElement.Parse("""{"path":{"type":"string"}}""")));

    [Fact]
    public void ShouldCheckTheDeclaredFormatOfAProductSchema()
    {
        var schema = new JsonSchemaCache().GetOrBuild(JsonElement.Parse(SkillSchema));

        schema.Evaluate(JsonElement.Parse("""{"chat_id":"not-a-guid"}"""), ListOutput).IsValid.ShouldBeFalse();
        schema.Evaluate(JsonElement.Parse("""{"chat_id":"current"}"""), ListOutput).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void ShouldStartAFreshFillingBeyondTheLimit()
    {
        var cache = new JsonSchemaCache();
        for (var i = 0; i <= JsonSchemaCache.MaximumSchemas; i++)
            _ = cache.GetOrBuildServerSchema(JsonElement.Parse(Server("schema " + i)));

        // The last filling began empty, so it holds one schema rather than the previous 2048.
        cache.Count.ShouldBe(1);
    }

    private static string Server(string description) =>
        "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"}},\"description\":\"" + description + "\"}";

    /// <summary>
    /// How many documents the process-wide registry holds. It has no public count, so the private
    /// store behind <see cref="SchemaRegistry.Global"/> is read directly.
    /// </summary>
    private static int GlobalRegistrationCount()
    {
        var registry = typeof(SchemaRegistry).GetProperty("Global", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var field = registry.GetType().GetField("_registered", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("The global registry no longer keeps a '_registered' store; adjust this check.");
        return field.GetValue(registry) is System.Collections.ICollection collection
            ? collection.Count
            : throw new InvalidOperationException("The global registry store is no longer countable; adjust this check.");
    }
}
