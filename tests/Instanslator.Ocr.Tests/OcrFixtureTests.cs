using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using Instanslator.Core.Text;
using Instanslator.Ocr.Tesseract;
using Instanslator.Ocr.Windows;
using Instanslator.Windows;

namespace Instanslator.Ocr.Tests;

/// <summary>
/// Runs every fixture in tests/fixtures/ocr (rendered by tools/ocr-fixtures/render-fixtures.ps1)
/// through the real engines and checks the character error rate. New fixtures are picked up
/// without editing this file. Skipped when the engine has no data for the fixture's language.
/// </summary>
/// <remarks>
/// Limits leave headroom over the measured worst case (spike-results-ocr.md): English 0% on both
/// engines except 3.3% on Windows OCR for 12 px white-on-dark; Hebrew 5.6% on Tesseract (Segoe
/// UI ב read as כ at 20 px).
/// </remarks>
public sealed class OcrFixtureTests(OcrFixtureTests.Engines engines) : IClassFixture<OcrFixtureTests.Engines>
{
    private const string NoFixtures = "(no fixtures)";

    private static readonly Dictionary<string, double> MaxCer = new() { ["en"] = 0.05, ["he"] = 0.10 };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Fixtures()
    {
        var names = new TheoryData<string>();
        var folder = FixtureFolder();
        var pngs = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.png") : [];
        foreach (var png in pngs.Order(StringComparer.Ordinal))
        {
            if (File.Exists(Path.ChangeExtension(png, ".txt")))
            {
                names.Add(Path.GetFileNameWithoutExtension(png));
            }
        }

        if (names.Count == 0)
        {
            names.Add(NoFixtures);
        }

        return names;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public Task Tesseract_reads_fixture(string fixture) => Check(engines.Tesseract, fixture);

    [Theory]
    [MemberData(nameof(Fixtures))]
    public Task Windows_ocr_reads_fixture(string fixture) => Check(engines.Windows, fixture);

    [Fact]
    public async Task Hebrew_output_has_no_bidi_control_characters()
    {
        var (image, _) = await LoadOrSkip("he-short-15px-light");
        SkipUnlessReads(engines.Tesseract, "he");

        var result = await engines.Tesseract.RecognizeAsync(new OcrRequest(image, "he"), Ct);

        Assert.DoesNotContain(result.Text, c => c is '‎' or '‏' or (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩'));
    }

    [Fact]
    public async Task Hebrew_lines_have_right_aligned_bounds_and_confidence()
    {
        var (image, expected) = await LoadOrSkip("he-dialog-15px-light");
        SkipUnlessReads(engines.Tesseract, "he");

        var result = await engines.Tesseract.RecognizeAsync(new OcrRequest(image, "he"), Ct);

        Assert.Equal(expected.Split('\n').Length, result.Lines.Count);
        var first = result.Lines[0];
        var second = result.Lines[1];
        Assert.InRange(Math.Abs(first.Bounds.Right - second.Bounds.Right), 0, 4);   // both start at the right margin
        Assert.True(second.Bounds.X > first.Bounds.X, "the shorter second line ends further right");
        Assert.True(second.Bounds.Y >= first.Bounds.Bottom - 2, "lines are in top-to-bottom order");
        Assert.All(result.Lines, l => Assert.InRange(l.Confidence ?? -1, 0.5f, 1f));
    }

    [Fact]
    public async Task Line_bounds_are_in_original_image_coordinates()
    {
        var (image, _) = await LoadOrSkip("en-dialog-15px-light");

        foreach (var engine in new IOcrEngine[] { engines.Tesseract, engines.Windows }.Where(e => e.Languages.Contains("en")))
        {
            var result = await engine.RecognizeAsync(new OcrRequest(image, "en"), Ct);

            // The renderer leaves a 1.5× font-size margin (22 px here); upscaled coordinates would land far outside.
            var bounds = result.Lines.Aggregate(default(PixelRect), (r, l) => r.Union(l.Bounds));
            Assert.InRange(bounds.X, 16, 32);
            Assert.InRange(bounds.Y, 16, 32);
            Assert.True(bounds.Right <= image.Width && bounds.Bottom <= image.Height, $"{engine.Id}: {bounds}");
        }
    }

    private static async Task Check(IOcrEngine engine, string fixture)
    {
        var (image, expected) = await LoadOrSkip(fixture);
        var language = fixture.Split('-')[0];
        SkipUnlessReads(engine, language);

        var result = await engine.RecognizeAsync(new OcrRequest(image, language), Ct);

        var cer = TextDistance.CharacterErrorRate(expected, result.Text);
        Assert.True(
            cer <= MaxCer.GetValueOrDefault(language, 0.10),
            $"{engine.Id} on {fixture}: CER {cer:P1}\nexpected: {expected}\nactual:   {result.Text}");
    }

    private static async Task<(PixelImage Image, string Expected)> LoadOrSkip(string fixture)
    {
        var png = Path.Combine(FixtureFolder(), fixture + ".png");
        if (fixture == NoFixtures || !File.Exists(png))
        {
            Assert.Skip($"Fixture {fixture} not found (run tools/ocr-fixtures/render-fixtures.ps1).");
        }

        var expected = (await File.ReadAllTextAsync(Path.ChangeExtension(png, ".txt"), Ct)).Trim().ReplaceLineEndings("\n");
        return (await ImageFile.LoadAsync(png, Ct), expected);
    }

    private static void SkipUnlessReads(IOcrEngine engine, string language)
    {
        if (!engine.Languages.Contains(language, StringComparer.OrdinalIgnoreCase))
        {
            Assert.Skip(engine.Id == TesseractOcrEngine.EngineId
                ? $"No Tesseract data for '{language}' in models/ocr/tesseract (run tools/ocr-data/get-tessdata.ps1)."
                : $"{engine.DisplayName} cannot read '{language}' on this machine.");
        }
    }

    private static string FixtureFolder() => Path.Combine(RepositoryRoot(), "tests", "fixtures", "ocr");

    internal static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Instanslator.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root (Instanslator.slnx).");
    }

    /// <summary>One instance of each engine for the whole class: creating them loads language data.</summary>
    public sealed class Engines : IDisposable
    {
        public TesseractOcrEngine Tesseract { get; } = new(new TesseractOcrOptions
        {
            DataPath = Path.Combine(RepositoryRoot(), "models", "ocr", "tesseract"),
        });

        public WindowsOcrEngine Windows { get; } = new();

        public void Dispose()
        {
            Tesseract.Dispose();
            Windows.Dispose();
        }
    }
}
