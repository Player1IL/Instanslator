using Instanslator.Core.Translation;

namespace Instanslator.Core.Tests.Translation;

/// <summary>
/// A stand-in engine: proves TranslationService works with any ITranslationEngine,
/// and records what the service asked of it.
/// </summary>
internal sealed class FakeEngine(
    string id,
    TranslatorCapabilities capabilities = TranslatorCapabilities.None,
    params TranslationModel[] builtInModels) : ITranslationEngine
{
    public string Id => id;

    public string DisplayName => $"Fake {id}";

    public TranslatorCapabilities Capabilities => capabilities;

    public List<FakeTranslator> Loaded { get; } = [];

    public IEnumerable<TranslationModel> GetBuiltInModels() => builtInModels;

    public ITranslator Load(TranslationModel model, TranslationQuality quality)
    {
        var translator = new FakeTranslator(model, capabilities, quality);
        Loaded.Add(translator);
        return translator;
    }
}

/// <summary>"Translates" by tagging each segment with the engine and quality: "[fake-a/Fast] text".</summary>
internal sealed class FakeTranslator(TranslationModel model, TranslatorCapabilities capabilities, TranslationQuality quality)
    : ITranslator
{
    public TranslationModel Model => model;

    public TranslatorCapabilities Capabilities => capabilities;

    public TranslationQuality Quality => quality;

    public List<TranslationRequest> Requests { get; } = [];

    public bool Disposed { get; private set; }

    public Task<TranslationResponse> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        var segments = request.Segments
            .Select(s => new TranslatedSegment(s, $"[{model.EngineId}/{quality}] {s}", TimeSpan.Zero))
            .ToList();
        return Task.FromResult(new TranslationResponse(model, segments));
    }

    public void Dispose() => Disposed = true;
}
