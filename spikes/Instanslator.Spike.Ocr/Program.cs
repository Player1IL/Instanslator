// Spike B: offline OCR.
//
//   dotnet run --project spikes/Instanslator.Spike.Ocr -- --image shot.png --lang he [--pair he-en] [--engine tesseract]
//   dotnet run --project spikes/Instanslator.Spike.Ocr -- --bench tests/fixtures/ocr [--report spike-results-ocr.md]
//   dotnet run --project spikes/Instanslator.Spike.Ocr -- --list
//
// Paths default to the repository layout and are relative to the current directory.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using Instanslator.Core.Pipeline;
using Instanslator.Core.Text;
using Instanslator.Core.Translation;
using Instanslator.Ocr.Tesseract;
using Instanslator.Ocr.Windows;
using Instanslator.Translation.Marian;
using Instanslator.Windows;

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
for (int i = 0; i < args.Length; i++)
{
    if (!args[i].StartsWith("--", StringComparison.Ordinal))
    {
        return Fail($"Unexpected argument '{args[i]}'.");
    }

    var name = args[i][2..];
    if (name is "list" or "help")
    {
        flags.Add(name);
    }
    else if (i + 1 < args.Length)
    {
        opts[name] = args[++i];
    }
    else
    {
        return Fail($"--{name} needs a value.");
    }
}

string tessdata = opts.GetValueOrDefault("tessdata", "models/ocr/tesseract");
string modelsRoot = opts.GetValueOrDefault("models", "models/translation");

if (flags.Contains("help") || (opts.Count == 0 && flags.Count == 0))
{
    Console.WriteLine("""
        Usage:
          --image <file> --lang <code> [--pair <src-tgt>] [--engine <id>]   OCR one image (and translate it)
          --bench <folder> [--report <file.md>]                             score engines on fixtures (*.png + *.txt)
          --list                                                            show engines and languages
        Options: --tessdata <folder> (models/ocr/tesseract), --models <folder> (models/translation)
        """);
    return 0;
}

if (flags.Contains("list"))
{
    using var service = CreateOcrService();
    foreach (var engine in service.Engines)
    {
        Console.WriteLine($"{engine.Id,-12} {engine.DisplayName,-34} {(engine.Languages.Count == 0 ? "(no languages)" : string.Join(", ", engine.Languages))}");
    }

    return 0;
}

if (opts.TryGetValue("bench", out var benchFolder))
{
    return await Bench(benchFolder, opts.GetValueOrDefault("report"));
}

if (opts.TryGetValue("image", out var imagePath))
{
    if (!opts.TryGetValue("lang", out var lang) && !opts.TryGetValue("pair", out _))
    {
        return Fail("--image needs --lang or --pair.");
    }

    return await RunImage(imagePath, lang, opts.GetValueOrDefault("pair"), opts.GetValueOrDefault("engine"));
}

return Fail("Nothing to do: pass --image, --bench or --list.");

OcrService CreateOcrService(double? windowsScale = null, double? tesseractScale = null) =>
    new(
        [
            new WindowsOcrEngine(new WindowsOcrOptions { Scale = windowsScale ?? 2.0 }),
            new TesseractOcrEngine(new TesseractOcrOptions { DataPath = tessdata, Scale = tesseractScale ?? 3.0 }),
        ],
        new OcrServiceOptions { EnginePreference = [WindowsOcrEngine.EngineId, TesseractOcrEngine.EngineId] });

async Task<int> RunImage(string path, string? lang, string? pairText, string? engineId)
{
    var image = await ImageFile.LoadAsync(path);
    Console.WriteLine($"{path}: {image.Width}×{image.Height}");
    using var ocr = CreateOcrService();

    if (pairText is null)
    {
        // OCR only. Run once to warm up (engine creation, model load), then time a second run.
        var engine = ocr.GetEngine(lang!, engineId);
        var first = await engine.RecognizeAsync(new OcrRequest(image, lang!));
        var result = await engine.RecognizeAsync(new OcrRequest(image, lang!));
        Console.WriteLine($"Engine: {engine.Id}  first run {first.Elapsed.TotalMilliseconds:F0} ms, warm {result.Elapsed.TotalMilliseconds:F0} ms");
        PrintLines(result);
        PrintBlocks(new TextBlockBuilder().Build(result.Lines, LanguageInfo.IsRightToLeft(lang!)));
        return 0;
    }

    var pair = LanguagePair.Parse(pairText);
    var catalog = ModelCatalog.Scan(modelsRoot);
    using var translation = new TranslationService([new MarianEngine()], catalog);
    var pipeline = new ImageTranslator(ocr, translation);

    var warmup = Stopwatch.StartNew();
    await pipeline.TranslateAsync(image, pair, ocrEngineId: engineId);
    Console.WriteLine($"First run (loads OCR and translation models): {warmup.ElapsedMilliseconds} ms");

    var run = await pipeline.TranslateAsync(image, pair, ocrEngineId: engineId);
    Console.WriteLine(
        $"Engine: {run.Ocr.EngineId}  OCR {run.Ocr.Elapsed.TotalMilliseconds:F0} ms, translation {run.TranslationTime.TotalMilliseconds:F0} ms, total {run.TotalTime.TotalMilliseconds:F0} ms");
    PrintLines(run.Ocr);

    Console.WriteLine();
    Console.WriteLine($"Blocks ({run.Blocks.Count}):");
    foreach (var (block, response) in run.Blocks)
    {
        Console.WriteLine($"  [{block.Bounds}]");
        Console.WriteLine($"    {block.Text}");
        Console.WriteLine($"  → {response.Text}");
    }

    return 0;
}

static void PrintLines(OcrResult result)
{
    Console.WriteLine();
    Console.WriteLine($"Lines ({result.Lines.Count}):");
    foreach (var line in result.Lines)
    {
        var confidence = line.Confidence is { } c ? $"{c:P0}".PadLeft(5) : "    -";
        Console.WriteLine($"  {confidence}  [{line.Bounds}]  {line.Text}");
    }
}

static void PrintBlocks(IReadOnlyList<TextBlock> blocks)
{
    Console.WriteLine();
    Console.WriteLine($"Blocks ({blocks.Count}):");
    foreach (var block in blocks)
    {
        Console.WriteLine($"  [{block.Bounds}]  {block.Text}");
    }
}

async Task<int> Bench(string folder, string? reportPath)
{
    var fixtures = Directory.GetFiles(folder, "*.png")
        .Where(p => File.Exists(Path.ChangeExtension(p, ".txt")))
        .Order(StringComparer.Ordinal)
        .ToList();
    if (fixtures.Count == 0)
    {
        return Fail($"No fixtures (*.png with a matching *.txt) in {folder}. Run tools/ocr-fixtures/render-fixtures.ps1.");
    }

    // Each variant is one engine at one upscale factor; the engines are used directly so the
    // same engine can appear at several scales.
    var variants = new List<(string Name, IOcrEngine Engine)>
    {
        ("windows-ocr 1x", new WindowsOcrEngine(new WindowsOcrOptions { Scale = 1 })),
        ("windows-ocr 2x", new WindowsOcrEngine(new WindowsOcrOptions { Scale = 2 })),
        ("tesseract 2x", new TesseractOcrEngine(new TesseractOcrOptions { DataPath = tessdata, Scale = 2 })),
        ("tesseract 3x", new TesseractOcrEngine(new TesseractOcrOptions { DataPath = tessdata, Scale = 3 })),
        ("tess+eng 3x", new TesseractOcrEngine(new TesseractOcrOptions { DataPath = tessdata, Scale = 3, SecondaryLanguages = ["eng"] })),
    };

    var rows = new List<BenchRow>();
    try
    {
        foreach (var path in fixtures)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var lang = name.Split('-')[0];
            var expected = await File.ReadAllTextAsync(Path.ChangeExtension(path, ".txt"));
            var image = await ImageFile.LoadAsync(path);

            foreach (var (variant, engine) in variants.Where(v => v.Engine.Languages.Contains(lang, StringComparer.OrdinalIgnoreCase)))
            {
                var request = new OcrRequest(image, lang);
                if (!rows.Any(r => r.Variant == variant && r.Language == lang))
                {
                    await engine.RecognizeAsync(request); // warm up: the first call loads the language
                }

                var result = await engine.RecognizeAsync(request);
                var actual = string.Join('\n', result.Lines.Select(l => l.Text));
                var cer = TextDistance.CharacterErrorRate(expected, actual);
                rows.Add(new BenchRow(name, lang, variant, cer, result.Elapsed.TotalMilliseconds, expected, actual));
                Console.WriteLine($"{name,-30} {variant,-15} CER {cer,6:P1}  {result.Elapsed.TotalMilliseconds,6:F0} ms");
            }
        }
    }
    finally
    {
        foreach (var (_, engine) in variants)
        {
            engine.Dispose();
        }
    }

    var summary = rows
        .GroupBy(r => (r.Language, r.Variant))
        .OrderBy(g => g.Key.Language, StringComparer.Ordinal).ThenBy(g => g.Key.Variant, StringComparer.Ordinal)
        .Select(g => (
            g.Key.Language,
            g.Key.Variant,
            MeanCer: g.Average(r => r.Cer),
            WorstCer: g.Max(r => r.Cer),
            Perfect: g.Count(r => r.Cer == 0),
            Count: g.Count(),
            MeanMs: g.Average(r => r.Ms)))
        .ToList();

    Console.WriteLine();
    Console.WriteLine("lang  variant          mean CER  worst CER  exact   mean ms");
    foreach (var s in summary)
    {
        Console.WriteLine($"{s.Language,-5} {s.Variant,-15} {s.MeanCer,9:P1} {s.WorstCer,10:P1}  {s.Perfect,2}/{s.Count,-3} {s.MeanMs,8:F0}");
    }

    if (reportPath is not null)
    {
        var md = new StringBuilder();
        md.AppendLine("# OCR benchmark");
        md.AppendLine();
        md.AppendLine($"{fixtures.Count} fixtures from `{folder}`, {DateTime.Now:yyyy-MM-dd HH:mm}, {Environment.ProcessorCount} logical CPUs.");
        md.AppendLine("CER = character error rate after whitespace normalization; times are warm, single image.");
        md.AppendLine();
        md.AppendLine("| Language | Variant | Mean CER | Worst CER | Exact | Mean ms |");
        md.AppendLine("|---|---|---:|---:|---:|---:|");
        foreach (var s in summary)
        {
            md.AppendLine($"| {s.Language} | {s.Variant} | {s.MeanCer:P1} | {s.WorstCer:P1} | {s.Perfect}/{s.Count} | {s.MeanMs:F0} |");
        }

        md.AppendLine();
        md.AppendLine("## Misreads");
        md.AppendLine();
        foreach (var r in rows.Where(r => r.Cer > 0).OrderByDescending(r => r.Cer))
        {
            md.AppendLine($"**{r.Fixture}**, {r.Variant}, CER {r.Cer:P1}");
            md.AppendLine();
            md.AppendLine("```text");
            md.AppendLine($"expected: {TextNormalizers.Default.Normalize(r.Expected)}");
            md.AppendLine($"actual:   {TextNormalizers.Default.Normalize(r.Actual)}");
            md.AppendLine("```");
            md.AppendLine();
        }

        await File.WriteAllTextAsync(reportPath, md.ToString());
        Console.WriteLine($"\nReport written to {reportPath}");
    }

    return 0;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

internal sealed record BenchRow(string Fixture, string Language, string Variant, double Cer, double Ms, string Expected, string Actual);
