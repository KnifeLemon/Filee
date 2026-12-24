// The fonts installed on the computer, through Skia's font manager: DirectWrite on Windows, CoreText on macOS and
// fontconfig on Linux. Nothing is downloaded or shipped.
//
// - Windows matches localized family names ("맑은 고딕") and returns nothing for unknown ones. fontconfig (and
//   CoreText) answer an unknown family with some installed font, so elsewhere only faces whose family name is the
//   requested one count.
// - macOS: a family is asked for only when CoreText lists it as installed. A request for one that isn't can start
//   CoreText's activation of a font macOS offers for download (Nanum Gothic, which the Korean fallback list names),
//   and while that waits every other font request of the process waits with it: on a computer nobody answers, the
//   layout of a short document and unrelated chart reads stood still for minutes. Asks is the check for every font
//   lookup of Filee by a name a document or setting gives (MatchFamily here); Apple's hidden system faces (".SF NS",
//   ".AppleSystemUIFont") are never listed and never downloaded, so they are asked for.
// - An instance is one reading of the installed fonts, with a font manager and caches of its own: Skia's default manager
//   lists the fonts once per process, so a font installed while Filee runs is not in it (#2041). Hold starts a
//   conversion: it reads the fonts again when the font folders changed (FontFolders; otherwise it costs a few folder
//   dates), and everything the conversion draws keeps that reading, also when another conversion reads the fonts again
//   meanwhile. InstalledFonts.Refresh, which runs when a document names a missing font, hands its manager over too.
// - A fallback font must have the character, and outlines Filee can embed: fontconfig names X11 bitmap fonts such as Misc
//   Fixed Wide for characters they lack (#2412). Linux then looks through the installed fonts itself.
// - Per-character fallback goes through CharacterFallbacks, which keeps answers and stops asking about blocks that have
//   nothing, so a document full of characters no font has doesn't make one native call per character.
// - Style, variable and CFF2 flags come from the font's own tables (OS/2, fvar, CFF2), not from what the font
//   manager reports: DirectWrite lists the named instances of a variable font as faces of their own, but their data
//   is the whole font, which shapes and draws at its default instance.
// - Typefaces are never disposed: SkiaSharp hands out one wrapper per native typeface, so it may be the very object
//   the UI, Svg.Skia or the CAD fonts still draw with (see InstalledFonts.Find).

using System.Buffers.Binary;
using System.Collections.Concurrent;
using Filee.Engines.Fonts;
using Filee.Engines.Hwp;
using Filee.Engines.Rendering;
using SkiaSharp;

namespace Filee.Engines.Typesetting;

/// <summary>The installed fonts, as read at one time.</summary>
internal sealed class SystemFonts : IFontCollection
{
    private static readonly uint Os2 = Tag("OS/2"), Fvar = Tag("fvar"), Cff2 = Tag("CFF2");

    /// <summary>Tables a drawable font has one of: outlines, or the pictures of an emoji font.</summary>
    private static readonly uint[] Drawable = [Tag("glyf"), Tag("CFF "), Cff2, Tag("CBDT"), Tag("sbix"), Tag("SVG ")];

    private readonly ConcurrentDictionary<string, IReadOnlyList<FontFace>> _families = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string Family, int Weight, bool Italic), FontFace> _fallbacks = new();
    private readonly ConcurrentDictionary<(int Weight, bool Italic), Lazy<SKTypeface[]>> _searched = new();

    private readonly CharacterFallbacks _characters;
    private readonly SKFontManager _manager;
    private readonly Lazy<FontResolver> _resolver;

    /// <summary>macOS: the installed families by name (see the top), made on first use.</summary>
    private volatile HashSet<string>? _installed;

    internal SystemFonts(SKFontManager manager)
    {
        _manager = manager;
        _characters = new CharacterFallbacks(Ask);
        _resolver = new Lazy<FontResolver>(() => new FontResolver(this));
    }

    // ───────────────────────── Readings ─────────────────────────

    private static SystemFonts _latest = new(SKFontManager.Default);
    private static readonly AsyncLocal<SystemFonts?> Held = new();
    private static readonly Lock RenewLock = new();
    private static readonly FontFolders Folders = new();

    /// <summary>The fonts of the running conversion (<see cref="Hold"/>), else as last read.</summary>
    public static SystemFonts Instance => Held.Value ?? Volatile.Read(ref _latest);

    /// <summary>A resolver over these fonts that is shared by what has none of its own (metafile text).</summary>
    public FontResolver Resolver => _resolver.Value;

    /// <summary>
    /// Keeps <see cref="Instance"/> the same for the caller and what it calls or starts, until disposed. The installed
    /// fonts are read again first when a font folder changed. Inside another Hold it changes nothing.
    /// </summary>
    internal static IDisposable Hold()
    {
        if (Held.Value is not null)
            return new Holding(false);
        // Not remembered when the fonts were read a moment ago: the next conversion looks again.
        if (Folders.Changed() is { } stamp && InstalledFonts.Refresh())
            Folders.Remember(stamp);
        Held.Value = Volatile.Read(ref _latest);
        return new Holding(true);
    }

    private sealed class Holding(bool outermost) : IDisposable
    {
        public void Dispose()
        {
            if (outermost)
                Held.Value = null;
        }
    }

    /// <summary>
    /// Takes over a font manager that has just listed the installed fonts. The reading so far, with its caches and the
    /// font files it holds, stays when <paramref name="manager"/> lists the same fonts.
    /// </summary>
    /// <param name="same">Compares the managers' fonts; <see cref="SameFonts"/> when null.</param>
    internal static void Renew(SKFontManager manager, Func<SKFontManager, SKFontManager, bool>? same = null)
    {
        lock (RenewLock)
        {
            if (!(same ?? SameFonts)(_latest._manager, manager))
                Volatile.Write(ref _latest, new SystemFonts(manager));
        }
    }

    /// <summary>Whether both list the same families with as many styles each (a bold face added to a family counts).</summary>
    private static bool SameFonts(SKFontManager one, SKFontManager other)
    {
        var count = one.FontFamilyCount;
        if (count != other.FontFamilyCount)
            return false;
        for (var i = 0; i < count; i++)
        {
            if (one.GetFamilyName(i) != other.GetFamilyName(i))
                return false;
            using var styles = one.GetFontStyles(i);
            using var others = other.GetFontStyles(i);
            if (styles?.Count != others?.Count)
                return false;
        }
        return true;
    }

    /// <summary>Forgets the fonts looked up so far (<see cref="Infrastructure.EngineCaches.Release"/>).</summary>
    internal static void ReleaseCache()
    {
        var latest = Volatile.Read(ref _latest);
        latest._families.Clear();
        latest._fallbacks.Clear();
        latest._searched.Clear();
        latest._characters.Clear();
        latest._installed = null;
    }

    // ───────────────────────── Families ─────────────────────────

    /// <summary>
    /// Whether <see cref="Family"/> asks the font manager for <paramref name="name"/>: always on Windows and Linux; on
    /// macOS only for a family CoreText lists as installed, by its listed name or the name its fonts give.
    /// </summary>
    internal static bool Asks(string name) => !OperatingSystem.IsMacOS() || Listed(Instance.Installed(), name);

    /// <summary>Whether <paramref name="name"/> is one of <paramref name="installed"/> or one of Apple's hidden system faces.</summary>
    internal static bool Listed(IReadOnlySet<string> installed, string name) =>
        installed.Contains(name) || (name.Length > 1 && name[0] == '.' && name.AsSpan().IndexOfAnyExceptInRange(' ', '~') < 0);

    /// <summary>
    /// The installed family's face nearest <paramref name="style"/> through Skia's font manager, or null; on macOS only
    /// for a family <see cref="Asks"/> allows. Not to be disposed (see the top).
    /// </summary>
    internal static SKTypeface? MatchFamily(string name, SKFontStyle? style = null) =>
        Asks(name) ? Instance._manager.MatchFamily(name, style ?? SKFontStyle.Normal) : null;

    private HashSet<string> Installed()
    {
        if (_installed is { } known)
            return known;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in _manager.FontFamilies)
        {
            names.Add(family);
            // The list may give a family its localized name; Family compares the fonts' own one.
            if (!System.Text.Ascii.IsValid(family))
            {
                using var styles = _manager.GetFontStyles(family);
                if (styles is { Count: > 0 } && styles.CreateTypeface(0) is { } typeface)
                    names.Add(typeface.FamilyName);
            }
        }
        return _installed = names;
    }

    public IReadOnlyList<FontFace> Family(string name) => _families.GetOrAdd(name, name =>
    {
        if (OperatingSystem.IsMacOS() && !Listed(Installed(), name))
            return [];
        using var styles = _manager.GetFontStyles(name);
        if (styles is null)
            return [];
        var faces = new List<FontFace>();
        for (var i = 0; i < styles.Count; i++)
        {
            var typeface = styles.CreateTypeface(i);
            if (typeface is null)
                continue;
            if (!OperatingSystem.IsWindows() && !string.Equals(typeface.FamilyName, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!CanDraw(typeface))
                continue;
            var face = Face(name, typeface);
            // The named instances of a variable font are one face: the same data, the same default instance.
            if (!faces.Any(f => f.Weight == face.Weight && f.Italic == face.Italic))
                faces.Add(face);
        }
        // SkiaSharp passes only the manager's handle to native code (see InstalledFonts.Lookup).
        GC.KeepAlive(_manager);
        return faces;
    });

    public FontFace? ForCharacter(int codePoint, FontStyle style, string? language) => _characters.Find(codePoint, style, language);

    /// <summary>Native questions <see cref="Ask"/> has put on this thread (tests count them).</summary>
    [ThreadStatic]
    internal static int CharacterQuestions;

    private FontFace? Ask(int codePoint, FontStyle style, string? language)
    {
        CharacterQuestions++;
        var named = _manager.MatchCharacter(null, style.Weight, (int)SKFontStyleWidth.Normal,
            style.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright, language is null ? [] : [language], codePoint);
        GC.KeepAlive(_manager);
        // Windows and macOS have looked through every font already.
        var typeface = GlyphFallback.Choose(named, codePoint, CanDraw, OperatingSystem.IsLinux() ? () => Searched(style) : null);
        if (typeface is null)
            return null;
        var probe = Face(typeface.FamilyName, typeface);
        return _fallbacks.GetOrAdd((typeface.FamilyName, probe.Weight, probe.Italic), _ => probe);
    }

    /// <summary>The installed families' faces in the style, opened once.</summary>
    private SKTypeface[] Searched(FontStyle style) =>
        _searched.GetOrAdd((style.Weight, style.Italic), _ => new Lazy<SKTypeface[]>(() => GlyphFallback.Faces(_manager,
            new SKFontStyle(style.Weight, (int)SKFontStyleWidth.Normal, style.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright)))).Value;

    /// <summary>
    /// False for the bitmap fonts of X11 (PCF, or OpenType files with nothing but bitmaps), which can't be embedded.
    /// Only Linux lists them.
    /// </summary>
    private static bool CanDraw(SKTypeface typeface) => !OperatingSystem.IsLinux() || HasOutlines(typeface);

    internal static bool HasOutlines(SKTypeface typeface) => typeface.GetTableTags() is { } tags && tags.Any(Drawable.Contains);

    /// <summary>A face over a typeface Skia found, with its style read from the font's tables.</summary>
    private static FontFace Face(string family, SKTypeface typeface)
    {
        var tags = typeface.GetTableTags() ?? [];
        var weight = typeface.FontWeight;
        var italic = typeface.FontSlant != SKFontStyleSlant.Upright;
        if (typeface.TryGetTableData(Os2, out var os2) && os2.Length >= 64)
        {
            // Some old fonts store the weight class as 1–9.
            weight = BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(4)) switch
            {
                0 => weight,
                < 10 and var small => small * 100,
                var value => Math.Min((int)value, 1000),
            };
            italic = (os2[63] & 1) != 0; // fsSelection bit 0: ITALIC
        }
        return new FontFace(family, weight, italic, codePoint => typeface.GetGlyph(codePoint) != 0, () => PageFont.FromTypeface(typeface))
        {
            Variable = tags.Contains(Fvar),
            Cff2 = tags.Contains(Cff2),
        };
    }

    private static uint Tag(string tag) => (uint)tag[0] << 24 | (uint)tag[1] << 16 | (uint)tag[2] << 8 | tag[3];
}
