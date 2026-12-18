using Instanslator.Core.Translation;

namespace Instanslator.Translation.Marian;

public sealed class MarianEngineOptions
{
    /// <summary>Beam count for every model; null uses each model's generation_config.json (4 for Opus-MT). 1 is greedy.</summary>
    public int? NumBeams { get; init; }
}

/// <summary>
/// Opus-MT (Marian) models exported with tools/model-export, run with ONNX Runtime on the CPU.
/// A model folder belongs to this engine when its manifest.json says "engine": "marian-onnx".
/// </summary>
public sealed class MarianEngine(MarianEngineOptions? options = null) : ITranslationEngine
{
    private readonly MarianEngineOptions _options = options ?? new MarianEngineOptions();

    public const string EngineId = "marian-onnx";

    public string Id => EngineId;

    public string DisplayName => "Opus-MT (ONNX Runtime, offline)";

    public TranslatorCapabilities Capabilities => TranslatorCapabilities.None;

    public ITranslator Load(TranslationModel model, TranslationQuality quality)
    {
        if (model.Location is null)
        {
            throw new ArgumentException($"Model '{model.ModelId}' has no folder.", nameof(model));
        }

        var translator = MarianTranslator.Load(model, MarianTranslator.PickVariant(model.Location, quality), _options.NumBeams);
        translator.WarmUp();
        return translator;
    }
}
