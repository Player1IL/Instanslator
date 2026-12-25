namespace Instanslator.Core.Packs;

/// <summary>Moves the models folder to a new place.</summary>
public static class ModelsFolder
{
    public static long SizeOf(string folder) =>
        Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;

    public static bool IsEmpty(string folder) => !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any();

    /// <summary>
    /// Moves everything in <paramref name="from"/> into the empty folder <paramref name="to"/>. On the same
    /// drive the entries are renamed in place. On another drive they are copied first, and the originals
    /// are deleted only once everything has arrived; if the copy fails, it is removed and nothing is lost.
    /// </summary>
    public static async Task MoveContentsAsync(string from, string to, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(from));
        to = Path.TrimEndingDirectorySeparator(Path.GetFullPath(to));
        if (IsSameOrInside(to, from) || IsSameOrInside(from, to))
        {
            throw new IOException("The new folder can't be the current one, inside it, or around it.");
        }

        if (!IsEmpty(to))
        {
            throw new IOException($"{to} is not empty.");
        }

        Directory.CreateDirectory(to);
        if (string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase))
        {
            RenameAll(from, to);
            progress?.Report(1);
            return;
        }

        long needed = SizeOf(from);
        long free = new DriveInfo(Path.GetPathRoot(to)!).AvailableFreeSpace;
        if (free < needed)
        {
            throw new IOException($"Not enough space on {Path.GetPathRoot(to)}: {needed / (1024 * 1024)} MB needed, {free / (1024 * 1024)} MB free.");
        }

        await Task.Run(() => CopyThenDelete(from, to, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Copies every file, then deletes the originals. Internal so tests can run it on one drive.</summary>
    internal static void CopyThenDelete(string from, string to, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var files = new DirectoryInfo(from).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        long total = Math.Max(1, files.Sum(f => f.Length)), done = 0;
        try
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = Path.Combine(to, Path.GetRelativePath(from, file.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                file.CopyTo(target);
                done += file.Length;
                progress?.Report((double)done / total);
            }
        }
        catch
        {
            // `to` was empty: removing everything in it removes exactly the partial copy.
            DeleteEntries(to);
            throw;
        }

        // Everything is safe in `to` now; an original that can't be deleted is only wasted space.
        try
        {
            DeleteEntries(from);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void RenameAll(string from, string to)
    {
        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(from).ToList())
            {
                var target = Path.Combine(to, Path.GetFileName(entry));
                if (Directory.Exists(entry))
                {
                    Directory.Move(entry, target);
                }
                else
                {
                    File.Move(entry, target);
                }

                moved.Add((entry, target));
            }
        }
        catch
        {
            // Put back what already moved, so the packs stay in one place.
            foreach (var (original, target) in moved)
            {
                if (Directory.Exists(target))
                {
                    Directory.Move(target, original);
                }
                else
                {
                    File.Move(target, original);
                }
            }

            throw;
        }
    }

    private static void DeleteEntries(string folder)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder).ToList())
        {
            if (Directory.Exists(entry))
            {
                Directory.Delete(entry, recursive: true);
            }
            else
            {
                File.Delete(entry);
            }
        }
    }

    private static bool IsSameOrInside(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
