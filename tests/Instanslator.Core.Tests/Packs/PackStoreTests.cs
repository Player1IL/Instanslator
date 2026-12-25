using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Instanslator.Core.Packs;
using Instanslator.Core.Translation;

namespace Instanslator.Core.Tests.Packs;

public sealed class PackStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "instanslator-packs-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHub _hub = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Index_lists_the_translation_pairs()
    {
        _hub.Add("translation/he-en/manifest.json", "{}");
        _hub.Add("translation/he-en/model.onnx", "weights", lfs: true);
        _hub.Add("translation/en-ru/manifest.json", "{}");
        _hub.Add("ocr/tesseract/heb.traineddata", "heb", lfs: true);

        var index = await Store().GetIndexAsync(Ct);

        Assert.Equal([new LanguagePair("he", "en"), new LanguagePair("en", "ru")], index.TranslationPairs);
        Assert.Equal(2, index.FilesOf("translation/he-en").Count);
        Assert.Equal("heb".Length, index.SizeOf(PackStore.TesseractPack("heb")));
    }

    [Fact]
    public async Task Install_checks_both_kinds_of_checksum_and_replaces_the_old_copy()
    {
        _hub.Add("translation/he-en/manifest.json", "{\"engine\":\"x\"}");
        _hub.Add("translation/he-en/model.onnx", "weights", lfs: true);
        _hub.Add("translation/he-enx/other.json", "not part of he-en");
        var stale = Path.Combine(_root, "translation", "he-en", "stale.onnx");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        await File.WriteAllTextAsync(stale, "old", Ct);
        var store = Store();
        var progress = new List<double>();

        await store.InstallAsync(await store.GetIndexAsync(Ct), "translation/he-en", new SyncProgress(progress.Add), Ct);

        var installed = Path.Combine(_root, "translation", "he-en");
        Assert.Equal(["manifest.json", "model.onnx"], Directory.GetFiles(installed).Select(Path.GetFileName).Order());
        Assert.Equal("weights", await File.ReadAllTextAsync(Path.Combine(installed, "model.onnx"), Ct));
        Assert.Equal(1.0, progress[^1]);
        Assert.False(Directory.Exists(Path.Combine(_root, "translation", "he-enx")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, ".staging")));
    }

    [Fact]
    public async Task A_single_file_pack_installs_as_a_file_and_can_be_removed()
    {
        _hub.Add("ocr/tesseract/heb.traineddata", "heb", lfs: true);
        var store = Store();
        var pack = PackStore.TesseractPack("heb");

        await store.InstallAsync(await store.GetIndexAsync(Ct), pack, cancellationToken: Ct);
        Assert.True(File.Exists(Path.Combine(_root, "ocr", "tesseract", "heb.traineddata")));
        Assert.True(store.IsInstalled(pack));

        store.Remove(pack);
        Assert.False(store.IsInstalled(pack));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_damaged_file_installs_nothing_and_keeps_the_old_copy(bool lfs)
    {
        _hub.Add("translation/he-en/manifest.json", "{}");
        _hub.Add("translation/he-en/model.onnx", "weights", lfs);
        _hub.Damage("translation/he-en/model.onnx");
        var old = Path.Combine(_root, "translation", "he-en", "model.onnx");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        await File.WriteAllTextAsync(old, "old", Ct);
        var store = Store();

        await Assert.ThrowsAsync<InvalidDataException>(async () => await store.InstallAsync(await store.GetIndexAsync(Ct), "translation/he-en", cancellationToken: Ct));

        Assert.Equal("old", await File.ReadAllTextAsync(old, Ct));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, ".staging")));
    }

    [Fact]
    public async Task Paths_that_leave_the_models_folder_are_refused()
    {
        _hub.Add("translation/../../evil.txt", "x");
        var store = Store();

        await Assert.ThrowsAsync<InvalidDataException>(async () => await store.InstallAsync(await store.GetIndexAsync(Ct), "translation/../../evil.txt", cancellationToken: Ct));
        Assert.Throws<InvalidDataException>(() => store.Remove("../outside"));
    }

    private PackStore Store() => new(new HttpClient(_hub), _root, "me/packs");

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>Serves a tree listing and file downloads the way the Hugging Face Hub does.</summary>
    private sealed class FakeHub : HttpMessageHandler
    {
        private readonly List<(string Path, byte[] Content, bool Lfs)> _files = [];
        private readonly HashSet<string> _damaged = [];

        public void Add(string path, string content, bool lfs = false) => _files.Add((path, Encoding.UTF8.GetBytes(content), lfs));

        public void Damage(string path) => _damaged.Add(path);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (url == "https://huggingface.co/api/models/me/packs/tree/main?recursive=true")
            {
                var tree = _files.Select(f => new Dictionary<string, object>
                {
                    ["type"] = "file",
                    ["path"] = f.Path,
                    ["size"] = f.Content.Length,
                    ["oid"] = f.Lfs ? "0000" : GitOid(f.Content),
                    ["lfs"] = f.Lfs ? new { oid = Convert.ToHexStringLower(SHA256.HashData(f.Content)), size = f.Content.Length } : null!,
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(tree)) });
            }

            const string prefix = "https://huggingface.co/me/packs/resolve/main/";
            var file = _files.FirstOrDefault(f => url == prefix + f.Path);
            if (file.Content is null)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var body = _damaged.Contains(file.Path) ? [.. file.Content[..^1], (byte)'X'] : file.Content;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }

        private static string GitOid(byte[] content) =>
            Convert.ToHexStringLower(SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {content.Length}\0"), .. content]));
    }
}
