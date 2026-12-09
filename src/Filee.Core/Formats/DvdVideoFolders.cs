// DVD-Video folders (VIDEO_TS, or a copied disc folder whose only content is VIDEO_TS): turned into their single
// VIDEO_TS.IFO input when dropped or passed to the command line, and multiple files selected together inside one
// VIDEO_TS folder (several .IFO files, plus sibling .BUP / .VOB files) collapsed to one IFO so the disc converts once.

using Filee.Core.Platform;

namespace Filee.Core.Formats;

/// <summary>Recognizes DVD-Video folders and collapses multiple files of the same VIDEO_TS folder into one IFO.</summary>
public static class DvdVideoFolders
{
    private const string VideoTsFolder = "VIDEO_TS";
    private const string VideoTsIfo = "VIDEO_TS.IFO";

    private static readonly HashSet<string> AllowedDiscSubfolders = new(["VIDEO_TS", "AUDIO_TS", "JACKET_P"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> OsMetadataFiles = new([".DS_Store", "Thumbs.db", "desktop.ini"], StringComparer.OrdinalIgnoreCase);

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
    /// Replaces dropped DVD-Video folders with their <c>VIDEO_TS.IFO</c> (when <paramref name="expandFolders"/> is
    /// true) and collapses multiple files of the same <c>VIDEO_TS</c> folder into a single IFO.
    /// </summary>
    public static IReadOnlyList<string> Normalize(IReadOnlyList<string> paths, bool expandFolders = true)
    {
        if (paths.Count == 0)
            return paths;
        if (!expandFolders)
            return Collapse(paths);
        var expanded = new List<string>(paths.Count);
        var seen = new HashSet<string>(FileSystemPaths.Comparer);
        var changed = false;
        foreach (var path in paths)
        {
            var resolved = TryFindIfo(path, out var ifo) ? ifo : path;
            if (!ReferenceEquals(resolved, path))
                changed = true;
            if (seen.Add(resolved))
                expanded.Add(resolved);
            else
                changed = true;
        }
        return Collapse(changed ? expanded : paths);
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
