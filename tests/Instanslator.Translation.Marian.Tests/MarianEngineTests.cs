using System.Text.Json;
using Instanslator.Core.Text;
using Instanslator.Core.Translation;

namespace Instanslator.Translation.Marian.Tests;

/// <summary>
/// Checks the Marian engine against reference.json, which tools/model-export writes with PyTorch and
/// Hugging Face. Runs for every exported Marian model in models/ that has a reference.json, so newly
/// exported pairs are covered without editing this file. Skipped when there are none.
/// </summary>
public class MarianEngineTests
{
    private const string NoModels = "(no exported models)";

    public static TheoryData<string> ExportedModels()
    {
        var folders = new TheoryData<string>();
        var root = ModelsRoot();
        if (Directory.Exists(root))
        {
            foreach (var dir in Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (IsMarianModelWithReference(dir))
                {
                    folders.Add(Path.GetFileName(dir));
                }
            }
        }

        if (folders.Count == 0)
        {
            folders.Add(NoModels);
        }

        return folders;
    }

    [Theory]
    [MemberData(nameof(ExportedModels))]
    public void Fp32_greedy_matches_hugging_face_exactly(string folder)
    {
        var (model, samples) = LoadOrSkip(folder);
        using var translator = MarianTranslator.Load(model, MarianTranslator.Fp32, numBeams: 1);
        var normalizer = TextNormalizers.For(model.Pair.Source);

        foreach (var sample in samples)
        {
            var result = translator.Translate(normalizer.Normalize(sample.Source), cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(sample.InputIds, result.InputIds);
            Assert.Equal(sample.Greedy, result.Text);
        }
    }

    [Theory]
    [MemberData(nameof(ExportedModels))]
    public void Fp32_beam_search_matches_hugging_face_exactly(string folder)
    {
        var (model, samples) = LoadOrSkip(folder);
        if (samples.All(s => s.Beam is null))
        {
            Assert.Skip($"{folder}/reference.json has no beam-search output (re-run export_marian.py --reference-only).");
        }

        using var translator = MarianTranslator.Load(model, MarianTranslator.Fp32);
        Assert.True(translator.NumBeams > 1, "Opus-MT models ask for beam search in generation_config.json.");
        var normalizer = TextNormalizers.For(model.Pair.Source);

        var mismatches = samples
            .Where(s => s.Beam is not null)
            .Select(s => (s.Beam, Actual: translator.Translate(normalizer.Normalize(s.Source), cancellationToken: TestContext.Current.CancellationToken).Text))
            .Where(x => x.Beam != x.Actual)
            .Select(x => $"expected: {x.Beam}\nactual:   {x.Actual}")
            .ToList();
        Assert.True(mismatches.Count == 0, string.Join("\n\n", mismatches));
    }

    [Fact]
    public void Beam_search_finds_the_medical_term_greedy_misses()
    {
        var dir = Path.Combine(ModelsRoot(), "he-en");
        if (!File.Exists(Path.Combine(dir, ModelManifest.FileName)))
        {
            Assert.Skip("models/translation/he-en is not exported.");
        }

        var manifest = ModelManifest.Load(dir);
        using var translator = MarianTranslator.Load(new TranslationModel(manifest.Engine, manifest.ModelId, manifest.Pair, dir), MarianTranslator.PickVariant(dir, TranslationQuality.Fast));
        const string source = "הוראות שימוש לביצוע בדיקת דם סמוי בצואה";

        var greedy = translator.Translate(source, cancellationToken: TestContext.Current.CancellationToken, numBeams: 1);
        var beam = translator.Translate(source, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains("latent", greedy.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("occult", beam.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(4, beam.Beams);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Output_stops_at_the_token_limit(int beams)
    {
        var dir = Path.Combine(ModelsRoot(), "he-en");
        if (!File.Exists(Path.Combine(dir, ModelManifest.FileName)))
        {
            Assert.Skip("models/translation/he-en is not exported.");
        }

        var manifest = ModelManifest.Load(dir);
        using var translator = MarianTranslator.Load(new TranslationModel(manifest.Engine, manifest.ModelId, manifest.Pair, dir), MarianTranslator.PickVariant(dir, TranslationQuality.Fast));

        var result = translator.Translate("הוראות שימוש לביצוע בדיקת דם סמוי בצואה", maxNewTokens: 3, cancellationToken: TestContext.Current.CancellationToken, numBeams: beams);

        Assert.InRange(result.OutputTokens, 1, 3);
        Assert.False(string.IsNullOrWhiteSpace(result.Text));
    }

    [Theory]
    [MemberData(nameof(ExportedModels))]
    public void Int8_tokenizes_identically_and_translates(string folder)
    {
        var (model, samples) = LoadOrSkip(folder);
        using var translator = MarianTranslator.Load(model, MarianTranslator.Int8);
        var normalizer = TextNormalizers.For(model.Pair.Source);

        foreach (var sample in samples)
        {
            var result = translator.Translate(normalizer.Normalize(sample.Source), cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(sample.InputIds, result.InputIds);
            Assert.False(string.IsNullOrWhiteSpace(result.Text));
        }
    }

    [Fact]
    public async Task Works_through_the_translation_service()
    {
        var root = ModelsRoot();
        if (!File.Exists(Path.Combine(root, "en-ru", ModelManifest.FileName)))
        {
            Assert.Skip("models/translation/en-ru is not exported (run tools/model-export/export-models.ps1).");
        }

        using var service = new TranslationService([new MarianEngine()], ModelCatalog.Scan(root));
        var response = await service.TranslateAsync(
            "Are you sure you want to delete this item? This action cannot be undone.",
            new LanguagePair("en", "ru"),
            TestContext.Current.CancellationToken);

        // Split into two sentences, so the second one is no longer dropped by the model.
        Assert.Equal(2, response.Segments.Count);
        Assert.All(response.Segments, s => Assert.False(string.IsNullOrWhiteSpace(s.Text)));
        Assert.Equal(MarianEngine.EngineId, response.Model.EngineId);
    }

    [Fact]
    public void Quality_picks_the_matching_files()
    {
        var dir = Path.Combine(ModelsRoot(), "en-ru");
        if (!File.Exists(Path.Combine(dir, "encoder_model_int8.onnx")) || !File.Exists(Path.Combine(dir, "encoder_model.onnx")))
        {
            Assert.Skip("models/translation/en-ru needs both fp32 and int8 files.");
        }

        Assert.Equal(MarianTranslator.Int8, MarianTranslator.PickVariant(dir, TranslationQuality.Fast));
        Assert.Equal(MarianTranslator.Fp32, MarianTranslator.PickVariant(dir, TranslationQuality.Accurate));
    }

    private static (TranslationModel Model, List<ReferenceSample> Samples) LoadOrSkip(string folder)
    {
        var dir = Path.Combine(ModelsRoot(), folder);
        if (folder == NoModels || !IsMarianModelWithReference(dir))
        {
            Assert.Skip("No exported Marian models with reference.json (run tools/model-export/export-models.ps1).");
        }

        var manifest = ModelManifest.Load(dir);
        var model = new TranslationModel(manifest.Engine, manifest.ModelId, manifest.Pair, dir);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "reference.json")));
        var samples = doc.RootElement.GetProperty("samples").EnumerateArray()
            .Select(s => new ReferenceSample(
                s.GetProperty("source").GetString()!,
                [.. s.GetProperty("input_ids").EnumerateArray().Select(e => e.GetInt64())],
                s.GetProperty("greedy").GetString()!,
                s.TryGetProperty("beam", out var beam) ? beam.GetString() : null))
            .ToList();
        return (model, samples);
    }

    private static bool IsMarianModelWithReference(string dir)
    {
        if (!File.Exists(Path.Combine(dir, "reference.json")) || !File.Exists(Path.Combine(dir, ModelManifest.FileName)))
        {
            return false;
        }

        try
        {
            return ModelManifest.Load(dir).Engine == MarianEngine.EngineId;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The repository's models/translation folder, found by walking up to Instanslator.slnx.</summary>
    private static string ModelsRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Instanslator.slnx")))
            {
                return Path.Combine(dir.FullName, "models", "translation");
            }
        }

        throw new InvalidOperationException("Could not find the repository root (Instanslator.slnx).");
    }

    private sealed record ReferenceSample(string Source, long[] InputIds, string Greedy, string? Beam);
}
