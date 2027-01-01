// Pure path rules for macOS Shelf bookmarks, shared with tests on every platform.

namespace Filee.Platform.MacOS;

internal static class MacOSShelfPaths
{
    /// <summary>Whether <paramref name="path"/> lies in the user's Trash or an unmounted volume's .Trashes.</summary>
    internal static bool InTrash(string path)
    {
        var normalized = path.Replace('\\', '/');
        var trash = (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash") + "/")
            .Replace('\\', '/');
        return (normalized + "/").StartsWith(trash, StringComparison.Ordinal)
            || normalized.Contains("/.Trashes/", StringComparison.Ordinal);
    }
}
