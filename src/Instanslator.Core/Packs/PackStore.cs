using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Instanslator.Core.Translation;

namespace Instanslator.Core.Packs;

/// <summary>A file in the pack repository, as the Hugging Face tree API reports it.</summary>
/// <param name="Path">Path in the repository, e.g. "translation/he-en/vocab.json".</param>
/// <param name="GitOid">Git blob SHA-1 of the file; for LFS files it is that of the pointer, not the content.</param>
/// <param name="Sha256">SHA-256 of the content, for LFS files only.</param>
public sealed record PackFile(string Path, long Size, string GitOid, string? Sha256);

/// <summary>A pack on this computer and its size in bytes.</summary>
public sealed record InstalledPack(string Pack, long Size);

/// <summary>Every file in the pack repository. A pack is a folder or a single file in it.</summary>
public sealed class PackIndex(IReadOnlyList<PackFile> files)
{
    public IReadOnlyList<PackFile> Files { get; } = files;

    /// <summary>Pairs with a translation pack ("translation/he-en/…").</summary>
    public IReadOnlyList<LanguagePair> TranslationPairs { get; } =
    [
        .. files
            .Select(f => f.Path.Split('/'))
            .Where(parts => parts.Length == 3 && parts[0] == "translation")
            .Select(parts => parts[1])
            .Distinct()
            .Select(LanguagePair.Parse),
    ];

    /// <summary>The files of a pack: the file at <paramref name="pack"/>, or every file below that folder.</summary>
    public IReadOnlyList<PackFile> FilesOf(string pack) =>
        [.. Files.Where(f => f.Path == pack || f.Path.StartsWith(pack + "/", StringComparison.Ordinal))];

    public long SizeOf(string pack) => FilesOf(pack).Sum(f => f.Size);
}

/// <summary>
/// Downloads packs from the Hugging Face repository into the models folder, keeping its layout
/// (translation/he-en/, ocr/tesseract/heb.traineddata), and removes them again.
/// Every file is checked against the checksum the Hub reports; a pack only replaces what is
/// installed once all its files have arrived intact.
/// </summary>
public sealed class PackStore(HttpClient http, string modelsRoot, string repo = PackStore.DefaultRepo)
{
    public const string DefaultRepo = "Player1IL/instanslator-packs";

    private const string Hub = "https://huggingface.co";

    public string ModelsRoot { get; } = Path.GetFullPath(modelsRoot);

    public static string TranslationPack(LanguagePair pair) => $"translation/{pair}";

    /// <summary>Tesseract data uses its own three-letter codes: "heb", "eng".</summary>
    public static string TesseractPack(string tesseractLanguage) => $"ocr/tesseract/{tesseractLanguage}.traineddata";

    public async Task<PackIndex> GetIndexAsync(CancellationToken cancellationToken = default)
    {
        // shortcut: reads the first page of the tree API (1000 entries); follow its Link header once the repo grows past that.
        var json = await http.GetStringAsync(new Uri($"{Hub}/api/models/{repo}/tree/main?recursive=true"), cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var files = new List<PackFile>();
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (entry.GetProperty("type").GetString() != "file")
            {
                continue;
            }

            string? sha256 = entry.TryGetProperty("lfs", out var lfs) && lfs.ValueKind == JsonValueKind.Object
                ? lfs.GetProperty("oid").GetString()
                : null;
            files.Add(new PackFile(entry.GetProperty("path").GetString()!, entry.GetProperty("size").GetInt64(), entry.GetProperty("oid").GetString()!, sha256));
        }

        return new PackIndex(files);
    }

    /// <summary>Installed translation models and Tesseract data files, however they got there (download or export).</summary>
    public IReadOnlyList<InstalledPack> ListInstalled()
    {
        var packs = new List<InstalledPack>();
        var translation = Path.Combine(ModelsRoot, "translation");
        if (Directory.Exists(translation))
        {
            packs.AddRange(
                from dir in Directory.EnumerateDirectories(translation)
                where File.Exists(Path.Combine(dir, ModelManifest.FileName))
                let size = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
                select new InstalledPack($"translation/{Path.GetFileName(dir)}", size));
        }

        var tesseract = Path.Combine(ModelsRoot, "ocr", "tesseract");
        if (Directory.Exists(tesseract))
        {
            packs.AddRange(new DirectoryInfo(tesseract).EnumerateFiles("*.traineddata").Select(f => new InstalledPack($"ocr/tesseract/{f.Name}", f.Length)));
        }

        return [.. packs.OrderBy(p => p.Pack, StringComparer.Ordinal)];
    }

    public bool IsInstalled(string pack) => File.Exists(LocalPath(pack)) || Directory.Exists(LocalPath(pack));

    /// <summary>Downloads a pack, replacing an installed copy. Progress goes from 0 to 1.</summary>
    public async Task InstallAsync(PackIndex index, string pack, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var files = index.FilesOf(pack);
        if (files.Count == 0)
        {
            throw new InvalidOperationException($"The pack repository has no '{pack}'.");
        }

        var staging = Path.Combine(ModelsRoot, ".staging", Guid.NewGuid().ToString("N"));
        try
        {
            long total = Math.Max(1, files.Sum(f => f.Size)), done = 0;
            foreach (var file in files)
            {
                var target = Inside(staging, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await DownloadAsync(file, target, written => progress?.Report((double)(done + written) / total), cancellationToken).ConfigureAwait(false);
                done += file.Size;
            }

            var final = LocalPath(pack);
            Directory.CreateDirectory(Path.GetDirectoryName(final)!);
            if (files is [var single] && single.Path == pack)
            {
                File.Move(Inside(staging, pack), final, overwrite: true);
            }
            else
            {
                if (Directory.Exists(final))
                {
                    Directory.Delete(final, recursive: true);
                }

                Directory.Move(Inside(staging, pack), final);
            }
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    /// <summary>Deletes an installed pack. Whatever uses its files must have released them.</summary>
    public void Remove(string pack)
    {
        var path = LocalPath(pack);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
        else if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private string LocalPath(string pack) => Inside(ModelsRoot, pack);

    // Paths come from the network: never let one point outside the folder it belongs in.
    private static string Inside(string root, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        return path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? path
            : throw new InvalidDataException($"'{relative}' points outside {root}.");
    }

    private async Task DownloadAsync(PackFile file, string target, Action<long> reportWritten, CancellationToken cancellationToken)
    {
        var url = new Uri($"{Hub}/{repo}/resolve/main/{string.Join('/', file.Path.Split('/').Select(Uri.EscapeDataString))}");
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        // LFS files are checked by SHA-256; small files by their git blob id: SHA-1 of "blob <size>\0" + content.
        using var hash = IncrementalHash.CreateHash(file.Sha256 is null ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256);
        if (file.Sha256 is null)
        {
            hash.AppendData(Encoding.ASCII.GetBytes($"blob {file.Size}\0"));
        }

        long written = 0;
        var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (source.ConfigureAwait(false))
        {
            var output = File.Create(target);
            await using (output.ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, read);
                    written += read;
                    reportWritten(written);
                }
            }
        }

        var expected = file.Sha256 ?? file.GitOid;
        if (written != file.Size || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"{file.Path} arrived damaged (size or checksum differs from the repository). Try again.");
        }
    }
}
