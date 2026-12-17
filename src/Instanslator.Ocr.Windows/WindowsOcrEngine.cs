using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using Windows.Graphics.Imaging;
using WinOcrEngine = Windows.Media.Ocr.OcrEngine;

namespace Instanslator.Ocr.Windows;

public sealed class WindowsOcrOptions
{
    /// <summary>Upscale factor applied before recognition; lowered to fit Windows OCR's size limit.</summary>
    public double Scale { get; init; } = 2.0;
}

/// <summary>
/// The OCR built into Windows (Windows.Media.Ocr). Free and fast; reads the languages whose
/// Windows OCR pack is installed (Settings → Time &amp; language → Language). No Hebrew pack exists.
/// </summary>
public sealed class WindowsOcrEngine : IOcrEngine
{
    public const string EngineId = "windows-ocr";

    private readonly WindowsOcrOptions _options;
    private readonly Dictionary<string, (WinOcrEngine Engine, SemaphoreSlim Gate)> _engines = new(StringComparer.OrdinalIgnoreCase);

    public WindowsOcrEngine(WindowsOcrOptions? options = null)
    {
        _options = options ?? new WindowsOcrOptions();
        foreach (var language in WinOcrEngine.AvailableRecognizerLanguages)
        {
            var code = PrimarySubtag(language.LanguageTag);
            if (!_engines.ContainsKey(code) && WinOcrEngine.TryCreateFromLanguage(language) is { } engine)
            {
                _engines[code] = (engine, new SemaphoreSlim(1, 1));
            }
        }

        Languages = [.. _engines.Keys.Order(StringComparer.Ordinal)];
    }

    public string Id => EngineId;

    public string DisplayName => "Windows OCR (built in, offline)";

    public OcrCapabilities Capabilities => OcrCapabilities.None;

    public IReadOnlyList<string> Languages { get; }

    public async Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken cancellationToken = default)
    {
        if (!_engines.TryGetValue(request.Language, out var entry))
        {
            throw new NotSupportedException($"No Windows OCR language pack is installed for '{request.Language}'.");
        }

        var timer = Stopwatch.StartNew();
        var image = request.Image;
        double limit = WinOcrEngine.MaxImageDimension;
        double scale = Math.Max(1, Math.Min(_options.Scale, limit / Math.Max(image.Width, image.Height)));
        if (Math.Max(image.Width, image.Height) > limit)
        {
            scale = limit / Math.Max(image.Width, image.Height); // downscale oversized images
        }

        var input = Math.Abs(scale - 1) > 0.01 ? ImageOps.Resize(image, scale) : image;

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
            input.Pixels.AsBuffer(), BitmapPixelFormat.Bgra8, input.Width, input.Height, BitmapAlphaMode.Premultiplied);

        global::Windows.Media.Ocr.OcrResult result;
        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            result = await entry.Engine.RecognizeAsync(bitmap).AsTask(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            entry.Gate.Release();
        }

        var lines = new List<OcrLine>(result.Lines.Count);
        foreach (var line in result.Lines)
        {
            var words = line.Words
                .Select(w => new OcrWord(w.Text, ToPixelRect(w.BoundingRect, scale, image)))
                .ToList();
            var bounds = words.Aggregate(default(PixelRect), (r, w) => r.Union(w.Bounds));
            lines.Add(new OcrLine(line.Text, bounds, words));
        }

        return new OcrResult(EngineId, request.Language, lines, timer.Elapsed);
    }

    public void Dispose()
    {
        foreach (var (_, gate) in _engines.Values)
        {
            gate.Dispose();
        }
    }

    private static string PrimarySubtag(string languageTag) => languageTag.Split('-')[0].ToLowerInvariant();

    private static PixelRect ToPixelRect(global::Windows.Foundation.Rect rect, double scale, PixelImage image) =>
        PixelRect.FromEdges(
                (int)Math.Floor(rect.X), (int)Math.Floor(rect.Y),
                (int)Math.Ceiling(rect.X + rect.Width), (int)Math.Ceiling(rect.Y + rect.Height))
            .Unscale(scale)
            .ClampTo(image.Width, image.Height);
}
