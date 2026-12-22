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
            if (face is not null && face.ContainsGlyph(codePoint))
                return face;
            // On Windows and macOS the system has looked through every font already.
            return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? face
                : InstalledFaces(style).FirstOrDefault(candidate => candidate.ContainsGlyph(codePoint)) ?? face;
        });

    /// <summary>Opens the installed families now, so the first letter looked for doesn't wait for them.</summary>
    internal static void Warm(SKFontStyle style) => _ = InstalledFaces(style);

    /// <summary>The installed families' faces in the style, sans-serif first: opened once, not for every letter looked for.</summary>
    private static SKTypeface[] InstalledFaces(SKFontStyle style) =>
        Installed.GetOrAdd((style.Weight, style.Slant), _ => new Lazy<SKTypeface[]>(() =>
            [.. SKFontManager.Default.FontFamilies.OrderBy(IsSerifOrMono).Select(family => SKFontManager.Default.MatchFamily(family, style))
                .OfType<SKTypeface>()])).Value;

    internal static bool IsSerifOrMono(string family) =>
        (family.Contains("Serif", StringComparison.OrdinalIgnoreCase) && !family.Contains("Sans", StringComparison.OrdinalIgnoreCase))
        || family.Contains("Mono", StringComparison.OrdinalIgnoreCase);
}
