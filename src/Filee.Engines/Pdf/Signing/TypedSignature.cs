// Turns a typed name into outlines, so the PDF shows it without the font being installed or embedded. Filee ships no
// handwriting font, so the name is written in one installed on the computer.

using System.Globalization;
using Filee.Engines.Fonts;
using SkiaSharp;

namespace Filee.Engines.Pdf.Signing;

/// <summary>Turns text into outlines, so the PDF never depends on the font being installed.</summary>
public static class TypedSignature
{
    /// <summary>Font size used for the outline, in artwork units.</summary>
    public const float FontSize = 100;

    /// <summary>
    /// Handwriting fonts that come with Windows, macOS or common Linux desktops, best first. Those installed are
    /// offered, followed by the system's default font.
    /// </summary>
    private static readonly string[] HandwritingFamilies =
    [
        "Segoe Script", "Ink Free", "Lucida Handwriting", "Brush Script MT", "Gabriola",
        "Snell Roundhand", "Apple Chancery", "Bradley Hand", "Noteworthy",
        "Z003", "URW Chancery L", "TeX Gyre Chorus", "Comic Neue",
    ];

    /// <summary>The handwriting fonts installed here, then the default font, so the list is never empty.</summary>
    public static IReadOnlyList<string> InstalledFamilies(IEnumerable<string>? installed = null)
    {
        var present = new HashSet<string>(installed ?? SKFontManager.Default.GetFontFamilies(), StringComparer.OrdinalIgnoreCase);
        var families = HandwritingFamilies.Where(present.Contains).ToList();
        var fallback = SKTypeface.Default.FamilyName;
        if (!families.Contains(fallback, StringComparer.OrdinalIgnoreCase))
            families.Add(fallback);
        return families;
    }

    /// <summary>Outlines the text in the installed font <paramref name="family"/>.</summary>
    public static VectorSignature? Create(string text, string family, InkColor ink)
    {
        using var typeface = SKTypeface.FromFamilyName(family) ?? SKTypeface.Default;
        return Create(text, typeface, ink);
    }

    /// <summary>
    /// Outlines the text. Letters the font lacks are taken from another installed font that has them. Returns null
    /// when no character leaves ink.
    /// </summary>
    public static VectorSignature? Create(string text, SKTypeface typeface, InkColor ink)
    {
        var path = new SignaturePath();
        var x = 0f;
        var fallbacks = new List<SKTypeface>();
        try
        {
            foreach (var (run, face) in Runs(text, typeface, fallbacks))
            {
                using var font = new SKFont(face, FontSize);
                Outline(path, run, font, x);
                x += font.MeasureText(run);
            }
        }
        finally
        {
            foreach (var fallback in fallbacks)
                fallback.Dispose();
        }
        return VectorSignature.FromPath(path, ink);
    }

    // Splits the text where the font that has its letters changes.
    private static IEnumerable<(string Run, SKTypeface Face)> Runs(string text, SKTypeface primary, List<SKTypeface> fallbacks)
    {
        var run = new System.Text.StringBuilder();
        SKTypeface? current = null;
        var letters = StringInfo.GetTextElementEnumerator(text);
        while (letters.MoveNext())
        {
            var letter = letters.GetTextElement();
            var codepoint = char.ConvertToUtf32(letter, 0);
            var face = char.IsWhiteSpace(letter[0]) || primary.ContainsGlyph(codepoint)
                ? current ?? primary
                : fallbacks.FirstOrDefault(f => f.ContainsGlyph(codepoint)) ?? Fallback(codepoint, fallbacks) ?? primary;
            if (current is not null && face != current)
            {
                yield return (run.ToString(), current);
                run.Clear();
            }
            current = face;
            run.Append(letter);
        }
        if (current is not null && run.Length > 0)
            yield return (run.ToString(), current);
    }

    private static SKTypeface? Fallback(int codepoint, List<SKTypeface> fallbacks)
    {
        var face = GlyphFallback.Match(codepoint, SKFontStyle.Normal);
        if (face is not null)
            fallbacks.Add(face);
        return face;
    }

    private static void Outline(SignaturePath path, string text, SKFont font, float x)
    {
        using var outline = font.GetTextPath(text, new SKPoint(x, 0));
        if (outline is null) return;
        using var iterator = outline.CreateRawIterator();
        var points = new SKPoint[4];
        SKPathVerb verb;
        while ((verb = iterator.Next(points)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move: path.MoveTo(P(points[0])); break;
                case SKPathVerb.Line: path.LineTo(P(points[1])); break;
                case SKPathVerb.Quad: AddConic(path, points, 1); break;
                case SKPathVerb.Conic: AddConic(path, points, iterator.ConicWeight()); break;
                case SKPathVerb.Cubic: path.CubicTo(P(points[1]), P(points[2]), P(points[3])); break;
                case SKPathVerb.Close: path.Close(); break;
            }
        }
    }

    // With a weight of 1 a conic is a quadratic curve and the conversion is exact.
    private static void AddConic(SignaturePath path, SKPoint[] p, double weight)
    {
        var k = 4.0 / 3 * weight / (1 + weight);
        path.CubicTo(
            new(p[0].X + k * (p[1].X - p[0].X), p[0].Y + k * (p[1].Y - p[0].Y)),
            new(p[2].X + k * (p[1].X - p[2].X), p[2].Y + k * (p[1].Y - p[2].Y)),
            P(p[2]));
    }

    private static PointD P(SKPoint p) => new(p.X, p.Y);
}
