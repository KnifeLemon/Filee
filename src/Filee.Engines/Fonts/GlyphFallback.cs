// A font that has a given letter, for text drawn with Skia (labels, CAD text, PDF stamps, typed signatures).

using System.Collections.Concurrent;
using SkiaSharp;

namespace Filee.Engines.Fonts;

/// <summary>
/// A font that has a letter. Skia's MatchCharacter can name a face without it (fontconfig lists X11 bitmap fonts such as
/// Misc Fixed Wide first for 中), which then draws as a box.
/// </summary>
internal static class GlyphFallback
{
    private static readonly ConcurrentDictionary<(int CodePoint, int Weight, SKFontStyleSlant Slant, string Languages), SKTypeface?> Found = new();
    private static readonly ConcurrentDictionary<(int Weight, SKFontStyleSlant Slant), Lazy<SKTypeface[]>> Installed = new();

    /// <summary>
    /// The face MatchCharacter names for the letter when it has it. On Linux otherwise (or when nothing is named) the
    /// installed families, sans-serif first, are looked through; null when no font has it. Faces are Skia's shared
    /// objects: not to be disposed.
    /// </summary>
    internal static SKTypeface? Match(int codePoint, SKFontStyle style, string[]? bcp47 = null) =>
        Found.GetOrAdd((codePoint, style.Weight, style.Slant, bcp47 is null ? "" : string.Join(',', bcp47)), _ =>
        {
            var face = SKFontManager.Default.MatchCharacter(null, style, bcp47, codePoint);
            // On Windows and macOS the system has looked through every font already.
            var search = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? (Func<SKTypeface[]>?)null : () => InstalledFaces(style);
            return Choose(face, codePoint, _ => true, search) ?? face;
        });

    /// <summary>
    /// <paramref name="named"/>, the face the font manager gives for the letter, when it has it; else the first of
    /// <paramref name="installed"/> that does, or null.
    /// </summary>
    /// <param name="usable">Whether the caller can draw with a face.</param>
    /// <param name="installed">The faces to look through; null when the font manager has done that itself.</param>
    internal static SKTypeface? Choose(SKTypeface? named, int codePoint, Func<SKTypeface, bool> usable, Func<SKTypeface[]>? installed)
    {
        bool Draws(SKTypeface face) => face.ContainsGlyph(codePoint) && usable(face);
        return named is not null && Draws(named) ? named : installed?.Invoke().FirstOrDefault(Draws);
    }

    /// <summary>Opens the installed families now, so the first letter looked for doesn't wait for them.</summary>
    internal static void Warm(SKFontStyle style) => _ = InstalledFaces(style);

    /// <summary>The installed families' faces in the style, sans-serif first: opened once, not for every letter looked for.</summary>
    private static SKTypeface[] InstalledFaces(SKFontStyle style) =>
        Installed.GetOrAdd((style.Weight, style.Slant), _ => new Lazy<SKTypeface[]>(() => Faces(SKFontManager.Default, style))).Value;

    /// <summary>Every family of <paramref name="manager"/> in the style, sans-serif first.</summary>
    internal static SKTypeface[] Faces(SKFontManager manager, SKFontStyle style) =>
        [.. manager.FontFamilies.OrderBy(IsSerifOrMono).Select(family => manager.MatchFamily(family, style)).OfType<SKTypeface>()];

    internal static bool IsSerifOrMono(string family) =>
        (family.Contains("Serif", StringComparison.OrdinalIgnoreCase) && !family.Contains("Sans", StringComparison.OrdinalIgnoreCase))
        || family.Contains("Mono", StringComparison.OrdinalIgnoreCase);
}
