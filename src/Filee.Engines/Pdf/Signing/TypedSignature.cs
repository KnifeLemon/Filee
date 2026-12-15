// Turns a typed name into outlines, so the PDF shows it without the font being installed or embedded.

using SkiaSharp;

namespace Filee.Engines.Pdf.Signing;

/// <summary>Turns text into outlines, so the PDF never depends on the font being installed.</summary>
public static class TypedSignature
{
    /// <summary>Font size used for the outline, in artwork units.</summary>
    public const float FontSize = 100;

    /// <summary>Outlines the text. Returns null when no character leaves ink.</summary>
    public static VectorSignature? Create(string text, SKTypeface typeface, InkColor ink)
    {
        using var font = new SKFont(typeface, FontSize);
        return VectorSignature.FromPath(Outline(text, font), ink);
    }

    private static SignaturePath Outline(string text, SKFont font)
    {
        var path = new SignaturePath();
        using var outline = font.GetTextPath(text, new SKPoint(0, 0));
        if (outline is null) return path;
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
        return path;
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
