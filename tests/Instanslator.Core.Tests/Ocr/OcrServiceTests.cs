using Instanslator.Core.Ocr;
using static Instanslator.Core.Tests.Ocr.FakeOcrEngine;

namespace Instanslator.Core.Tests.Ocr;

public class OcrServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Picks_an_engine_that_reads_the_language()
    {
        var english = new FakeOcrEngine("a", ["en"]);
        var hebrew = new FakeOcrEngine("b", ["he", "en"]);
        using var service = new OcrService([english, hebrew]);

        var result = await service.RecognizeAsync(BlankImage(), "he", Ct);

        Assert.Equal("b", result.EngineId);
        Assert.Empty(english.Requests);
        Assert.Equal(["en", "he"], service.AvailableLanguages);
    }

    [Fact]
    public void Without_preference_the_first_registered_engine_wins()
    {
        using var service = new OcrService([new FakeOcrEngine("a", ["en"]), new FakeOcrEngine("b", ["en"])]);

        Assert.Equal("a", service.GetEngine("en").Id);
    }

    [Fact]
    public void Preference_order_overrides_registration_order()
    {
        using var service = new OcrService(
            [new FakeOcrEngine("a", ["en"]), new FakeOcrEngine("b", ["en"])],
            new OcrServiceOptions { EnginePreference = ["b"] });

        Assert.Equal("b", service.GetEngine("en").Id);
    }

    [Fact]
    public void An_explicit_engine_is_used_even_when_not_preferred()
    {
        using var service = new OcrService(
            [new FakeOcrEngine("a", ["en"]), new FakeOcrEngine("b", ["en"])],
            new OcrServiceOptions { EnginePreference = ["b"] });

        Assert.Equal("a", service.GetEngine("en", "A").Id);
    }

    [Fact]
    public void A_missing_language_names_the_available_ones()
    {
        using var service = new OcrService([new FakeOcrEngine("a", ["en", "ja"])]);

        var error = Assert.Throws<OcrNotAvailableException>(() => service.GetEngine("he"));

        Assert.Equal("he", error.Language);
        Assert.Contains("en, ja", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_explicit_engine_that_cannot_read_the_language_is_an_error() =>
        Assert.Throws<OcrNotAvailableException>(() =>
        {
            using var service = new OcrService([new FakeOcrEngine("a", ["en"]), new FakeOcrEngine("b", ["he"])]);
            service.GetEngine("he", "a");
        });

    [Fact]
    public void Duplicate_engine_ids_are_rejected() =>
        Assert.Throws<ArgumentException>(() => new OcrService([new FakeOcrEngine("x", ["en"]), new FakeOcrEngine("X", ["he"])]));

    [Fact]
    public void Disposing_the_service_disposes_its_engines()
    {
        var engine = new FakeOcrEngine("a", ["en"]);
        new OcrService([engine]).Dispose();

        Assert.True(engine.Disposed);
    }
}
