using System.Text.Json;

namespace Instanslator.Core.Translation;

/// <summary>
/// The manifest.json every model folder carries. It is engine-neutral: it says which engine
/// loads the folder and which direction it translates; the engine reads its own files from there.
/// </summary>
/// <example>{ "engine": "marian-onnx", "model_id": "Helsinki-NLP/opus-mt-en-ru", "source": "en", "target": "ru" }</example>
public sealed record ModelManifest(string Engine, string ModelId, LanguagePair Pair)
{
    public const string FileName = "manifest.json";

    public static ModelManifest Load(string modelDir)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(modelDir, FileName)));
        var root = doc.RootElement;

        string Get(string name) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s
                ? s
                : throw new InvalidDataException($"{FileName} is missing '{name}'.");

        return new ModelManifest(Get("engine"), Get("model_id"), new LanguagePair(Get("source"), Get("target")));
    }
}

/// <summary>The models installed under the models folder: one sub-folder per model, each with a manifest.json.</summary>
public sealed class ModelCatalog
{
    public ModelCatalog(IReadOnlyList<TranslationModel> models, IReadOnlyList<string>? problems = null)
    {
        Models = models;
        Problems = problems ?? [];
    }

    public static ModelCatalog Empty { get; } = new([]);

    public IReadOnlyList<TranslationModel> Models { get; }

    /// <summary>Folders that were skipped, and why. Shown to the user rather than thrown.</summary>
    public IReadOnlyList<string> Problems { get; }

    public static ModelCatalog Scan(string modelsRoot)
    {
        if (!Directory.Exists(modelsRoot))
        {
            return new ModelCatalog([], [$"Models folder not found: {modelsRoot}"]);
        }

        var models = new List<TranslationModel>();
        var problems = new List<string>();
        foreach (var dir in Directory.EnumerateDirectories(modelsRoot).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(Path.Combine(dir, ModelManifest.FileName)))
            {
                problems.Add($"{dir}: no {ModelManifest.FileName}");
                continue;
            }

            try
            {
                var manifest = ModelManifest.Load(dir);
                models.Add(new TranslationModel(manifest.Engine, manifest.ModelId, manifest.Pair, dir));
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or ArgumentException)
            {
                problems.Add($"{dir}: {ex.Message}");
            }
        }

        return new ModelCatalog(models, problems);
    }
}
