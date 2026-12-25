using Instanslator.Core.Packs;

namespace Instanslator.Core.Tests.Packs;

public sealed class ModelsFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "instanslator-move-" + Guid.NewGuid().ToString("N"));

    private string From => Path.Combine(_root, "from");

    private string To => Path.Combine(_root, "to");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ModelsFolderTests()
    {
        Directory.CreateDirectory(Path.Combine(From, "translation", "he-en"));
        File.WriteAllText(Path.Combine(From, "translation", "he-en", "manifest.json"), "{}");
        Directory.CreateDirectory(Path.Combine(From, "ocr", "tesseract"));
        File.WriteAllText(Path.Combine(From, "ocr", "tesseract", "heb.traineddata"), "heb");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task On_the_same_drive_everything_is_moved()
    {
        await ModelsFolder.MoveContentsAsync(From, To, cancellationToken: Ct);

        AssertMoved();
    }

    [Fact]
    public void Across_drives_everything_is_copied_then_the_originals_deleted()
    {
        Directory.CreateDirectory(To);
        var progress = new List<double>();

        ModelsFolder.CopyThenDelete(From, To, new SyncProgress(progress.Add), Ct);

        AssertMoved();
        Assert.Equal(1.0, progress[^1]);
    }

    [Fact]
    public void A_failed_copy_is_removed_and_the_originals_stay()
    {
        Directory.CreateDirectory(To);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() => ModelsFolder.CopyThenDelete(From, To, null, cancelled.Token));

        Assert.True(ModelsFolder.IsEmpty(To));
        Assert.Equal("heb", File.ReadAllText(Path.Combine(From, "ocr", "tesseract", "heb.traineddata")));
    }

    [Fact]
    public async Task Refuses_a_folder_that_is_not_empty_or_inside_the_current_one()
    {
        Directory.CreateDirectory(To);
        File.WriteAllText(Path.Combine(To, "other.txt"), "x");

        await Assert.ThrowsAsync<IOException>(() => ModelsFolder.MoveContentsAsync(From, To, cancellationToken: Ct));
        await Assert.ThrowsAsync<IOException>(() => ModelsFolder.MoveContentsAsync(From, Path.Combine(From, "inner"), cancellationToken: Ct));
        Assert.True(File.Exists(Path.Combine(From, "translation", "he-en", "manifest.json")));
    }

    private void AssertMoved()
    {
        Assert.Equal("{}", File.ReadAllText(Path.Combine(To, "translation", "he-en", "manifest.json")));
        Assert.Equal("heb", File.ReadAllText(Path.Combine(To, "ocr", "tesseract", "heb.traineddata")));
        Assert.True(ModelsFolder.IsEmpty(From));
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
