namespace Instanslator.Core.Translation;

// The contract every translation engine implements. The app talks only to TranslationService,
// which talks only to these types, so adding an engine (Argos, a cloud API, a local LLM) means
// adding a project with one ITranslationEngine and one ITranslator — nothing here changes.

/// <summary>What a translator can do; the pipeline adapts to it.</summary>
[Flags]
public enum TranslatorCapabilities
{
    None = 0,

    /// <summary>Sends text off the machine (cloud engines). The app can warn or block.</summary>
    RequiresNetwork = 1 << 0,

    /// <summary>
    /// Translates whole passages well (LLMs). The pipeline then sends the text as one segment
    /// instead of splitting it into sentences first.
    /// </summary>
    UsesContext = 1 << 1,

    /// <summary>Can also look at the captured image (vision models). Reserved for later.</summary>
    AcceptsImages = 1 << 2,
}

/// <summary>
/// Speed/quality trade-off requested by the user. Each engine maps it to its own options
/// (Marian: int8 vs fp32 weights; an LLM: model size or effort).
/// </summary>
public enum TranslationQuality
{
    Fast,
    Accurate,
}

/// <summary>A model an engine can load: one translation direction.</summary>
/// <param name="EngineId">The <see cref="ITranslationEngine.Id"/> that loads it.</param>
/// <param name="ModelId">Where the model came from, e.g. "Helsinki-NLP/opus-mt-en-ru".</param>
/// <param name="Location">Folder holding the model files; null for models that are not files (cloud).</param>
public sealed record TranslationModel(string EngineId, string ModelId, LanguagePair Pair, string? Location);

/// <summary>
/// Input to a translator. A record rather than bare strings so new inputs (surrounding context,
/// the captured image, a glossary) can be added later without changing every engine.
/// </summary>
public sealed record TranslationRequest(IReadOnlyList<string> Segments);

public sealed record TranslatedSegment(string Source, string Text, TimeSpan Elapsed);

public sealed record TranslationResponse(TranslationModel Model, IReadOnlyList<TranslatedSegment> Segments)
{
    /// <summary>All segments joined for display, with spaces except in languages written without them.</summary>
    public string Text => string.Join(SegmentSeparator(Model.Pair.Target), Segments.Select(s => s.Text));

    private static string SegmentSeparator(string language) => language is "ja" or "zh" or "th" ? "" : " ";
}

/// <summary>A loaded model, ready to translate. Expensive to create; TranslationService caches it.</summary>
public interface ITranslator : IDisposable
{
    TranslationModel Model { get; }

    TranslatorCapabilities Capabilities { get; }

    /// <summary>Translates each segment. Must be safe to call from several threads at once.</summary>
    Task<TranslationResponse> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default);
}

/// <summary>One translation technology (e.g. Opus-MT via ONNX Runtime). Registered once at startup.</summary>
public interface ITranslationEngine
{
    /// <summary>Stable id, matched against the "engine" field of a model's manifest.json.</summary>
    string Id { get; }

    string DisplayName { get; }

    TranslatorCapabilities Capabilities { get; }

    /// <summary>
    /// Models that do not live in the models folder, such as language pairs a cloud service offers.
    /// File-based engines return none: their models are found by <see cref="ModelCatalog"/>.
    /// </summary>
    IEnumerable<TranslationModel> GetBuiltInModels() => [];

    ITranslator Load(TranslationModel model, TranslationQuality quality);
}
