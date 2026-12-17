using System.Diagnostics;
using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using Instanslator.Core.Text;
using Instanslator.Core.Translation;

namespace Instanslator.Core.Pipeline;

public sealed record TranslatedBlock(TextBlock Block, TranslationResponse Translation);

public sealed record ImageTranslation(
    OcrResult Ocr,
    IReadOnlyList<TranslatedBlock> Blocks,
    TimeSpan TranslationTime,
    TimeSpan TotalTime);

/// <summary>
/// The whole snip pipeline: image → OCR → text blocks → translation, one translation per block
/// with its position, ready for an overlay or a results panel.
/// </summary>
public sealed class ImageTranslator(OcrService ocr, TranslationService translation, TextBlockBuilder? blockBuilder = null)
{
    private readonly TextBlockBuilder _blockBuilder = blockBuilder ?? new TextBlockBuilder();

    public async Task<ImageTranslation> TranslateAsync(
        PixelImage image,
        LanguagePair pair,
        CancellationToken cancellationToken = default,
        string? ocrEngineId = null)
    {
        var total = Stopwatch.StartNew();
        var ocrResult = await ocr.RecognizeAsync(image, pair.Source, cancellationToken, ocrEngineId).ConfigureAwait(false);
        var blocks = _blockBuilder.Build(ocrResult.Lines, LanguageInfo.IsRightToLeft(pair.Source));

        var translateTimer = Stopwatch.StartNew();
        var translated = new List<TranslatedBlock>(blocks.Count);
        foreach (var block in blocks)
        {
            var response = await translation.TranslateAsync(block.Text, pair, cancellationToken).ConfigureAwait(false);
            translated.Add(new TranslatedBlock(block, response));
        }

        return new ImageTranslation(ocrResult, translated, translateTimer.Elapsed, total.Elapsed);
    }
}
