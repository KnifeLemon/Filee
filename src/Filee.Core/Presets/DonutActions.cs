// Pure formatting and folder rules for the no-conversion donut actions (#857).

using System.Runtime.InteropServices;

namespace Filee.Core.Presets;

/// <summary>How paths and folders are worked out for AirDrop / Share, Copy path and Open in Terminal.</summary>
public static class DonutActions
{
    /// <summary>
    /// Formats <paramref name="paths"/> for "Copy path": one full path per line in the platform's own form. Windows
    /// quotes each path with backslashes as Explorer's "Copy as path" does; macOS and Linux use plain absolute POSIX
    /// paths as Finder's "Copy as Pathname" does. Paths with line breaks are refused so one line stays one path.
    /// </summary>
    public static bool TryFormatPaths(IReadOnlyList<string> paths, OSPlatform os, out string text, out int count)
    {
        text = "";
        count = 0;
        var lines = new List<string>();
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Contains('\r') || raw.Contains('\n'))
                return false;
            var full = FullPath(raw, os);
            var line = os == OSPlatform.Windows ? $"\"{full.Replace('/', '\\')}\"" : full;
            if (!lines.Contains(line, StringComparer.Ordinal))
                lines.Add(line);
        }
        count = lines.Count;
        text = string.Join(os == OSPlatform.Windows ? "\r\n" : "\n", lines);
        return true;
    }

    /// <summary>The folder "Open in Terminal" opens: a folder opens itself, a file opens its parent, and several files
    /// from different folders open the first one's (#857).</summary>
    public static string? TerminalFolder(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || string.IsNullOrWhiteSpace(paths[0]))
            return null;
        var first = paths[0];
        return Directory.Exists(first)
            ? Path.GetFullPath(first)
            : File.Exists(first) ? Path.GetDirectoryName(Path.GetFullPath(first)) : null;
    }

    private static string FullPath(string path, OSPlatform os)
    {
        var text = os == OSPlatform.Windows ? path.Replace('/', '\\') : path;
        var rooted = os == OSPlatform.Windows
            ? text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && text[2] == '\\'
              || text.StartsWith(@"\\", StringComparison.Ordinal)
            : text.StartsWith('/');
        if (rooted)
            return text;
        // Dropped paths are absolute; a relative one only reaches here from a hand-built call, so anchor it to the
        // current folder, expressed in the target platform's separators.
        var here = Directory.GetCurrentDirectory();
        here = os == OSPlatform.Windows ? here.Replace('/', '\\') : here.Replace('\\', '/');
        return here.TrimEnd('\\', '/') + (os == OSPlatform.Windows ? "\\" : "/") + text;
    }
}
