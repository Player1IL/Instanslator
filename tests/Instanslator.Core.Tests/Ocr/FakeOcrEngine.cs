using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;

namespace Instanslator.Core.Tests.Ocr;

/// <summary>A stand-in OCR engine that returns fixed lines and records what it was asked.</summary>
internal sealed class FakeOcrEngine(string id, string[] languages, params OcrLine[] lines) : IOcrEngine
{
    public string Id => id;

    public string DisplayName => $"Fake {id}";

    public OcrCapabilities Capabilities => OcrCapabilities.None;

    public IReadOnlyList<string> Languages => languages;

    public List<OcrRequest> Requests { get; } = [];

    public bool Disposed { get; private set; }

    public Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(new OcrResult(id, request.Language, lines, TimeSpan.Zero));
    }

    public void Dispose() => Disposed = true;

    public static OcrLine Line(string text, int x, int y, int width, int height = 16) =>
        new(text, new PixelRect(x, y, width, height), []);

    public static PixelImage BlankImage(int width = 400, int height = 300) =>
        new(width, height, new byte[width * height * PixelImage.BytesPerPixel]);
}
