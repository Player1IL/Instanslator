using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Instanslator.Core.Text;
using Instanslator.Core.Translation;
using Instanslator.Translation.Marian;

// Spike A: offline translation through TranslationService (engine-agnostic), with Opus-MT as the
// only registered engine. Run from the repository root:
//
//   dotnet run --project spikes/Instanslator.Spike.Translation -- --list
//   dotnet run --project spikes/Instanslator.Spike.Translation -- --pair en-ru
//   dotnet run --project spikes/Instanslator.Spike.Translation -- --pair he-en --quality accurate --report spike-results-he-en.md
//   dotnet run --project spikes/Instanslator.Spike.Translation -- --pair en-ru --text "Save changes? This cannot be undone."
//   dotnet run --project spikes/Instanslator.Spike.Translation -- --pair he-en --interactive

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

if (!CliOptions.TryParse(args, out var options, out var error))
{
    if (error is not null)
    {
        Console.Error.WriteLine(error);
    }

    CliOptions.PrintUsage();
    return 2;
}

// Every engine the app supports is registered here; new engines are one more entry.
ITranslationEngine[] engines = [new MarianEngine(new MarianEngineOptions { NumBeams = options.Beams })];

var catalog = ModelCatalog.Scan(options.ModelsRoot);
using var service = new TranslationService(engines, catalog, new TranslationServiceOptions { Quality = options.Quality });

foreach (var problem in service.Problems)
{
    Console.Error.WriteLine($"warning: {problem}");
}

if (options.List)
{
    foreach (var model in service.Models)
    {
        Console.WriteLine($"{model.Pair,-8} {model.EngineId,-14} {model.ModelId}  ({model.Location})");
    }

    return 0;
}

var pair = options.Pair!.Value;
var loadTimer = Stopwatch.StartNew();
ITranslator translator;
try
{
    translator = service.GetTranslator(pair);
}
catch (TranslatorNotFoundException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

var variant = translator is MarianTranslator m ? $", {m.Variant}, {(m.NumBeams == 1 ? "greedy" : $"{m.NumBeams} beams")}" : "";
Console.WriteLine($"Loaded {translator.Model.ModelId} ({pair}, {translator.Model.EngineId}{variant}) in {loadTimer.ElapsedMilliseconds} ms");
Console.WriteLine();

int exitCode = 0;
var report = new StringBuilder();
report.AppendLine($"# Spike A — {translator.Model.ModelId} ({pair}{variant})").AppendLine();

foreach (var text in options.Texts)
{
    var response = await service.TranslateAsync(text, pair);
    PrintResponse(text, response);
    report.AppendLine($"- **{text}** → {response.Text}");
}

bool runCheck = options.Check || (options.Texts.Count == 0 && !options.Interactive);
if (runCheck)
{
    exitCode = translator is MarianTranslator marian
        ? await RunReferenceCheck(service, marian, report)
        : Fail("--check compares against Hugging Face output and only works with the Marian engine.");
}

if (options.Interactive)
{
    Console.WriteLine("Type text to translate (empty line to quit).");
    while (Console.ReadLine() is { Length: > 0 } line)
    {
        PrintResponse(line, await service.TranslateAsync(line, pair));
    }
}

if (options.ReportPath is not null)
{
    File.WriteAllText(options.ReportPath, report.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    Console.WriteLine($"Report written to {Path.GetFullPath(options.ReportPath)}");
}

return exitCode;

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 2;
}

static void PrintResponse(string source, TranslationResponse response)
{
    Console.WriteLine($"  {source}");
    Console.WriteLine($"→ {response.Text}");
    var ms = response.Segments.Sum(s => s.Elapsed.TotalMilliseconds);
    Console.WriteLine($"  {ms:F0} ms, {response.Segments.Count} sentence(s)");
    Console.WriteLine();
}

// Compares the Marian engine with reference.json (written by export_marian.py with PyTorch +
// Hugging Face): token ids must match exactly (that proves the tokenizer), and the translation
// should match the reference for the same decoding (greedy or beam search) — exactly for fp32;
// int8 may differ by a word here and there.
// The reference translates each sample whole, so this calls the translator directly; samples the
// pipeline splits into several sentences also show the pipeline's result.
static async Task<int> RunReferenceCheck(TranslationService service, MarianTranslator translator, StringBuilder report)
{
    var referencePath = Path.Combine(translator.ModelDir, "reference.json");
    if (!File.Exists(referencePath))
    {
        return Fail($"No reference.json in {translator.ModelDir}; pass --text or --interactive instead.");
    }

    using var doc = JsonDocument.Parse(File.ReadAllText(referencePath));
    var samples = doc.RootElement.GetProperty("samples").EnumerateArray().ToList();
    var pair = translator.Model.Pair;
    var normalizer = TextNormalizers.For(pair.Source);

    int idsMatched = 0, textMatched = 0, totalOutTokens = 0;
    double totalMs = 0;
    bool beam = translator.NumBeams > 1;
    string decoding = beam ? "beam" : "greedy";
    if (beam && samples.Any(s => !s.TryGetProperty("beam", out _)))
    {
        return Fail("reference.json has no beam-search output; re-run export_marian.py --reference-only, or pass --beams 1.");
    }

    report.AppendLine($"| Source | Instanslator | PyTorch {decoding} | Tokens | Text | ms |");
    report.AppendLine("|---|---|---|---|---|---|");

    foreach (var sample in samples)
    {
        var source = sample.GetProperty("source").GetString()!;
        var expectedIds = sample.GetProperty("input_ids").EnumerateArray().Select(e => e.GetInt64()).ToArray();
        var expectedText = sample.GetProperty(decoding).GetString()!;

        var result = translator.Translate(normalizer.Normalize(source));
        bool idsOk = result.InputIds.SequenceEqual(expectedIds);
        bool textOk = result.Text == expectedText;
        idsMatched += idsOk ? 1 : 0;
        textMatched += textOk ? 1 : 0;
        totalOutTokens += result.OutputTokens;
        totalMs += result.TotalTime.TotalMilliseconds;

        Console.WriteLine($"  {source}");
        Console.WriteLine($"→ {result.Text}");
        Console.WriteLine($"  {result.TotalTime.TotalMilliseconds:F0} ms, {result.InputIds.Length} in / {result.OutputTokens} out tokens");
        if (!idsOk)
        {
            Console.WriteLine($"  ✗ token ids differ\n    ours:     [{string.Join(", ", result.InputIds)}]\n    expected: [{string.Join(", ", expectedIds)}]");
        }

        if (!textOk)
        {
            Console.WriteLine($"  ≠ PyTorch {decoding}: {expectedText}");
        }

        var piped = await service.TranslateAsync(source, pair);
        if (piped.Segments.Count > 1)
        {
            Console.WriteLine($"  ⇢ split into {piped.Segments.Count} sentences: {piped.Text}");
        }

        Console.WriteLine();
        report.AppendLine(
            $"| {source} | {result.Text} | {expectedText} | {(idsOk ? "✓" : "✗")} | {(textOk ? "✓" : "≠")} | {result.TotalTime.TotalMilliseconds:F0} |");
        if (piped.Segments.Count > 1)
        {
            report.AppendLine($"| ⇢ split into {piped.Segments.Count} sentences | {piped.Text} | | | | |");
        }
    }

    var summary =
        $"Tokenizer: {idsMatched}/{samples.Count} identical to Hugging Face. " +
        $"Translation: {textMatched}/{samples.Count} identical to PyTorch {decoding}. " +
        $"Average {totalMs / samples.Count:F0} ms per sample, {totalOutTokens / (totalMs / 1000):F0} output tokens/s.";
    Console.WriteLine(summary);
    report.AppendLine().AppendLine(summary);

    return idsMatched == samples.Count ? 0 : 1;
}

internal sealed class CliOptions
{
    public string ModelsRoot { get; private set; } = "models/translation";
    public LanguagePair? Pair { get; private set; }
    public TranslationQuality Quality { get; private set; } = TranslationQuality.Fast;
    public int? Beams { get; private set; }
    public List<string> Texts { get; } = [];
    public bool List { get; private set; }
    public bool Check { get; private set; }
    public bool Interactive { get; private set; }
    public string? ReportPath { get; private set; }

    public static bool TryParse(string[] args, out CliOptions options, out string? error)
    {
        options = new CliOptions();
        error = null;
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new FormatException($"{args[i]} needs a value.");
                switch (args[i])
                {
                    case "--models": options.ModelsRoot = Next(); break;
                    case "--pair": options.Pair = LanguagePair.Parse(Next()); break;
                    case "--quality": options.Quality = Enum.Parse<TranslationQuality>(Next(), ignoreCase: true); break;
                    case "--text": options.Texts.Add(Next()); break;
                    case "--beams": options.Beams = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--list": options.List = true; break;
                    case "--check": options.Check = true; break;
                    case "--interactive": options.Interactive = true; break;
                    case "--report": options.ReportPath = Next(); break;
                    case "-h" or "--help": return false;
                    default: error = $"Unknown argument '{args[i]}'."; return false;
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            error = ex.Message;
            return false;
        }

        if (!options.List && options.Pair is null)
        {
            error = "--pair is required (or use --list).";
            return false;
        }

        return true;
    }

    public static void PrintUsage() => Console.WriteLine("""
        Usage: Instanslator.Spike.Translation --pair <src-tgt> [options]

          --pair <src-tgt>     Language pair, e.g. en-ru or he-en
          --models <dir>       Translation models folder (default: models/translation)
          --quality <q>        fast (int8) or accurate (fp32); default fast
          --beams <n>          Beam search width; 1 is greedy (default: the model's own, 4 for Opus-MT)
          --text <text>        Translate this text (repeatable)
          --check              Compare against the model's reference.json (default when no --text)
          --interactive        Read lines from the console and translate them
          --report <file>      Also write results as Markdown (handy for viewing Hebrew)
          --list               List installed models
        """);
}
