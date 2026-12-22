// Fonts for rhwp, chosen from the fonts installed on the computer (RhwpInput writes them into a copy of the HWPX).
// Nothing is downloaded or shipped.
//
// The language and coverage rules are shared with the layout engine's font resolver (Typesetting/FontSubstitution.cs):
// Korean default fonts in Chinese or Japanese text (issue #64), one consistent font for text without Hangul, Han or
// kana. What is rhwp's own stays here:
//
// - Latin in Chinese and Japanese text: rhwp lays out characters with width tables of its own and guesses 0.5 em for
//   a font it has none for, as for Microsoft YaHei, DengXian, Yu Gothic or PingFang SC. English in such a font came
//   out evenly spaced and stretched to fit (issue #1207). The LATIN slot gets an installed Latin font of the same
//   style that rhwp measures (MeasuredLatin); without one it gets the language font as before.
// - CFF2: variable fonts with CFF2 outlines (Source Han Serif VF, "思源宋体 VF") fail rhwp's font subsetter and the
//   page came out blank (issue #61); they are not usable and are always swapped.
// - The lookup through Skia's font manager (on macOS only for installed families, SystemFonts.Asks), cached per name
//   for the HWPX copies rhwp gets; Refresh reads the installed fonts again (#2041).

using System.Collections.Concurrent;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Hwp;

/// <summary>An installed font: whether rhwp can embed it, which characters it has and how wide they are.</summary>
/// <param name="Advance">Advance width of a character in em, null when the font lacks it (or is not measured).</param>
internal sealed record InstalledFont(bool Usable, Func<int, bool> Has, Func<int, double?>? Advance = null) : FontCoverage(Usable, Has);

internal static class RhwpFonts
{
    /// <summary>Latin fonts of the substitution candidates rhwp 0.8.7 has width tables for, by exact name.</summary>
    private static readonly HashSet<string> MeasuredLatin =
        ["Times New Roman", "DejaVu Serif", "Georgia", "Segoe UI", "Tahoma", "Arial", "DejaVu Sans"];

    /// <summary>A font manager and the lookups made with it.</summary>
    private sealed record FontList(SKFontManager Manager, ConcurrentDictionary<string, InstalledFont?> Fonts);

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

    /// <summary>Replacements by (slot, face): the language, coverage and CFF2 rules (see <see cref="FontSubstitution.Plan"/>).</summary>
    internal static Dictionary<(string Slot, string Face), string> Plan(
        IReadOnlyList<(string Slot, string Face)> slots, string text, Func<string, InstalledFont?> lookup) =>
        FontSubstitution.Plan(slots, text, lookup, MeasuredLatin);

    /// <inheritdoc cref="FontSubstitution.Language"/>
    internal static string Language(string text) => FontSubstitution.Language(text);

    /// <summary>
    /// An installed font by name, or null. "思源宋体 VF Medium" names a style of "思源宋体 VF", so trailing style words
    /// are tried off too.
    /// </summary>
    internal static InstalledFont? Find(string face)
    {
        var list = Volatile.Read(ref _list);
        return list.Fonts.GetOrAdd(face, static (name, manager) => Lookup(name, manager), list.Manager);
    }

    private static InstalledFont? Lookup(string name, SKFontManager manager)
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
                return new InstalledFont(IsUsable(typeface), codePoint => typeface.GetGlyph(codePoint) != 0, codePoint => Advance(typeface, codePoint));
            // Not disposed: SkiaSharp hands out one wrapper per native typeface, so this may be the very object the
            // CAD font cache, Svg.Skia or the UI's font manager still draws with. Disposing it would leave them a
            // null handle (a native crash on their next call); the finalizer releases it once nobody uses it.
        }
        return null;
    }

    private static double? Advance(SKTypeface typeface, int codePoint)
    {
        var glyph = typeface.GetGlyph(codePoint);
        if (glyph == 0)
            return null;
        using var font = new SKFont(typeface, 1000);
        return font.GetGlyphWidths([glyph])[0] / 1000.0;
    }

    /// <summary>False when the font has CFF2 outlines (variable OpenType fonts made from PostScript outlines).</summary>
    internal static bool IsUsable(SKTypeface typeface) => !typeface.GetTableTags().Contains(Tag("CFF2"));

    /// <inheritdoc cref="FontSubstitution.Script"/>
    internal static string Script(string face) => FontSubstitution.Script(face);

    /// <inheritdoc cref="FontSubstitution.IsSerif"/>
    internal static bool IsSerif(string face) => FontSubstitution.IsSerif(face);

    private static uint Tag(string tag) => (uint)tag[0] << 24 | (uint)tag[1] << 16 | (uint)tag[2] << 8 | tag[3];
}
