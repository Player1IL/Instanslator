namespace Instanslator.Core.Translation;

/// <summary>
/// Translates a pair no model covers by chaining two translators through a pivot language:
/// source to English, then English to target, sentence by sentence. Mistakes of the first step carry
/// into the second, so <see cref="TranslationService"/> uses it only when no direct model exists.
/// </summary>
internal sealed class PivotTranslator(ITranslator first, ITranslator second) : ITranslator
{
    public const string EngineId = "pivot";

    public TranslationModel Model { get; } = new(
        EngineId,
        $"{first.Model.ModelId} + {second.Model.ModelId}",
        new LanguagePair(first.Model.Pair.Source, second.Model.Pair.Target),
        Location: null);

    // Whole-text input only if both steps want it; network use if either step needs it.
    public TranslatorCapabilities Capabilities { get; } =
        (first.Capabilities & second.Capabilities) |
        ((first.Capabilities | second.Capabilities) & TranslatorCapabilities.RequiresNetwork);

    public async Task<TranslationResponse> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        var middle = await first.TranslateAsync(request, cancellationToken).ConfigureAwait(false);
        var final = await second.TranslateAsync(
            new TranslationRequest([.. middle.Segments.Select(s => s.Text)]),
            cancellationToken).ConfigureAwait(false);

        return new TranslationResponse(
            Model,
            [.. middle.Segments.Zip(final.Segments, (m, f) => new TranslatedSegment(m.Source, f.Text, m.Elapsed + f.Elapsed))]);
    }

    // Both steps belong to TranslationService, which disposes them.
    public void Dispose()
    {
    }
}
