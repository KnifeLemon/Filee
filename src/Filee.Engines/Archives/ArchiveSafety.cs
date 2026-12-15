// Guards for unpacking archives from anywhere: entries that would land outside the target folder ("zip slip"),
// symbolic links, encrypted content and archives that would not fit on the disk. Also the error messages for them.

using System.Globalization;

namespace Filee.Engines.Archives;

/// <summary>Checks and path helpers shared by the 7-Zip and the built-in archive readers.</summary>
internal static class ArchiveSafety
{
    /// <summary>More entries than this are refused: real archives stay far below, "entry bombs" do not.</summary>
    public const int MaxEntries = 1_000_000;

    /// <summary>
    /// Deepest folder nesting of an entry path. Real archives nest a few dozen folders; tens of thousands fit in one
    /// name, and the folders are walked level by level after unpacking (links removed, moved into place).
    /// </summary>
    public const int MaxPathDepth = 512;

    /// <summary>Space that must stay free on the drive after unpacking.</summary>
    private const long Reserve = 64L * 1024 * 1024;

    private static readonly HashSet<char> InvalidNameChars =
        [.. Path.GetInvalidFileNameChars(), '<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>True if an entry path is absolute, starts with a drive, or climbs out of the target with "..".</summary>
    public static bool IsUnsafePath(string entryPath)
    {
        if (entryPath.Length == 0)
            return false;
        if (entryPath[0] is '/' or '\\')
            return true;
        if (entryPath.Length >= 2 && entryPath[1] == ':' && char.IsAsciiLetter(entryPath[0]))
            return true;
        return entryPath.Split('/', '\\').Any(part => part == "..");
    }

    /// <summary>True if an entry path has more than <see cref="MaxPathDepth"/> names (folders and the file).</summary>
    public static bool IsTooDeep(string entryPath)
    {
        var names = 0;
        foreach (var part in entryPath.Split('/', '\\'))
        {
            if (part is not ("" or ".") && ++names > MaxPathDepth)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Refuses a 7-Zip listing with encrypted entries, entries or hard links pointing outside the target folder,
    /// too many entries, or more data than the drive of <paramref name="targetDirectory"/> can hold.
    /// </summary>
    /// <param name="hasPassword">A password was given for it (#1791): encrypted entries are unpacked with it.</param>
    public static void CheckListing(IReadOnlyList<SevenZipEntry> entries, string archiveName, string targetDirectory, bool hasPassword = false)
    {
        if (entries.Count > MaxEntries)
            throw new InvalidDataException($"{archiveName} has more than {MaxEntries:N0} entries; Filee does not unpack it.");
        foreach (var entry in entries)
        {
            if (entry.IsEncrypted && !hasPassword)
                throw PasswordNeeded(archiveName, wrongPassword: false);
            if (IsUnsafePath(entry.Path) || entry.HardLink is { Length: > 0 } link && IsUnsafePath(link))
                throw Unsafe(archiveName, entry.Path);
            if (IsTooDeep(entry.Path) || entry.HardLink is { Length: > 0 } target && IsTooDeep(target))
                throw TooDeep(archiveName);
        }
        EnsureRoom(entries.Where(e => !e.IsFolder).Sum(e => e.Size), targetDirectory, archiveName);
    }

    /// <summary>
    /// Throws when <paramref name="bytes"/> would not fit on the drive of <paramref name="directory"/>. Also for 0 bytes,
    /// which is what a listing says when the archive states no sizes: the reserve must still be free.
    /// </summary>
    public static void EnsureRoom(long bytes, string directory, string archiveName)
    {
        if (FreeSpace(directory) is not (var root, var free))
            return; // network shares have no DriveInfo; the write itself fails if space runs out
        if (bytes > free - Reserve)
            throw new IOException($"{archiveName} unpacks to {FormatSize(bytes)}, but only {FormatSize(free)} is free on {root}.");
    }

    /// <summary>
    /// The most a single compressed stream (.gz, .bz2, .xz …) may write into <paramref name="directory"/>. Its header
    /// states no size (bzip2) or one its author chose (gzip), so the limit is the room on the drive, leaving a tenth of
    /// the free space (at least the reserve) for everything else. Without a known drive (a network share) there is no
    /// limit; the write itself fails if space runs out.
    /// </summary>
    public static long StreamLimit(string directory) =>
        FreeSpace(directory) is (_, var free) ? Math.Max(0, free - Math.Max(Reserve, free / 10)) : long.MaxValue;

    /// <summary>The error for a stream that came out larger than <see cref="StreamLimit"/>; nothing of it is kept.</summary>
    public static Exception TooLarge(string archiveName, long limit, string directory)
    {
        var (root, free) = FreeSpace(directory) ?? (directory, 0L);
        return new IOException($"{archiveName} unpacks to more than {FormatSize(limit)}, but only {FormatSize(free)} is free on {root}.");
    }

    /// <summary>The drive of <paramref name="directory"/> and its free space, or null when it can't be told.</summary>
    private static (string Root, long Free)? FreeSpace(string directory)
    {
        var full = Path.GetFullPath(directory);
        try
        {
            // On Linux and macOS every path starts at "/": the drive is the deepest mount point above it (/home, /tmp …).
            var root = OperatingSystem.IsWindows()
                ? Path.GetPathRoot(full)
                : DriveInfo.GetDrives().Select(d => d.RootDirectory.FullName)
                    .Where(r => r == "/" || (full + "/").StartsWith(Path.TrimEndingDirectorySeparator(r) + "/", StringComparison.Ordinal))
                    .MaxBy(r => r.Length);
            if (string.IsNullOrEmpty(root))
                return null;
            return (root, new DriveInfo(root).AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Turns an entry name read by Filee's own readers into a path inside <paramref name="root"/>: separators are
    /// normalized, characters Windows does not allow are replaced, and anything escaping the root is refused.
    /// </summary>
    public static string ResolveEntryPath(string root, string entryName, string archiveName)
    {
        if (IsUnsafePath(entryName))
            throw Unsafe(archiveName, entryName);
        if (IsTooDeep(entryName))
            throw TooDeep(archiveName);
        var parts = entryName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part != ".")
            .Select(SanitizeSegment)
            .ToList();
        if (parts.Count == 0)
            throw Damaged(archiveName, "an entry has no name");

        var fullRoot = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine([fullRoot, .. parts]));
        if (!full.StartsWith(Path.TrimEndingDirectorySeparator(fullRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw Unsafe(archiveName, entryName);
        return full;
    }

    /// <summary>
    /// Deletes symbolic links and junctions below <paramref name="root"/> without following them, so nothing packed or
    /// moved later can reach outside the unpacked folder.
    /// </summary>
    public static void RemoveLinks(string root)
    {
        foreach (var info in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                if (info is DirectoryInfo linkedDir)
                    linkedDir.Delete(recursive: false); // removes the link, not its target
                else
                    info.Delete();
            }
            else if (info is DirectoryInfo dir)
            {
                RemoveLinks(dir.FullName);
            }
        }
    }

    /// <summary>An encrypted archive Filee's own readers (ALZ, EGG) can't open, even with a password.</summary>
    public static Exception Encrypted(string archiveName) =>
        new InvalidDataException($"{archiveName} is password-protected. Filee cannot unpack encrypted archives.");

    /// <summary>
    /// An archive 7-Zip opens with its password (#1791): none was given, or <paramref name="wrongPassword"/>. The app
    /// asks for one; elsewhere the file fails with the message, which never holds the password.
    /// </summary>
    public static Exception PasswordNeeded(string archiveName, bool wrongPassword) =>
        new Filee.Core.Conversion.ArchivePasswordException(wrongPassword
            ? $"{archiveName} could not be unpacked: the password is wrong."
            : $"{archiveName} is password-protected. Filee cannot unpack encrypted archives without its password.", wrongPassword);

    public static Exception Unsafe(string archiveName, string entry) =>
        new InvalidDataException($"{archiveName} was not unpacked: the entry \"{entry}\" points outside the target folder.");

    public static Exception TooDeep(string archiveName) =>
        new InvalidDataException($"{archiveName} was not unpacked: an entry is nested in more than {MaxPathDepth} folders.");

    public static Exception Damaged(string archiveName, string detail) =>
        new InvalidDataException($"{archiveName} is damaged or incomplete ({detail}).");

    /// <summary>"1.4 GB" style size for messages.</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{bytes} bytes"
            : value.ToString(value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>One path segment made valid on Windows: invalid characters become "_", device names get a prefix.</summary>
    private static string SanitizeSegment(string segment)
    {
        var chars = segment.Select(c => InvalidNameChars.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        var name = new string(chars).TrimEnd('.', ' ');
        if (name.Length == 0)
            return "_";
        var stem = name.Split('.')[0];
        return ReservedNames.Contains(stem) ? "_" + name : name;
    }
}
