// Installed fonts by name, for the readers and checks that only ask whether a font is there: the code font of Markdown
// (MarkdownReader) and the missing-font warning (Office/DocumentFonts). The layout engine finds its fonts through
// FontResolver and SystemFonts, which look fonts up by weight and style as well.
//
// The lookup goes through Skia's font manager (on macOS only for installed families, SystemFonts.Asks) and is cached per
// name; Refresh reads the installed fonts again (#2041), for this lookup and for SystemFonts. Fonts with CFF2 outlines
// (Source Han Serif VF, "思源宋体 VF", issue #61) count as not usable: the PDF writer can't subset them.

using System.Collections.Concurrent;
using SkiaSharp;

namespace Filee.Engines.Typesetting;

/// <summary>Looks installed fonts up by the name a document or setting gives.</summary>
internal static class InstalledFonts
{
    /// <summary>A font manager and the lookups made with it.</summary>
    private sealed record FontList(SKFontManager Manager, ConcurrentDictionary<string, FontCoverage?> Fonts);

    // SKFontManager.Default lists the installed fonts once per process, so a font installed while Filee runs is not in
    // it. Refresh swaps in a manager that lists them again (#2041), together with a cache of its own: a lookup that
    // started with the old manager can only store its answer in the old cache, never where lookups with the new one
    // look. The old manager is not disposed: typefaces it made may still be in use (see Find).
    private static FontList _list = new(SKFontManager.Default, new(StringComparer.OrdinalIgnoreCase));

    private static readonly Lock RefreshLock = new();
    private static long? _refreshedAt;

    /// <summary>A batch of documents that all name a font that really isn't installed refreshes once in this time.</summary>
    internal const long RefreshIntervalMs = 3000;

    /// <summary>Forgets the fonts looked up so far (<see cref="Infrastructure.EngineCaches.Release"/>).</summary>
    internal static void ReleaseCache() => Volatile.Read(ref _list).Fonts.Clear();

    /// <summary>Rechecks one family after the user may have installed it during this session.</summary>
    internal static void Forget(string face) => Volatile.Read(ref _list).Fonts.TryRemove(face, out _);

    /// <summary>
    /// Reads the installed fonts again, so a font installed since Filee started (or since the last refresh) is found.
    /// Costs a new font manager: for when a document's font is missing, not for every lookup, and at most once per
    /// <see cref="RefreshIntervalMs"/>. False when the list was read too recently to read it again.
    /// </summary>
    internal static bool Refresh()
    {
        // The time is read inside the lock. Read before it, a conversion that waited for another one's refresh
        // brought an older time in, saw a negative interval, read the list again and moved _refreshedAt back.
        lock (RefreshLock)
            return RefreshLocked(Environment.TickCount64);
    }

    internal static bool Refresh(long nowMs)
    {
        lock (RefreshLock)
            return RefreshLocked(nowMs);
    }

    // Two conversions can refresh at once (LibreOffice runs two). Making and publishing the list under one lock
    // means the list published last is also the one read last, never an older one that was slower to finish.
    private static bool RefreshLocked(long nowMs)
    {
        if (_refreshedAt is { } last && nowMs - last >= 0 && nowMs - last < RefreshIntervalMs)
            return false;
        var manager = SKFontManager.CreateDefault();
        // First: Asks (macOS) must know the installed families again before a lookup with the new manager.
        SystemFonts.Renew(manager);
        Volatile.Write(ref _list, new FontList(manager, new(StringComparer.OrdinalIgnoreCase)));
        _refreshedAt = nowMs;
        return true;
    }

    /// <summary>
    /// An installed font by name, or null. "思源宋体 VF Medium" names a style of "思源宋体 VF", so trailing style words
    /// are tried off too.
    /// </summary>
    internal static FontCoverage? Find(string face)
    {
        var list = Volatile.Read(ref _list);
        return list.Fonts.GetOrAdd(face, static (name, manager) => Lookup(name, manager), list.Manager);
    }

    private static FontCoverage? Lookup(string name, SKFontManager manager)
    {
        foreach (var (candidate, _) in FontSubstitution.Names(name))
        {
            // macOS: only a family CoreText lists as installed is asked for (SystemFonts.Asks).
            var typeface = SystemFonts.Asks(candidate) ? manager.MatchFamily(candidate) : null;
            // SkiaSharp passes only the manager's handle to native code. Once Refresh has replaced it, nothing else may
            // hold this manager, and its finalizer must not release the handle while the native lookup still uses it.
            GC.KeepAlive(manager);
            // Windows matches localized names ("思源宋体 VF") and returns nothing for unknown ones; fontconfig always
            // returns some font, so elsewhere only a font with the requested name counts.
            if (typeface is null)
                continue;
            if (OperatingSystem.IsWindows() || string.Equals(typeface.FamilyName, candidate, StringComparison.OrdinalIgnoreCase))
                return new FontCoverage(IsUsable(typeface), codePoint => typeface.GetGlyph(codePoint) != 0);
            // Not disposed: SkiaSharp hands out one wrapper per native typeface, so this may be the very object the
            // CAD font cache, Svg.Skia or the UI's font manager still draws with. Disposing it would leave them a
            // null handle (a native crash on their next call); the finalizer releases it once nobody uses it.
        }
        return null;
    }

    /// <summary>False when the font has CFF2 outlines (variable OpenType fonts made from PostScript outlines).</summary>
    internal static bool IsUsable(SKTypeface typeface) => !typeface.GetTableTags().Contains(Tag("CFF2"));

    private static uint Tag(string tag) => (uint)tag[0] << 24 | (uint)tag[1] << 16 | (uint)tag[2] << 8 | tag[3];
}
