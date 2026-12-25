// Unpacks a folder of an AppImage (a Linux program with a SquashFS image behind it, DiskImageSquashFs) for the engine
// installer, without running it: unlike an archive a user drops, it keeps what a program needs, the Unix permissions and
// the links between its libraries.
//
// Links are made last, so nothing is ever written through one, and only those that stay inside the folder: a relative
// target that doesn't climb out of it. On Windows, where links need rights of their own, a link becomes a copy of its file.

namespace Filee.Engines.Archives;

/// <summary>Unpacks AppImages for the engine installer.</summary>
internal static class AppImage
{
    private const int MaxLinks = 40;

    /// <summary>
    /// Writes what is in <paramref name="part"/> (a folder at the image's top) into <paramref name="folder"/>, which is
    /// created. Returns the links left out because they lead outside it.
    /// </summary>
    /// <exception cref="InvalidDataException">The file has no SquashFS image, is damaged, or lacks the folder.</exception>
    public static IReadOnlyList<string> Extract(string file, string part, string folder, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(file);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var start = DiskImageSquashFs.Find(stream) ?? throw ArchiveSafety.NotAnArchive(name);
        var guard = new DiskImageGuard(name, cancellationToken);
        guard.Allow(long.MaxValue);
        using var image = new DiskImageSquashFs(new DiskImageStream(stream, start, stream.Length - start, guard), name);

        var entries = image.Entries(withTargets: true, cancellationToken).Where(e => e.Path.StartsWith(part + "/", StringComparison.Ordinal))
            .Select(e => e with { Path = e.Path[(part.Length + 1)..] }).ToList();
        if (entries.Count == 0)
            throw ArchiveSafety.Damaged(name, $"it has no \"{part}\" folder");
        ArchiveSafety.CheckListing([.. entries.Select(e => new ArchiveItem(e.Path, e.Kind == SquashFsKind.Folder, e.Size, IsLink: e.Kind == SquashFsKind.Link))],
            name, stream.Length, folder);

        Directory.CreateDirectory(folder);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(folder, entry.Path);
            if (entry.Kind == SquashFsKind.Folder)
                Directory.CreateDirectory(path);
            else if (entry.Kind == SquashFsKind.File)
                Write(entry, path);
        }

        var links = entries.Where(e => e.Kind == SquashFsKind.Link).ToDictionary(e => e.Path, e => Resolve(e.Path, e.Target!));
        foreach (var entry in entries.Where(e => e.Kind == SquashFsKind.Link && links[e.Path] is not null))
        {
            var path = Path.Combine(folder, entry.Path);
            if (!OperatingSystem.IsWindows())
                File.CreateSymbolicLink(path, entry.Target!);
            else if (Follow(entry.Path, links) is { } target && File.Exists(Path.Combine(folder, target)))
                File.Copy(Path.Combine(folder, target), path);
        }
        return [.. links.Where(l => l.Value is null).Select(l => l.Key)];
    }

    private static void Write(SquashFsEntry entry, string path)
    {
        // A name that clashes with one written before is an error, not a silent overwrite.
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var data = entry.Open!())
        {
            data.CopyTo(output, 1 << 17);
            if (output.Length != entry.Size)
                throw new EndOfStreamException($"{entry.Path} ends early.");
        }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, (UnixFileMode)(entry.Mode & 0x1FF) | UnixFileMode.UserRead | UnixFileMode.UserWrite);
        if (entry.Modified is { } modified)
            File.SetLastWriteTime(path, modified);
    }

    /// <summary>
    /// Where a link at <paramref name="path"/> leads, by names alone; null when that is, or may be, outside the folder: ".."
    /// after a name goes up from wherever that name leads, which may be another link.
    /// </summary>
    internal static string? Resolve(string path, string target)
    {
        if (target.StartsWith('/') || target.Contains('\0'))
            return null;
        var at = path.Split('/')[..^1].ToList();
        var named = false;
        foreach (var part in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (named || at.Count == 0)
                    return null;
                at.RemoveAt(at.Count - 1);
            }
            else if (part != ".")
            {
                at.Add(part);
                named = true;
            }
        }
        return string.Join('/', at);
    }

    /// <summary>The file a link leads to over other links; null for a loop, or when it leaves the folder.</summary>
    private static string? Follow(string path, Dictionary<string, string?> links)
    {
        string? at = path;
        for (var i = 0; i < MaxLinks && at is not null; i++)
        {
            if (!links.TryGetValue(at, out var next))
                return at;
            at = next;
        }
        return null;
    }
}
