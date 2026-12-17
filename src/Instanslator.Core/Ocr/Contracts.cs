using Instanslator.Core.Imaging;

namespace Instanslator.Core.Ocr;

// The contract every OCR engine implements, mirroring translation: the app talks to OcrService,
// OcrService talks to IOcrEngine, and each engine (Windows OCR, Tesseract, PaddleOCR, a cloud
// vision API...) lives in its own project.

/// <summary>One recognized word. Confidence is 0–1 when the engine reports it.</summary>
public sealed record OcrWord(string Text, PixelRect Bounds, float? Confidence = null);

/// <summary>One recognized line, in reading order of its words (right-to-left languages included).</summary>
public sealed record OcrLine(string Text, PixelRect Bounds, IReadOnlyList<OcrWord> Words, float? Confidence = null);

/// <param name="Language">ISO 639-1 code of the text to read, e.g. "en" or "he".</param>
public sealed record OcrRequest(PixelImage Image, string Language);

/// <summary>Lines in the coordinates of the request's image.</summary>
public sealed record OcrResult(string EngineId, string Language, IReadOnlyList<OcrLine> Lines, TimeSpan Elapsed)
{
    public string Text => string.Join('\n', Lines.Select(l => l.Text));
}

[Flags]
public enum OcrCapabilities
{
    None = 0,

    /// <summary>Sends the image off the machine (cloud engines).</summary>
    RequiresNetwork = 1 << 0,

    /// <summary>Reports per-word confidence.</summary>
    Confidence = 1 << 1,
}

/// <summary>An OCR technology with the languages it can read right now. Owned and disposed by OcrService.</summary>
public interface IOcrEngine : IDisposable
{
    /// <summary>Stable id, e.g. "windows-ocr" or "tesseract".</summary>
    string Id { get; }

    string DisplayName { get; }

    OcrCapabilities Capabilities { get; }

    /// <summary>ISO 639-1 codes of the languages whose data is installed.</summary>
    IReadOnlyList<string> Languages { get; }

    /// <summary>Must be safe to call from several threads at once.</summary>
    Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken cancellationToken = default);
}
