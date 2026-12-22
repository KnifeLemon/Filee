// Skia finds a font for a letter on Linux. Every output carries the libSkiaSharp.so built with fontconfig
// (Directory.Build.targets), not the NoDependencies build PDFtoImage asks for: that one never matched a letter
// (MatchCharacter returned null with a CJK font installed), so CAD, PDF and label text in other scripts drew as boxes.

using Filee.Engines.Fonts;
using SkiaSharp;

namespace Filee.Engines.Tests;

public class SkiaFontFallbackTests
{
    [Fact]
    public void A_letter_finds_an_installed_font_that_has_it()
    {
        const int han = '中';
        var fonts = SKFontManager.Default;
        // Looked for by family, which works without fontconfig too: the CI job's fonts-noto-cjk has it.
        Assert.SkipUnless(fonts.FontFamilies.Any(family => Has(fonts, family, han)), "No installed font has 中.");
        // Not disposed: Skia hands out one shared object per face, which other tests' caches may hold.
        var face = fonts.MatchCharacter(han);
        Assert.NotNull(face);
        Assert.True(face.ContainsGlyph(han), $"{face.FamilyName} has no 中");
    }

    [Fact]
    public void GlyphFallback_never_names_a_font_without_the_letter()
    {
        const int han = '中';
        var fonts = SKFontManager.Default;
        Assert.SkipUnless(fonts.FontFamilies.Any(family => Has(fonts, family, han)), "No installed font has 中.");
        // fontconfig can name an X11 bitmap font (Misc Fixed Wide) first, which lacks the letter.
        var face = GlyphFallback.Match(han, SKFontStyle.Normal);
        Assert.NotNull(face);
        Assert.True(face.ContainsGlyph(han), $"{face.FamilyName} has no 中");
    }

    [Fact]
    public void Linux_loads_the_skia_built_with_fontconfig()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "fontconfig is Skia's font lookup on Linux only.");
        _ = SKFontManager.Default.FontFamilyCount;   // loads libSkiaSharp
        var library = File.ReadLines("/proc/self/maps")
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault())
            .FirstOrDefault(path => path?.EndsWith("/libSkiaSharp.so", StringComparison.Ordinal) == true);
        Assert.NotNull(library);
        var bytes = File.ReadAllBytes(library);
        Assert.True(System.Text.Encoding.ASCII.GetString(bytes).Contains("libfontconfig.so.1", StringComparison.Ordinal),
            $"{library} is the build without fontconfig");
    }

    private static bool Has(SKFontManager fonts, string family, int codePoint) =>
        fonts.MatchFamily(family)?.ContainsGlyph(codePoint) == true;
}
