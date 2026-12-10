// Setup draws with Windows' own UI fonts, and Han takes the shapes of its UI language like in the app (#1121).

using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Filee.App.Services;

namespace Filee.Setup.Tests;

public class SetupFontTests
{
    /// <summary>Each CJK region's Windows fonts.</summary>
    private static readonly Dictionary<string, string[]> CjkFonts = new()
    {
        ["ja"] = ["Yu Gothic UI", "Meiryo"],
        ["ko"] = ["Malgun Gothic"],
        ["zh-CN"] = ["Microsoft YaHei"],
        ["zh-TW"] = ["Microsoft JhengHei UI", "Microsoft JhengHei"],
    };

    /// <summary>
    /// 直 has a different shape in each region's font. It takes the first of the chain's fonts whose face at that weight
    /// has it, one of the UI language's (Korean for the others): never Windows' fallback, which answers Han with one
    /// font whatever the chain asks for (the system language's, Yu Gothic UI on most).
    /// </summary>
    [AvaloniaTheory]
    [InlineData("ja", "ja")]
    [InlineData("ko", "ko")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("en", "ko")]
    [InlineData("ar", "ko")]
    public void Han_takes_the_ui_languages_shapes(string language, string region)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows' UI fonts.");
        var font = SetupFont(language);
        var families = Families(language);

        foreach (var weight in new[] { FontWeight.Normal, FontWeight.SemiBold, FontWeight.Bold })
        {
            var expected = families.Select(f => Face(f, weight, '直')).FirstOrDefault(f => f is not null);
            Assert.SkipUnless(expected is not null, "No font in the chain has 直.");

            var actual = Assert.Single(FontsDrawing("直", font, weight)).Family;
            Assert.Equal(expected, actual);
            Assert.Contains(CjkFonts[region], f => actual.StartsWith(f.Replace(" UI", ""), StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The other scripts still take the first of the chain's fonts that has them, Latin Segoe UI.</summary>
    [AvaloniaTheory]
    [InlineData("en", "Install")]
    [InlineData("hi", "न")]
    [InlineData("th", "ก")]
    [InlineData("ar", "م")]
    public void Other_scripts_take_the_first_font_that_has_them(string language, string text)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows' UI fonts.");
        var font = SetupFont(language);

        foreach (var weight in new[] { FontWeight.Normal, FontWeight.Bold })
        {
            var expected = Families(language).Select(f => Face(f, weight, text[0])).FirstOrDefault(f => f is not null);
            Assert.SkipUnless(expected is not null, $"No font in the chain has {text}.");

            Assert.All(FontsDrawing(text, font, weight), run => Assert.Equal(expected, run.Family));
        }
    }

    /// <summary>The font Setup puts into its resources for <paramref name="language"/>.</summary>
    private static FontFamily SetupFont(string language)
    {
        var app = Application.Current!;
        App.ApplyLook(app, new SetupTexts(language));
        return Assert.IsType<FontFamily>(app.Resources["AppFontFamily"]);
    }

    /// <summary>The chain's family names, without the collection's key.</summary>
    private static List<string> Families(string language) =>
        SoftPalette.SystemFontFamilies(language).Split(", ")
            .Select(f => f.StartsWith(SoftPalette.SystemKey + "#", StringComparison.Ordinal) ? f[(SoftPalette.SystemKey.Length + 1)..] : f)
            .ToList();

    /// <summary>What a piece of text is drawn in, run by run, as a TextBlock lays it out.</summary>
    private static List<(string Text, string Family)> FontsDrawing(string text, FontFamily font, FontWeight weight)
    {
        using var layout = new TextLayout(text, new Typeface(font, FontStyle.Normal, weight), 14, Brushes.Black);
        return [.. layout.TextLines.SelectMany(l => l.TextRuns).OfType<ShapedTextRun>()
            .Select(r => (r.Text.ToString(), r.GlyphRun.GlyphTypeface.FamilyName))];
    }

    /// <summary>The family of <paramref name="family"/>'s installed face at <paramref name="weight"/> when it has the letter.</summary>
    private static string? Face(string family, FontWeight weight, char letter) =>
        FontManager.Current.SystemFonts.TryGetGlyphTypeface(family, FontStyle.Normal, weight, FontStretch.Normal, out var face)
        && face.CharacterToGlyphMap.TryGetGlyph(letter, out _)
            ? face.FamilyName
            : null;
}
