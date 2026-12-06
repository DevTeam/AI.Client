namespace AI.Infrastructure.Chat;

using AI.Application.Chat;
using Microsoft.ML.Tokenizers;

/// <summary>Offline model tokenizers with shared vocabularies and bounded model-name lookup.</summary>
/// <remarks>
/// A model the packaged vocabularies name is counted exactly. Every other model, and provider aliases
/// such as a prefixed deployment name, are counted with the modern BPE vocabulary instead of raw UTF-8
/// bytes: dividing bytes by two overstated Latin text about twice and pushed every run into its compact
/// prompt. The count stays an estimate, and the observed-usage calibration still protects it.
/// </remarks>
public sealed class ContextTextTokenizer : IContextTextTokenizer
{
    private const int MaximumModels = 128;

    /// <summary>
    /// The vocabulary of an unrecognized model. Cl100k was the encoder of GPT-3.5 and GPT-4, while
    /// current providers ship vocabulary closer to o200k_base.
    /// </summary>
    public const string FallbackEncoding = "o200k_base";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Lazy<TiktokenTokenizer?>> _models = new(StringComparer.Ordinal);

    public bool TryCount(string? model, string text, out long tokens)
    {
        tokens = 0;
        if (string.IsNullOrWhiteSpace(model)) return false;
        Lazy<TiktokenTokenizer?> tokenizer;
        lock (_gate)
        {
            if (!_models.TryGetValue(model, out tokenizer!))
            {
                if (_models.Count >= MaximumModels) _models.Remove(_models.Keys.First());
                tokenizer = new Lazy<TiktokenTokenizer?>(() => Create(model));
                _models.Add(model, tokenizer);
            }
        }
        if (tokenizer.Value is not { } known) return false;
        tokens = known.CountTokens(text);
        return true;
    }

    private static TiktokenTokenizer? Create(string model) =>
        // A name the vocabularies know, then the fallback vocabulary.
        TryCreate(() => TiktokenTokenizer.CreateForModel(model))
        ?? TryCreate(() => TiktokenTokenizer.CreateForEncoding(FallbackEncoding));

    private static TiktokenTokenizer? TryCreate(Func<TiktokenTokenizer?> create)
    {
        try { return create(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException
            or FileNotFoundException or FileLoadException or IOException)
        {
            // An unavailable vocabulary leaves the conservative UTF-8 estimate in place.
            return null;
        }
    }
}
