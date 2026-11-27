namespace AI.Application.Schemas;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Json.Schema;

/// <summary>
/// The built form of a JSON Schema, once per document text.
/// </summary>
/// <remarks>
/// <see cref="JsonSchema.Build(JsonElement, BuildOptions, Uri)"/> does not only parse: it registers
/// the result with the schema registry of its build options, and the default options register with
/// the process-wide <see cref="SchemaRegistry.Global"/>. A schema that names no <c>$id</c> is given a
/// fresh URI on every build, so a build performed per call — an MCP session validates every tool
/// argument and every tool result this way — adds a registration that is never removed. A profile of
/// a long-running Desktop showed over 1.5 million retained keyword nodes from exactly this, which is
/// why the built schemas are memoised here and kept in a registry of the cache's own.
/// </remarks>
public interface IJsonSchemaCache
{
    /// <summary>
    /// The built schema for <paramref name="schema"/> when the product itself wrote the document, as
    /// for a skill: a keyword it does not know is an error. The same document text always answers with
    /// the same instance, so a caller may evaluate it on any thread — an evaluation keeps its state in
    /// a context of its own and only reads the schema.
    /// </summary>
    JsonSchema GetOrBuild(JsonElement schema);

    /// <summary>
    /// The built schema for <paramref name="schema"/> when an MCP server wrote the document. Such a
    /// schema may carry extension annotations, so unknown keywords are kept rather than rejected.
    /// </summary>
    JsonSchema GetOrBuildServerSchema(JsonElement schema);
}

/// <inheritdoc />
public sealed class JsonSchemaCache : IJsonSchemaCache
{
    /// <summary>
    /// Documents held per dialect at once. A tool list that keeps changing — a server restarted with
    /// other arguments, a skill edited repeatedly — would otherwise grow without end, so past this
    /// many schemas a filling starts over with a registry of its own; documents of the previous
    /// filling stay alive only for the sessions already using them.
    /// </summary>
    public const int MaximumSchemas = 2_048;

    private readonly object _gate = new();
    private Filling _product = Filling.Start(allowUnknownKeywords: false);
    private Filling _server = Filling.Start(allowUnknownKeywords: true);

    public int Count
    {
        get
        {
            lock (_gate) return _product.Schemas.Count + _server.Schemas.Count;
        }
    }

    public JsonSchema GetOrBuild(JsonElement schema)
    {
        lock (_gate) return Get(ref _product, schema);
    }

    public JsonSchema GetOrBuildServerSchema(JsonElement schema)
    {
        lock (_gate) return Get(ref _server, schema);
    }

    private static JsonSchema Get(ref Filling filling, JsonElement schema)
    {
        var text = schema.GetRawText();
        if (filling.Schemas.TryGetValue(text, out var cached)) return cached;
        var built = JsonSchema.Build(schema, filling.Options, BaseUri(text));
        if (filling.Schemas.Count >= MaximumSchemas) filling = Filling.Start(filling.AllowUnknownKeywords);
        filling.Schemas[text] = built;
        return built;
    }

    /// <summary>
    /// The identity a schema is registered under. Derived from the document text rather than
    /// generated, so one schema keeps one registration for the life of the cache and two different
    /// schemas cannot claim the same one. Nothing outside the cache resolves against it: a tool or
    /// skill schema carries its references inside itself.
    /// </summary>
    private static Uri BaseUri(string text) =>
        new("urn:ai-client:schema:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));

    /// <summary>One filling of the cache, with the registry its schemas were registered in.</summary>
    private sealed record Filling(Dictionary<string, JsonSchema> Schemas, bool AllowUnknownKeywords, BuildOptions Options)
    {
        public static Filling Start(bool allowUnknownKeywords) =>
            new(new Dictionary<string, JsonSchema>(StringComparer.Ordinal), allowUnknownKeywords,
                JsonSchemas.Options(new SchemaRegistry(), allowUnknownKeywords));
    }
}

/// <summary>
/// How the product reads a JSON Schema document it did not write itself.
/// </summary>
public static class JsonSchemas
{
    /// <summary>
    /// Build options for one schema that is needed once — a skill's result, say — and then only
    /// evaluated. The registry is private to the build, so the schema is not left registered in
    /// <see cref="SchemaRegistry.Global"/> for the rest of the process's life.
    /// </summary>
    public static BuildOptions Isolated() => Options(new SchemaRegistry(), allowUnknownKeywords: false);

    /// <summary>
    /// The build options of one generation of a cache. <paramref name="allowUnknownKeywords"/> is set
    /// only for schemas of an MCP server, which may carry annotations such as <c>x-mcp-header</c> that
    /// change no validation but must not be rejected either. A schema of the product keeps the dialect
    /// the library reads an unlabelled document with, where an unknown keyword is an error and a
    /// <c>format</c> is checked — a skill relies on both.
    /// </summary>
    public static BuildOptions Options(SchemaRegistry registry, bool allowUnknownKeywords) => new()
    {
        Dialect = allowUnknownKeywords
            ? Dialect.Draft202012.With([], allowUnknownKeywords: true)
            : BuildOptions.Default.Dialect,
        SchemaRegistry = registry
    };
}
