// File system helpers for the archive engine: copying with a size cap, unique names, and moving an unpacked folder
// into place (with the "one top folder is not nested twice" rule of the Extract preset).

using System.Buffers;

namespace Filee.Engines.Archives;

/// <summary>Copy, naming and folder-moving helpers.</summary>
internal static class ArchiveFiles
{
    /// <summary>
    /// macOS's <c>.DS_Store</c>: how Finder shows a folder, of no use to anyone who unpacks it. Left out of every archive
    /// made from a folder or another archive; one the user picked by itself still goes in (#2266).
    /// </summary>
    public static bool IsFinderFile(string path) => Path.GetFileName(path) == ".DS_Store" && File.Exists(path);

    /// <summary>Copies a stream, failing when it holds more than <paramref name="maxBytes"/> (a lying or damaged header).</summary>
    /// <param name="budget">Counts the bytes towards the extraction's bomb and free-space checks.</param>
    /// <param name="tooLarge">The error for more than <paramref name="maxBytes"/>, when it isn't a lying header.</param>
    public static long CopyLimited(Stream from, Stream to, long maxBytes, CancellationToken cancellationToken,
        Action<long>? progress = null, UnpackBudget? budget = null, Func<Exception>? tooLarge = null)
    {
        // Rented: archives of many small files call this once per file.
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            long total = 0;
            int read;
            while ((read = from.Read(buffer, 0, 1 << 16)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += read;
                if (total > maxBytes)
                    throw tooLarge?.Invoke() ?? new InvalidDataException("the data unpacks to more than the archive declares");
                budget?.Add(read);
                to.Write(buffer, 0, read);
                progress?.Invoke(read);
            }
            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>True when nothing is at <paramref name="path"/>.</summary>
    internal static bool IsFree(string path) => !File.Exists(path) && !Directory.Exists(path);

    /// <summary>
    /// <paramref name="path"/> if it is free, else "name_1.ext", "name_2.ext" … (as 7-Zip names clashing entries), so
    /// entries that differ only in case both survive on Windows (MsiPackage).
    /// </summary>
    public static string UniquePath(string path)
    {
        if (IsFree(path))
            return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var n = 1; ; n++)
        {
            var candidate = Path.Combine(dir, $"{stem}_{n}{ext}");
            if (IsFree(candidate))
                return candidate;
        }
    }

    /// <summary>
    /// The folder whose content forms the result of "Extract": the unpacked folder itself, or its only entry when that
    /// is a folder ("photos.zip" holding "photos/…" becomes "photos/…", not "photos/photos/…").
    /// </summary>
    public static string ContentRoot(string unpacked)
    {
        var entries = Directory.GetFileSystemEntries(unpacked);
        return entries.Length == 1 && Directory.Exists(entries[0]) ? entries[0] : unpacked;
    }

    /// <summary>
    /// Moves the folder <paramref name="source"/> to <paramref name="target"/>. An existing target (the preset
    /// overwrites) receives the files, replacing those with the same names; it is refused, before anything moves, when
    /// it or any folder in it the files would go into is a link or junction.
    /// </summary>
    public static void MoveFolder(string source, string target)
    {
        if (File.Exists(target))
            throw new IOException($"A file named {Path.GetFileName(target)} is in the way of the extracted folder.");
        if (!Directory.Exists(target))
        {
            try
            {
                Directory.Move(source, target);
                return;
            }
            catch (IOException) when (!SameVolume(source, target))
            {
                // Different drives: fall through to copying file by file.
            }
        }
        RefuseLinks(source, target);
        MergeInto(source, target);
    }

    /// <summary>
    /// Throws when <paramref name="target"/>, or a folder below it that a folder of <paramref name="source"/> merges
    /// into, is a link: the files would land wherever it points, outside the folder the user chose.
    /// </summary>
    private static void RefuseLinks(string source, string target)
    {
        RefuseLink(target);
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            var destination = Path.Combine(target, Path.GetFileName(dir));
            if (Directory.Exists(destination))
                RefuseLinks(dir, destination);
        }
    }

    private static void RefuseLink(string folder)
    {
        var info = new DirectoryInfo(folder);
        if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"{folder} is a link; Filee does not extract into links.");
    }

    private static void MergeInto(string source, string target)
    {
        RefuseLink(target); // again, in case one appeared since RefuseLinks
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Move(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            var destination = Path.Combine(target, Path.GetFileName(dir));
            if (File.Exists(destination))
                File.Delete(destination);
            if (!Directory.Exists(destination) && SameVolume(dir, destination))
                Directory.Move(dir, destination);
            else
                MergeInto(dir, destination);
        }
        Directory.SetLastWriteTime(target, Directory.GetLastWriteTime(source));
    }

    private static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Deletes a folder tree, ignoring failures (a scanner may still hold a file; temp is cleaned later).</summary>
    public static void TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Deletes a file, ignoring failures.</summary>
    public static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Free names for the files of one extraction: the path itself if it is free, else "name_1.ext", "name_2.ext" … (as
/// 7-Zip names clashing entries), so entries that differ only in case both survive on Windows. The next number to try
/// is kept per path, so a hundred thousand entries of one name cost a hundred thousand probes, not five billion.
/// </summary>
internal sealed class UniquePaths
{
    /// <summary>Path → the next number to try for it.</summary>
    private readonly Dictionary<string, int> _next = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="taken">Paths handed out already that may not be on disk yet (files still being written).</param>
    public string Get(string path, IReadOnlySet<string>? taken = null)
    {
        if (taken?.Contains(path) != true && ArchiveFiles.IsFree(path))
            return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var n = _next.GetValueOrDefault(path, 1); ; n++)
        {
            var candidate = Path.Combine(dir, $"{stem}_{n}{ext}");
            if (taken?.Contains(candidate) != true && ArchiveFiles.IsFree(candidate))
            {
                _next[path] = n + 1;
                return candidate;
            }
        }
    }
}

/// <summary>Write-only pass-through stream that computes the CRC-32 of what is written.</summary>
internal sealed class CrcStream(Stream inner, Crc32 crc) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        crc.Append(buffer);
        inner.Write(buffer);
    }

    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}
