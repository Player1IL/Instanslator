using System.Diagnostics;
using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using TesseractOCR;
using TesseractOCR.Enums;
using TessImage = TesseractOCR.Pix.Image;

namespace Instanslator.Ocr.Tesseract;

public sealed class TesseractOcrOptions
{
    /// <summary>Folder holding the *.traineddata files (models/ocr/tesseract).</summary>
    public required string DataPath { get; init; }

    /// <summary>
    /// Upscale factor applied before recognition. Tesseract is trained on text much larger than
    /// typical screen fonts (11–16 px), so small UI text is read far better at 2–3×.
    /// </summary>
    public double Scale { get; init; } = 3.0;

    /// <summary>Upper bound on the scaled image's pixel count; the scale is lowered to stay under it.</summary>
    public long MaxScaledPixels { get; init; } = 24_000_000;

    /// <summary>
    /// Tesseract languages loaded together with every language (e.g. "eng"), so that English
    /// words inside Hebrew text are read too. Only used when their data file is present.
    /// </summary>
    /// <remarks>
    /// Empty by default: with "heb+eng" Tesseract reads ambiguous Hebrew words as Latin letters
    /// ("נשמר" became "NWI"), raising Hebrew character error rate from 1.2% to 5.8% on the
    /// fixtures. Digits and punctuation are read without it.
    /// </remarks>
    public IReadOnlyList<string> SecondaryLanguages { get; init; } = [];
}

/// <summary>
/// Tesseract 5 (LSTM). Reads every language whose traineddata file is in
/// <see cref="TesseractOcrOptions.DataPath"/>; needed for Hebrew, which Windows OCR does not offer.
/// </summary>
public sealed class TesseractOcrEngine : IOcrEngine
{
    public const string EngineId = "tesseract";

    // ISO 639-1 → Tesseract data file name. Extend as languages are added.
    private static readonly Dictionary<string, string> TesseractCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "eng", ["he"] = "heb", ["ru"] = "rus", ["uk"] = "ukr", ["ar"] = "ara", ["fa"] = "fas",
        ["de"] = "deu", ["fr"] = "fra", ["es"] = "spa", ["it"] = "ita", ["pt"] = "por", ["nl"] = "nld",
        ["pl"] = "pol", ["tr"] = "tur", ["el"] = "ell", ["yi"] = "yid", ["hi"] = "hin",
        ["ja"] = "jpn", ["ko"] = "kor", ["zh"] = "chi_sim",
    };

    private readonly TesseractOcrOptions _options;
    private readonly Dictionary<string, (Engine Engine, Lock Lock)> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _enginesLock = new();
    private bool _disposed;

    public TesseractOcrEngine(TesseractOcrOptions options)
    {
        _options = options;
        Languages = Directory.Exists(options.DataPath)
            ? [.. TesseractCodes.Where(kv => HasData(kv.Value)).Select(kv => kv.Key).Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>Tesseract's name for a language's data file ("he" → "heb"); null if Tesseract has none listed.</summary>
    public static string? CodeFor(string language) => TesseractCodes.GetValueOrDefault(language);

    public string Id => EngineId;

    public string DisplayName => "Tesseract 5 (offline)";

    public OcrCapabilities Capabilities => OcrCapabilities.Confidence;

    public IReadOnlyList<string> Languages { get; }

    public Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => Recognize(request, cancellationToken), cancellationToken);

    public void Dispose()
    {
        lock (_enginesLock)
        {
            _disposed = true;
            foreach (var (engine, _) in _engines.Values)
            {
                engine.Dispose();
            }

            _engines.Clear();
        }
    }

    private OcrResult Recognize(OcrRequest request, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        var (engine, engineLock) = GetEngine(request.Language);

        var image = request.Image;
        double scale = Math.Min(_options.Scale, Math.Sqrt((double)_options.MaxScaledPixels / ((long)image.Width * image.Height)));
        scale = Math.Max(1, scale);
        int padding = (int)Math.Round(10 * scale);

        var prepared = Prepare(image, scale, padding);
        var bmp = Bmp.EncodeGray8(prepared, dpi: (int)Math.Round(96 * scale));
        cancellationToken.ThrowIfCancellationRequested();

        var lines = new List<OcrLine>();
        lock (engineLock)
        {
            using var pix = TessImage.LoadFromMemory(bmp);
            using var page = engine.Process(pix, PageSegMode.Auto);
            foreach (var block in page.Layout)
            {
                foreach (var paragraph in block.Paragraphs)
                {
                    foreach (var textLine in paragraph.TextLines)
                    {
                        var words = new List<OcrWord>();
                        foreach (var word in textLine.Words)
                        {
                            var wordText = Clean(word.Text);
                            if (!string.IsNullOrEmpty(wordText) && word.BoundingBox is { } wordBox)
                            {
                                words.Add(new OcrWord(wordText, ToPixelRect(wordBox, scale, padding, image), Confidence(word.Confidence)));
                            }
                        }

                        var lineText = Clean(textLine.Text);
                        if (!string.IsNullOrEmpty(lineText) && textLine.BoundingBox is { } lineBox)
                        {
                            lines.Add(new OcrLine(lineText, ToPixelRect(lineBox, scale, padding, image), words, Confidence(textLine.Confidence)));
                        }
                    }
                }
            }
        }

        return new OcrResult(EngineId, request.Language, lines, timer.Elapsed);
    }

    /// <summary>Grayscale, dark text on a light background, upscaled, with a light border.</summary>
    private static GrayImage Prepare(PixelImage image, double scale, int padding)
    {
        var gray = ImageOps.ToGray(image);

        // Tesseract expects dark text on light; dark-mode UIs are the other way round.
        if (ImageOps.MeanBrightness(gray) < 110)
        {
            gray = ImageOps.Invert(gray);
        }

        if (scale > 1.01)
        {
            gray = ImageOps.Resize(gray, scale);
        }

        return ImageOps.Pad(gray, padding, 255);
    }

    private (Engine Engine, Lock Lock) GetEngine(string language)
    {
        if (!TesseractCodes.TryGetValue(language, out var code) || !HasData(code))
        {
            throw new NotSupportedException($"Tesseract has no data for '{language}' in {_options.DataPath}.");
        }

        lock (_enginesLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_engines.TryGetValue(language, out var entry))
            {
                var codes = new[] { code }
                    .Concat(_options.SecondaryLanguages.Where(s => !string.Equals(s, code, StringComparison.OrdinalIgnoreCase) && HasData(s)));
                var engine = new Engine(_options.DataPath, string.Join('+', codes), EngineMode.LstmOnly);
                entry = (engine, new Lock());
                _engines[language] = entry;
            }

            return entry;
        }
    }

    private bool HasData(string tesseractCode) => File.Exists(Path.Combine(_options.DataPath, $"{tesseractCode}.traineddata"));

    private static PixelRect ToPixelRect(Rect box, double scale, int padding, PixelImage image) =>
        PixelRect.FromEdges(box.X1, box.Y1, box.X2, box.Y2).Unscale(scale, padding).ClampTo(image.Width, image.Height);

    /// <summary>
    /// Trims and removes bidirectional control characters: Tesseract wraps left-to-right runs in
    /// right-to-left text with LRM/RLM marks, which are invisible but would reach the translator.
    /// </summary>
    private static string? Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var cleaned = new string([.. text.Where(c => !IsBidiControl(c))]).Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static bool IsBidiControl(char c) =>
        c is '‎' or '‏' or '؜' or (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩');

    // Tesseract reports 0–100.
    private static float? Confidence(float value) => value < 0 ? null : Math.Clamp(value / 100f, 0f, 1f);
}
