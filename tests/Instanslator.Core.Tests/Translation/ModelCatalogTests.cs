using Instanslator.Core.Translation;

namespace Instanslator.Core.Tests.Translation;

public sealed class ModelCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "instanslator-tests", Guid.NewGuid().ToString("N"));

    public ModelCatalogTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Finds_models_and_reports_unusable_folders()
    {
        WriteManifest("en-ru", """{ "engine": "marian-onnx", "model_id": "Helsinki-NLP/opus-mt-en-ru", "source": "en", "target": "ru" }""");
        WriteManifest("broken", """{ "model_id": "x", "source": "en", "target": "ru" }""");
        WriteManifest("not-json", "{ nope");
        Directory.CreateDirectory(Path.Combine(_root, "no-manifest"));

        var catalog = ModelCatalog.Scan(_root);

        var model = Assert.Single(catalog.Models);
        Assert.Equal("marian-onnx", model.EngineId);
        Assert.Equal("Helsinki-NLP/opus-mt-en-ru", model.ModelId);
        Assert.Equal(new LanguagePair("en", "ru"), model.Pair);
        Assert.Equal(Path.Combine(_root, "en-ru"), model.Location);

        Assert.Equal(3, catalog.Problems.Count);
        Assert.Contains(catalog.Problems, p => p.Contains("broken") && p.Contains("engine"));
        Assert.Contains(catalog.Problems, p => p.Contains("not-json"));
        Assert.Contains(catalog.Problems, p => p.Contains("no-manifest"));
    }

    [Fact]
    public void Missing_models_folder_is_a_problem_not_an_exception()
    {
        var catalog = ModelCatalog.Scan(Path.Combine(_root, "does-not-exist"));
        Assert.Empty(catalog.Models);
        Assert.Single(catalog.Problems);
    }

    private void WriteManifest(string folder, string json)
    {
        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, ModelManifest.FileName), json);
    }
}
