// DVD-Video folders (VIDEO_TS, or a copied disc folder whose only content is VIDEO_TS): turned into their single
// VIDEO_TS.IFO input when dropped or passed to the command line, and multiple files selected together inside one
// VIDEO_TS folder (several .IFO files, plus sibling .BUP / .VOB files) collapsed to one IFO so the disc converts once.
// A DVD in the drive (#1606) is the root of a mounted optical disc that holds VIDEO_TS: it turns into its VIDEO_TS.IFO
// too, whatever else lies on the disc (autorun.inf, a PC folder), and the film is named after the disc's volume label.

using Filee.Core.Platform;
using Filee.Core.Presets;

namespace Filee.Core.Formats;

/// <summary>Recognizes DVD-Video folders and collapses multiple files of the same VIDEO_TS folder into one IFO.</summary>
public static class DvdVideoFolders
{
    private const string VideoTsFolder = "VIDEO_TS";
    private const string VideoTsIfo = "VIDEO_TS.IFO";

    private static readonly HashSet<string> AllowedDiscSubfolders = new(["VIDEO_TS", "AUDIO_TS", "JACKET_P"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> OsMetadataFiles = new([".DS_Store", "Thumbs.db", "desktop.ini"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The name a disc without a volume label gives its film.</summary>
    public const string UnlabeledDisc = "DVD";

    /// <summary>A mounted optical disc (a DVD in the drive, a mounted disc image): its root folder and volume label.</summary>
    public sealed record Disc(string Root, string Label);

    /// <summary>The discs a test mounts in place of the system's, for the code it runs (<see cref="UseDiscs"/>).</summary>
    private static readonly AsyncLocal<IReadOnlyList<Disc>?> TestDiscs = new();

    /// <summary>Makes <paramref name="discs"/> the mounted discs for the calling test until disposed.</summary>
    internal static IDisposable UseDiscs(params Disc[] discs)
    {
        TestDiscs.Value = discs;
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose() => TestDiscs.Value = null;
    }

    /// <summary>
    /// The optical discs mounted now that can be read: DVD and CD drives with a disc in, mounted disc images. Their
    /// root has no trailing separator but a drive's own ("D:\", "/media/me/FILM").
    /// </summary>
    public static IReadOnlyList<Disc> MountedDiscs()
    {
        if (TestDiscs.Value is { } discs)
            return discs;
        try
        {
            var found = new List<Disc>();
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType == DriveType.CDRom && drive.IsReady)
                        found.Add(new Disc(Key(drive.RootDirectory.FullName), LabelOf(drive)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The volume label of a disc: Windows reads it from the disc; Linux and macOS mount a disc in a folder named after
    /// it ("/media/me/MY_FILM", "/Volumes/MY_FILM").
    /// </summary>
    private static string LabelOf(DriveInfo drive)
    {
        var label = OperatingSystem.IsWindows() ? drive.VolumeLabel : Path.GetFileName(Key(drive.RootDirectory.FullName));
        return string.IsNullOrWhiteSpace(label) ? UnlabeledDisc : label.Trim();
    }

    /// <summary>The mounted disc whose root is <paramref name="folder"/>, or null.</summary>
    public static Disc? DiscAt(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !IsLocal(folder))
            return null;
        try
        {
            var key = Key(folder);
            return MountedDiscs().FirstOrDefault(d => FileSystemPaths.Comparer.Equals(d.Root, key));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// The <c>VIDEO_TS.IFO</c> of a DVD-Video disc in the drive, when <paramref name="folder"/> is the root of a
    /// mounted disc that holds one (#1606); null for any other folder, a disc's or not.
    /// </summary>
    public static string? DiscIfo(string folder)
    {
        // Every folder dropped comes here: the drives are only asked about one that holds VIDEO_TS (upper case on a UDF
        // disc, lower case on Linux's ISO 9660 mounts).
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !IsLocal(folder)
                || !(Directory.Exists(Path.Combine(folder, VideoTsFolder)) || Directory.Exists(Path.Combine(folder, "video_ts"))))
                return null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        return DiscAt(folder) is { } disc && FindDirectory(disc.Root, VideoTsFolder) is { } videoTs ? FindFile(videoTs, VideoTsIfo) : null;
    }

    /// <summary>
    /// The disc a DVD-Video index (<c>.IFO</c>) is read from, when it lies in the <c>VIDEO_TS</c> folder at the root of
    /// a mounted disc; null for one on a hard disk or anywhere else.
    /// </summary>
    public static Disc? DiscOf(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !IsLocal(path) || !IsIfo(path))
            return null;
        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (folder is null || !Path.GetFileName(folder).Equals(VideoTsFolder, StringComparison.OrdinalIgnoreCase))
                return null;
            return Path.GetDirectoryName(folder) is { } root ? DiscAt(root) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// <paramref name="preset"/> for <paramref name="sources"/> some of which are DVD-Video indexes on a disc in the
    /// drive (<see cref="DiscOf"/>): their film is named after the disc's volume label instead of "VIDEO_TS", and
    /// "next to the source", on a disc that can't be written, means <paramref name="writableFolder"/>. The same preset
    /// when none is.
    /// </summary>
    public static Preset ForDiscs(Preset preset, IEnumerable<string> sources, string writableFolder)
    {
        var names = new Dictionary<string, string>(FileSystemPaths.Comparer);
        foreach (var source in sources)
        {
            if (DiscOf(source) is { } disc)
                names[Key(source)] = disc.Label;
        }
        if (names.Count == 0)
            return preset;
        var copy = preset.Clone();
        copy.Output.SourceNames = names;
        var folders = new Dictionary<string, string>(copy.Output.SourceFolders ?? new Dictionary<string, string>(), FileSystemPaths.Comparer);
        foreach (var source in names.Keys)
            folders[source] = writableFolder;
        copy.Output.SourceFolders = folders;
        return copy;
    }

    private static string Key(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>
    /// Finds the <c>VIDEO_TS.IFO</c> of a dropped DVD-Video folder: either a <c>VIDEO_TS</c> folder itself or a copied
    /// disc folder whose only content is a <c>VIDEO_TS</c> subfolder (optionally beside <c>AUDIO_TS</c>,
    /// <c>JACKET_P</c> and OS metadata files). Names are matched ignoring case on every OS.
    /// </summary>
    public static bool TryFindIfo(string folder, out string ifoPath)
    {
        ifoPath = "";
        if (string.IsNullOrWhiteSpace(folder) || !IsLocal(folder))
            return false;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (!Directory.Exists(full))
                return false;
            if (Path.GetFileName(full).Equals(VideoTsFolder, StringComparison.OrdinalIgnoreCase))
            {
                if (FindFile(full, VideoTsIfo) is { } direct)
                {
                    ifoPath = direct;
                    return true;
                }
                return false;
            }
            // A DVD in the drive: whatever else the disc holds beside VIDEO_TS (autorun.inf, an icon, a PC folder).
            if (DiscIfo(full) is { } fromDisc)
            {
                ifoPath = fromDisc;
                return true;
            }
            string? videoTs = null;
            foreach (var entry in Directory.EnumerateFileSystemEntries(full))
            {
                var name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!AllowedDiscSubfolders.Contains(name))
                        return false;
                    if (name.Equals(VideoTsFolder, StringComparison.OrdinalIgnoreCase))
                        videoTs = entry;
                }
                else if (!OsMetadataFiles.Contains(name))
                {
                    return false;
                }
            }
            if (videoTs is not null && FindFile(videoTs, VideoTsIfo) is { } nested)
            {
                ifoPath = nested;
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return false;
    }

    /// <summary>
    /// Collapses multiple <c>.IFO</c> files in the same folder into one (preferring <c>VIDEO_TS.IFO</c>, else the first
    /// IFO in that folder), and drops sibling DVD files (<c>.BUP</c>, <c>VIDEO_TS.VOB</c>, <c>VTS_nn_m.VOB</c>) from a
    /// folder that holds <c>VIDEO_TS.IFO</c> when selected alongside an IFO. Standalone <c>.VOB</c> selections without
    /// an IFO stay untouched.
    /// </summary>
    public static IReadOnlyList<string> Collapse(IReadOnlyList<string> paths)
    {
        if (paths.Count <= 1 || !paths.Any(IsIfo))
            return paths;

        var chosen = new Dictionary<string, (string Ifo, bool HasVideoTsIfo)>(FileSystemPaths.Comparer);
        foreach (var path in paths)
        {
            if (!IsLocal(path) || !IsIfo(path))
                continue;
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full) ?? "";
            var isVmg = Path.GetFileName(full).Equals(VideoTsIfo, StringComparison.OrdinalIgnoreCase);
            if (!chosen.TryGetValue(dir, out var current))
                chosen[dir] = (full, isVmg || FindFile(dir, VideoTsIfo) is not null);
            else if (isVmg && !Path.GetFileName(current.Ifo).Equals(VideoTsIfo, StringComparison.OrdinalIgnoreCase))
                chosen[dir] = (full, true);
        }
        if (chosen.Count == 0)
            return paths;

        var result = new List<string>(paths.Count);
        var emitted = new HashSet<string>(FileSystemPaths.Comparer);
        foreach (var path in paths)
        {
            if (!IsLocal(path))
            {
                result.Add(path);
                continue;
            }
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full) ?? "";
            if (!chosen.TryGetValue(dir, out var group))
            {
                result.Add(path);
                continue;
            }
            if (IsIfo(path))
            {
                if (FileSystemPaths.Comparer.Equals(full, group.Ifo) && emitted.Add(dir))
                    result.Add(path);
                continue;
            }
            if (group.HasVideoTsIfo && IsDvdSibling(Path.GetFileName(full)))
                continue;
            result.Add(path);
        }
        return result.Count == paths.Count ? paths : result;
    }

    /// <summary>True for the backup and video files that sit beside IFOs inside a VIDEO_TS folder.</summary>
    private static bool IsDvdSibling(string fileName)
    {
        if (fileName.EndsWith(".bup", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!fileName.EndsWith(".vob", StringComparison.OrdinalIgnoreCase))
            return false;
        if (fileName.Equals("VIDEO_TS.VOB", StringComparison.OrdinalIgnoreCase))
            return true;
        // VTS_nn_m.VOB (title set menu or video object)
        return fileName.Length == 12
            && fileName.StartsWith("VTS_", StringComparison.OrdinalIgnoreCase)
            && char.IsAsciiDigit(fileName[4]) && char.IsAsciiDigit(fileName[5])
            && fileName[6] == '_' && char.IsAsciiDigit(fileName[7]);
    }

    private static bool IsIfo(string path) => Path.GetExtension(path).Equals(".ifo", StringComparison.OrdinalIgnoreCase);

    private static bool IsLocal(string path) => !path.Contains("://", StringComparison.Ordinal) && Path.IsPathFullyQualified(path);

    /// <summary>Finds a direct subfolder of <paramref name="directory"/> matching <paramref name="name"/> ignoring case.</summary>
    private static string? FindDirectory(string directory, string name)
    {
        try
        {
            if (!Directory.Exists(directory))
                return null;
            foreach (var entry in Directory.EnumerateDirectories(directory))
            {
                if (Path.GetFileName(entry).Equals(name, StringComparison.OrdinalIgnoreCase))
                    return entry;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return null;
    }

    /// <summary>Finds a direct child file of <paramref name="directory"/> matching <paramref name="name"/> ignoring case.</summary>
    private static string? FindFile(string directory, string name)
    {
        if (string.IsNullOrEmpty(directory))
            return null;
        try
        {
            if (!Directory.Exists(directory))
                return null;
            foreach (var entry in Directory.EnumerateFiles(directory))
            {
                if (Path.GetFileName(entry).Equals(name, StringComparison.OrdinalIgnoreCase))
                    return entry;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return null;
    }
}
