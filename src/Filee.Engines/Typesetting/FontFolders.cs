// The folders fonts are installed into, watched by their dates: a folder's date changes when a file is added to it or
// removed. Reading the installed fonts again takes a new font manager (SystemFonts), so a conversion asks here first
// whether that can find anything new.
//
// - Windows: the shared folder and the user's own. macOS: the shared and the user's library. Linux: the folders of
//   fontconfig's default configuration with their subfolders, as packages put each font in one of its own.
// - A change of a moment ago isn't remembered: a font being installed may have its file in the folder before the system
//   lists it, so the next conversion reads the fonts once more.
// - Fonts registered from another folder (a Windows font "shortcut", a font manager app) don't show here. They are found
//   when a document names them: DocumentFonts reads the fonts again for a missing one.

namespace Filee.Engines.Typesetting;

/// <param name="roots">The folders to watch; the system's font folders when null.</param>
internal sealed class FontFolders(IReadOnlyList<string>? roots = null)
{
    /// <summary>Subfolders looked at in all, so a link to a large tree doesn't hold up a conversion.</summary>
    private const int MaxFolders = 5000;

    /// <summary>How old a change has to be before the fonts read after it are taken to include it.</summary>
    internal static readonly TimeSpan Settled = TimeSpan.FromSeconds(10);

    private readonly IReadOnlyList<string> _roots = roots ?? InstalledFonts();
    private readonly Lock _lock = new();
    private string? _known;

    /// <summary>The folders' state when it isn't the one remembered, else null.</summary>
    /// <remarks>
    /// Skia's font manager lists the fonts when it is first used, which may be after a font was added: the first call
    /// says "changed" and the fonts are read once more than needed.
    /// </remarks>
    public string? Changed()
    {
        var state = State(out _);
        lock (_lock)
            return state == _known ? null : state;
    }

    /// <summary>The fonts were read after <see cref="Changed"/> gave <paramref name="state"/>.</summary>
    public void Remember(string state) => Remember(state, DateTime.UtcNow);

    internal void Remember(string state, DateTime nowUtc)
    {
        if (State(out var newest) != state || nowUtc - newest < Settled)
            return;
        lock (_lock)
            _known = state;
    }

    private string State(out DateTime newest)
    {
        newest = DateTime.MinValue;
        var hash = new HashCode();
        var folders = 0;
        foreach (var root in _roots)
        {
            try
            {
                if (!Directory.Exists(root))
                    continue;
                Add(root, Directory.GetLastWriteTimeUtc(root), ref hash, ref newest);
                folders++;
                if (OperatingSystem.IsWindows())
                    continue;
                foreach (var folder in new DirectoryInfo(root).EnumerateDirectories("*",
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 8 }))
                {
                    if (++folders > MaxFolders)
                        break;
                    Add(folder.FullName, folder.LastWriteTimeUtc, ref hash, ref newest);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that can't be read counts as unchanged.
            }
        }
        return $"{folders}:{hash.ToHashCode()}";
    }

    private static void Add(string folder, DateTime writtenUtc, ref HashCode hash, ref DateTime newest)
    {
        hash.Add(folder);
        hash.Add(writtenUtc);
        if (writtenUtc > newest)
            newest = writtenUtc;
    }

    private static string[] InstalledFonts()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
            return
            [
                Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts"),
            ];
        if (OperatingSystem.IsMacOS())
            return ["/Library/Fonts", Path.Combine(home, "Library", "Fonts")];
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } own ? own : Path.Combine(home, ".local", "share");
        return ["/usr/share/fonts", "/usr/local/share/fonts", Path.Combine(data, "fonts"), Path.Combine(home, ".fonts")];
    }
}
