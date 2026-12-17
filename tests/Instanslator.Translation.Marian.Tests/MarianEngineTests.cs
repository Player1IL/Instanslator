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
    public void Fp32_matches_hugging_face_exactly(string folder)
    {
        var (model, samples) = LoadOrSkip(folder);
        using var translator = MarianTranslator.Load(model, MarianTranslator.Fp32);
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
                s.GetProperty("greedy").GetString()!))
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

    private sealed record ReferenceSample(string Source, long[] InputIds, string Greedy);
}
