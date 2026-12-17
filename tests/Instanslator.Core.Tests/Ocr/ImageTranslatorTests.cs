using Instanslator.Core.Ocr;
using Instanslator.Core.Pipeline;
using Instanslator.Core.Tests.Translation;
using Instanslator.Core.Translation;
using static Instanslator.Core.Tests.Ocr.FakeOcrEngine;

namespace Instanslator.Core.Tests.Ocr;

public class ImageTranslatorTests
{
    private static readonly LanguagePair HeEn = new("he", "en");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_block_is_read_in_the_source_language_and_translated()
    {
        var ocrEngine = new FakeOcrEngine(
            "ocr",
            ["he"],
            Line("כותרת", 200, 10, 100, height: 30),
            Line("שורה ראשונה של", 100, 60, 200),
            Line("פסקה.", 250, 80, 50));
        using var ocr = new OcrService([ocrEngine]);
        using var translation = new TranslationService(
            [new FakeEngine("mt")],
            new ModelCatalog([new TranslationModel("mt", "mt/he-en", HeEn, "models/x")]));

        var result = await new ImageTranslator(ocr, translation).TranslateAsync(BlankImage(), HeEn, Ct);

        Assert.Equal("he", Assert.Single(ocrEngine.Requests).Language);
        Assert.Equal(["כותרת", "שורה ראשונה של פסקה."], result.Blocks.Select(b => b.Block.Text));
        Assert.Equal("[mt/Fast] כותרת", result.Blocks[0].Translation.Text);
        Assert.Equal(3, result.Ocr.Lines.Count);
    }

    [Fact]
    public async Task A_missing_ocr_language_fails_before_translation()
    {
        using var ocr = new OcrService([new FakeOcrEngine("ocr", ["en"])]);
        using var translation = new TranslationService([new FakeEngine("mt")], new ModelCatalog([]));

        await Assert.ThrowsAsync<OcrNotAvailableException>(
            () => new ImageTranslator(ocr, translation).TranslateAsync(BlankImage(), HeEn, Ct));
    }
}
