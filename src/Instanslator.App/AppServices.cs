using System.IO;
using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using Instanslator.Core.Packs;
using Instanslator.Core.Pipeline;
using Instanslator.Core.Text;
using Instanslator.Core.Translation;
using Instanslator.Ocr.Tesseract;
using Instanslator.Ocr.Windows;
using Instanslator.Translation.Marian;

namespace Instanslator.App;

/// <summary>A language as shown in the pickers.</summary>
public sealed record LanguageOption(string Code)
{
    public string Name => NameOf(Code);

    public static string NameOf(string code) => LanguageInfo.Name(code);
}

/// <summary>
/// The app's composition root: every engine is registered here, and nowhere else.
/// </summary>
public sealed class AppServices : IDisposable
{
    /// <summary>The languages offered in the pickers; packs for them are downloaded on demand.</summary>
    public static readonly IReadOnlyList<LanguageOption> Languages =
    [
        .. new[] { "en", "he", "ru", "uk", "es", "fr", "de", "it", "tr", "nl", "el", "hi", "ar", "zh", "ko", "pt", "ja", "pl" }
            .Select(code => new LanguageOption(code))
            .OrderBy(l => l.Name, StringComparer.CurrentCulture),
    ];

    private AppServices(string modelsRoot, OcrService ocr, TranslationService translation, IReadOnlyList<string> problems)
    {
        ModelsRoot = modelsRoot;
        Ocr = ocr;
        Translation = translation;
        Pipeline = new ImageTranslator(ocr, translation);
        Problems = problems;
    }

    /// <summary>Offered languages that Windows OCR reads: part of Windows, so there is no pack to download or remove.</summary>
    public IReadOnlyList<LanguageOption> BuiltInOcrLanguages =>
    [
        .. Languages.Where(l => Ocr.Engines.Any(e => e.Id == WindowsOcrEngine.EngineId && e.Languages.Contains(l.Code, StringComparer.OrdinalIgnoreCase))),
    ];
    /// <summary>A pack as the user sees it: "Hebrew → English model", "Hebrew OCR data".</summary>
    public static string DescribePack(string pack)
    {
        var parts = pack.Split('/');
        if (parts is ["translation", var name] && name.Split('-') is [var source, var target])
        {
            return $"{LanguageInfo.Name(source)} → {LanguageInfo.Name(target)} model";
        }

        var ocrLanguage = Languages.FirstOrDefault(l => TesseractOcrEngine.CodeFor(l.Code) is { } code && pack == PackStore.TesseractPack(code));
        return ocrLanguage is not null ? $"{ocrLanguage.Name} OCR data" : pack;
    }
    /// <summary>What <paramref name="pair"/> still needs; <paramref name="index"/> is null when the pack repository was not reached.</summary>
    public PackPlan PlanFor(LanguagePair pair, PackIndex? index) =>
        PackPlanner.Plan(
            pair,
            Ocr.AvailableLanguages,
            Translation.AvailablePairs,
            index,
            language => TesseractOcrEngine.CodeFor(language) is { } code ? PackStore.TesseractPack(code) : null);
    public string ModelsRoot { get; }

    public OcrService Ocr { get; }

    public TranslationService Translation { get; }

    public ImageTranslator Pipeline { get; }


    /// <summary>Setup problems worth showing (no models folder, unreadable manifests…).</summary>
    public IReadOnlyList<string> Problems { get; }

    public static AppServices Create()
    {
        var problems = new List<string>();
        var modelsRoot = FindModelsRoot();

        var ocr = new OcrService(
            [
                new WindowsOcrEngine(),
                new TesseractOcrEngine(new TesseractOcrOptions { DataPath = Path.Combine(modelsRoot, "ocr", "tesseract") }),
            ],
            new OcrServiceOptions { EnginePreference = [WindowsOcrEngine.EngineId, TesseractOcrEngine.EngineId] });

        var translationRoot = Path.Combine(modelsRoot, "translation");
        var catalog = Directory.Exists(translationRoot) ? ModelCatalog.Scan(translationRoot) : ModelCatalog.Empty;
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

    /// <summary>True when INSTANSLATOR_MODELS picks the models folder; the app then can't change it.</summary>
    public static bool ModelsRootFromEnvironment => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("INSTANSLATOR_MODELS"));

    /// <summary>
    /// INSTANSLATOR_MODELS, else the folder chosen in the Packs window, else the nearest 'models' folder at or
    /// above the app's folder (the repository's during development), else %LOCALAPPDATA%\Instanslator\models.
    /// Downloaded packs go there too.
    /// </summary>
    private static string FindModelsRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("INSTANSLATOR_MODELS");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return Directory.CreateDirectory(fromEnvironment).FullName;
        }

        if (AppSettings.Load().ModelsFolder is { Length: > 0 } chosen)
        {
            return Directory.CreateDirectory(chosen).FullName;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "models");
            if (Directory.Exists(Path.Combine(candidate, "translation")) || Directory.Exists(Path.Combine(candidate, "ocr")))
            {
                return candidate;
            }
        }

        return Directory.CreateDirectory(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Instanslator", "models")).FullName;
    }
}
