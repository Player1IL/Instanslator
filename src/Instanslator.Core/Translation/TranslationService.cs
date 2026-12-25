using Instanslator.Core.Text;

namespace Instanslator.Core.Translation;

public sealed class TranslationServiceOptions
{
    /// <summary>
    /// Engine ids in order of preference, for when several engines can translate the same pair.
    /// Engines not listed come after, in registration order.
    /// </summary>
    public IReadOnlyList<string> EnginePreference { get; init; } = [];

    public TranslationQuality Quality { get; init; } = TranslationQuality.Fast;
}

public sealed class TranslatorNotFoundException(LanguagePair pair, IReadOnlyList<LanguagePair> available)
    : Exception($"No installed model translates {pair}. Available: {(available.Count == 0 ? "none" : string.Join(", ", available))}.")
{
    public LanguagePair Pair { get; } = pair;
}

/// <summary>
/// The one entry point the app uses for translation. It knows every registered engine and
/// installed model, picks one for the requested pair, loads it once and keeps it, and runs the
/// engine-independent steps around it: text normalization and sentence splitting.
/// A pair without a direct model is translated through <see cref="PivotLanguage"/> when models
/// for both halves are installed.
/// </summary>
public sealed class TranslationService : IDisposable
{
    /// <summary>The language pairs without a direct model are translated through.</summary>
    public const string PivotLanguage = "en";

    private readonly List<ITranslationEngine> _engines;
    private readonly TranslationServiceOptions _options;
    private readonly SentenceSplitter _splitter = new();
    private readonly Dictionary<(TranslationModel Model, TranslationQuality Quality), ITranslator> _loaded = [];
    private readonly Lock _lock = new();
    private bool _disposed;

    public TranslationService(
        IEnumerable<ITranslationEngine> engines,
        ModelCatalog catalog,
        TranslationServiceOptions? options = null)
    {
        _engines = [.. engines];
        _options = options ?? new TranslationServiceOptions();

        var duplicate = _engines.GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"Two engines share the id '{duplicate.Key}'.", nameof(engines));
        }

        var problems = new List<string>(catalog.Problems);
        var models = new List<TranslationModel>();
        foreach (var model in catalog.Models)
        {
            if (FindEngine(model.EngineId) is null)
            {
                problems.Add($"{model.Location}: no engine '{model.EngineId}' is registered");
                continue;
            }

            models.Add(model);
        }

        models.AddRange(_engines.SelectMany(e => e.GetBuiltInModels()));
        Models = models;
        Problems = problems;

        var direct = models.Select(m => m.Pair).ToHashSet();
        var pivoted =
            from toEnglish in direct.Where(p => p.Target == PivotLanguage)
            from fromEnglish in direct.Where(p => p.Source == PivotLanguage)
            where toEnglish.Source != fromEnglish.Target
            select new LanguagePair(toEnglish.Source, fromEnglish.Target);
        AvailablePairs = [.. direct.Union(pivoted).OrderBy(p => p.ToString(), StringComparer.Ordinal)];
    }

    public IReadOnlyList<TranslationModel> Models { get; }

    /// <summary>Models that could not be used, and why.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>Pairs with a direct model, plus those that can go through <see cref="PivotLanguage"/>.</summary>
    public IReadOnlyList<LanguagePair> AvailablePairs { get; }

    /// <summary>
    /// Returns the translator for a pair, loading it on first use (which can take seconds).
    /// The service owns it: do not dispose it.
    /// </summary>
    public ITranslator GetTranslator(LanguagePair pair, TranslationQuality? quality = null)
    {
        var model = ChooseModel(pair);
        if (model is null)
        {
            return AvailablePairs.Contains(pair)
                ? new PivotTranslator(
                    GetTranslator(new LanguagePair(pair.Source, PivotLanguage), quality),
                    GetTranslator(new LanguagePair(PivotLanguage, pair.Target), quality))
                : throw new TranslatorNotFoundException(pair, AvailablePairs);
        }

        var key = (model, quality ?? _options.Quality);

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_loaded.TryGetValue(key, out var translator))
            {
                translator = FindEngine(model.EngineId)!.Load(model, key.Item2);
                _loaded[key] = translator;
            }

            return translator;
        }
    }

    public async Task<TranslationResponse> TranslateAsync(
        string text,
        LanguagePair pair,
        CancellationToken cancellationToken = default)
    {
        // Loading is synchronous and slow the first time; keep it off the caller's (UI) thread.
        var translator = await Task.Run(() => GetTranslator(pair), cancellationToken).ConfigureAwait(false);

        var normalized = TextNormalizers.For(pair.Source).Normalize(text);
        if (normalized.Length == 0)
        {
            return new TranslationResponse(translator.Model, []);
        }

        IReadOnlyList<string> segments = translator.Capabilities.HasFlag(TranslatorCapabilities.UsesContext)
            ? [normalized]
            : _splitter.Split(normalized);

        return await translator.TranslateAsync(new TranslationRequest(segments), cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var translator in _loaded.Values)
            {
                translator.Dispose();
            }

            _loaded.Clear();
        }
    }

    private TranslationModel? ChooseModel(LanguagePair pair) =>
        Models
            .Where(m => m.Pair == pair)
            .OrderBy(m => PreferenceRank(m.EngineId))
            .FirstOrDefault();

    private int PreferenceRank(string engineId)
    {
        for (int i = 0; i < _options.EnginePreference.Count; i++)
        {
            if (string.Equals(_options.EnginePreference[i], engineId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        // Unlisted engines keep their registration order, after all listed ones.
        return _options.EnginePreference.Count + _engines.FindIndex(e => string.Equals(e.Id, engineId, StringComparison.OrdinalIgnoreCase));
    }

    private ITranslationEngine? FindEngine(string id) =>
        _engines.Find(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
}
