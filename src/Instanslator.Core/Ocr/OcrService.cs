using Instanslator.Core.Imaging;

namespace Instanslator.Core.Ocr;

public sealed class OcrServiceOptions
{
    /// <summary>
    /// Engine ids in order of preference, for languages several engines can read.
    /// Engines not listed come after, in registration order.
    /// </summary>
    public IReadOnlyList<string> EnginePreference { get; init; } = [];
}

public sealed class OcrNotAvailableException(string language, string message) : Exception(message)
{
    public string Language { get; } = language;
}

/// <summary>The entry point for OCR: picks an engine that can read the requested language.</summary>
public sealed class OcrService : IDisposable
{
    private readonly List<IOcrEngine> _engines;
    private readonly OcrServiceOptions _options;

    /// <param name="engines">The service takes ownership and disposes them.</param>
    public OcrService(IEnumerable<IOcrEngine> engines, OcrServiceOptions? options = null)
    {
        _engines = [.. engines];
        _options = options ?? new OcrServiceOptions();

        var duplicate = _engines.GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"Two OCR engines share the id '{duplicate.Key}'.", nameof(engines));
        }
    }

    public IReadOnlyList<IOcrEngine> Engines => _engines;

    public IReadOnlyList<string> AvailableLanguages =>
        [.. _engines.SelectMany(e => e.Languages).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)];

    /// <param name="engineId">Use this engine instead of choosing one (it must read the language).</param>
    public IOcrEngine GetEngine(string language, string? engineId = null)
    {
        var candidates = _engines.Where(e => e.Languages.Contains(language, StringComparer.OrdinalIgnoreCase));
        if (engineId is not null)
        {
            candidates = candidates.Where(e => string.Equals(e.Id, engineId, StringComparison.OrdinalIgnoreCase));
        }

        var engine = candidates.OrderBy(e => PreferenceRank(e.Id)).FirstOrDefault();
        if (engine is not null)
        {
            return engine;
        }

        var available = AvailableLanguages;
        var who = engineId is null ? "No OCR engine" : $"OCR engine '{engineId}'";
        throw new OcrNotAvailableException(
            language,
            $"{who} can read '{language}'. Languages available: {(available.Count == 0 ? "none" : string.Join(", ", available))}.");
    }

    public Task<OcrResult> RecognizeAsync(
        PixelImage image,
        string language,
        CancellationToken cancellationToken = default,
        string? engineId = null) =>
        GetEngine(language, engineId).RecognizeAsync(new OcrRequest(image, language), cancellationToken);

    public void Dispose()
    {
        foreach (var engine in _engines)
        {
            engine.Dispose();
        }
    }

    private int PreferenceRank(string engineId)
    {
        for (int i = 0; i < _options.EnginePreference.Count; i++)
        {
            if (string.Equals(_options.EnginePreference[i], engineId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return _options.EnginePreference.Count + _engines.FindIndex(e => string.Equals(e.Id, engineId, StringComparison.OrdinalIgnoreCase));
    }
}
