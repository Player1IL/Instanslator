using System.Globalization;
using System.IO;
using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using Instanslator.Core.Pipeline;
using Instanslator.Core.Translation;
using Instanslator.Ocr.Tesseract;
using Instanslator.Ocr.Windows;
using Instanslator.Translation.Marian;

namespace Instanslator.App;

/// <summary>A language as shown in the pickers.</summary>
public sealed record LanguageOption(string Code)
{
    public string Name => NameOf(Code);

    public static string NameOf(string code)
    {
        try
        {
            return CultureInfo.GetCultureInfo(code).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }
}

/// <summary>
/// The app's composition root: every engine is registered here, and nowhere else.
/// </summary>
public sealed class AppServices : IDisposable
{
    private AppServices(string? modelsRoot, OcrService ocr, TranslationService translation, IReadOnlyList<string> problems)
    {
        ModelsRoot = modelsRoot;
        Ocr = ocr;
        Translation = translation;
        Pipeline = new ImageTranslator(ocr, translation);
        Problems = problems;
        Pairs = [.. translation.AvailablePairs
            .Where(p => ocr.AvailableLanguages.Contains(p.Source, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>Languages that can be read and translated from, in name order.</summary>
    public IReadOnlyList<LanguageOption> Sources =>
        [.. Pairs.Select(p => p.Source).Distinct().Select(c => new LanguageOption(c)).OrderBy(l => l.Name, StringComparer.CurrentCulture)];

    /// <summary>Languages the given source translates into, in name order.</summary>
    public IReadOnlyList<LanguageOption> TargetsFor(string source) =>
        [.. Pairs.Where(p => p.Source == source).Select(p => new LanguageOption(p.Target)).OrderBy(l => l.Name, StringComparer.CurrentCulture)];

    /// <summary>Why a pair is not offered, for the swap button's hint.</summary>
    public string WhyUnavailable(LanguagePair pair)
    {
        bool canRead = Ocr.AvailableLanguages.Contains(pair.Source, StringComparer.OrdinalIgnoreCase);
        bool canTranslate = Translation.AvailablePairs.Contains(pair);
        var name = $"{LanguageOption.NameOf(pair.Source)} → {LanguageOption.NameOf(pair.Target)}";
        return (canRead, canTranslate) switch
        {
            (false, false) => $"{name} needs a translation model (tools/model-export/export-models.ps1 -Pair {pair}) and OCR data for {LanguageOption.NameOf(pair.Source)}.",
            (false, true) => $"{name} needs OCR data for {LanguageOption.NameOf(pair.Source)} (tools/ocr-data/get-tessdata.ps1).",
            _ => $"{name} needs a translation model (tools/model-export/export-models.ps1 -Pair {pair}).",
        };
    }

    public string? ModelsRoot { get; }

    public OcrService Ocr { get; }

    public TranslationService Translation { get; }

    public ImageTranslator Pipeline { get; }

    /// <summary>Pairs the app can handle end to end: an OCR engine reads the source and a model translates it.</summary>
    public IReadOnlyList<LanguagePair> Pairs { get; }

    /// <summary>Setup problems worth showing (no models folder, unreadable manifests…).</summary>
    public IReadOnlyList<string> Problems { get; }

    public static AppServices Create()
    {
        var problems = new List<string>();
        var modelsRoot = FindModelsRoot();
        if (modelsRoot is null)
        {
            problems.Add("No models folder found. Set INSTANSLATOR_MODELS or put 'models' next to the app or in a parent folder.");
        }

        var ocr = new OcrService(
            [
                new WindowsOcrEngine(),
                new TesseractOcrEngine(new TesseractOcrOptions { DataPath = Path.Combine(modelsRoot ?? "", "ocr", "tesseract") }),
            ],
            new OcrServiceOptions { EnginePreference = [WindowsOcrEngine.EngineId, TesseractOcrEngine.EngineId] });

        var catalog = modelsRoot is null ? ModelCatalog.Empty : ModelCatalog.Scan(Path.Combine(modelsRoot, "translation"));
        var translation = new TranslationService([new MarianEngine()], catalog);
        problems.AddRange(translation.Problems);

        return new AppServices(modelsRoot, ocr, translation, problems);
    }

    /// <summary>Loads the OCR language and the translation model for a pair, so the first snip is fast.</summary>
    public Task WarmUpAsync(LanguagePair pair, CancellationToken cancellationToken = default) =>
        Task.Run(
            async () =>
            {
                var blank = new PixelImage(64, 32, Enumerable.Repeat((byte)255, 64 * 32 * PixelImage.BytesPerPixel).ToArray());
                var ocr = Ocr.RecognizeAsync(blank, pair.Source, cancellationToken);
                Translation.GetTranslator(pair);
                await ocr.ConfigureAwait(false);
            },
            cancellationToken);

    public void Dispose()
    {
        Ocr.Dispose();
        Translation.Dispose();
    }

    /// <summary>INSTANSLATOR_MODELS, else the nearest 'models' folder at or above the app's folder (the repository's during development).</summary>
    private static string? FindModelsRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("INSTANSLATOR_MODELS");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return Directory.Exists(fromEnvironment) ? Path.GetFullPath(fromEnvironment) : null;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "models");
            if (Directory.Exists(Path.Combine(candidate, "translation")) || Directory.Exists(Path.Combine(candidate, "ocr")))
            {
                return candidate;
            }
        }

        return null;
    }
}
