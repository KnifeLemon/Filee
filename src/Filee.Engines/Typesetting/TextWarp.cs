// Bending text: outlines taken where a mapping of the unit square (y down) puts them, and the letters that go with them.
// Straight pieces of an outline are cut short enough to bend with the shape, curves cut into shorter ones whose control
// points are moved. Used for slides' WordArt (Slides/SlideRenderer.Letters) and that of documents (TextArtBend).

using Filee.Engines.Rendering;
using SkiaSharp;

namespace Filee.Engines.Typesetting;

internal static class TextWarp
{
    /// <summary>A straight piece as long as the text is wide or high is cut into this many.</summary>
    private const int LinePieces = 32;
    private const int CurvePieces = 12;

    /// <summary>Letters of one bent text at most (so many outlines squeezed into one shape take minutes to fill).</summary>
    public const int MaxLetters = 1000;

    /// <summary>Points of outlines that are bent piece by piece; beyond, only the outlines' own points are moved.</summary>
    private const int MaxPoints = 200_000;

    /// <summary>
    /// <paramref name="outlines"/>, whose text spans <paramref name="from"/>, with every point where
    /// <paramref name="map"/> puts what is that share of the span across and down.
    /// </summary>
    public static SKPath Bend(SKPath outlines, SKRect from, Func<double, double, SKPoint> map)
    {
        var bent = new SKPath { FillType = outlines.FillType };
        var whole = outlines.PointCount > MaxPoints;
        SKPoint To(SKPoint p) => map((p.X - from.Left) / from.Width, (p.Y - from.Top) / from.Height);
        int Pieces(ReadOnlySpan<SKPoint> points, int most)
        {
            if (whole)
                return 1;
            var (left, right, top, bottom) = (points[0].X, points[0].X, points[0].Y, points[0].Y);
            foreach (var p in points[1..])
                (left, right, top, bottom) = (Math.Min(left, p.X), Math.Max(right, p.X), Math.Min(top, p.Y), Math.Max(bottom, p.Y));
            return (int)Math.Clamp(Math.Ceiling(Math.Max((right - left) / from.Width, (bottom - top) / from.Height) * most), 1, most);
        }

        using var iterator = outlines.CreateRawIterator();
        var points = new SKPoint[4];
        var start = default(SKPoint);
        var last = default(SKPoint);
        for (var verb = iterator.Next(points); verb != SKPathVerb.Done; verb = iterator.Next(points))
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    start = last = points[0];
                    bent.MoveTo(To(start));
                    break;
                case SKPathVerb.Line:
                    Line(points[0], points[1]);
                    last = points[1];
                    break;
                case SKPathVerb.Quad:
                case SKPathVerb.Conic: // no glyph has one; its control point serves as a quadratic's
                    {
                        var (a, b, c) = (points[0], points[1], points[2]);
                        var pieces = Pieces([a, b, c], CurvePieces);
                        for (var i = 0; i < pieces; i++)
                        {
                            // The part from t to s of a quadratic: its middle control point is the curve's blossom at (t, s).
                            var (t, s) = (i / (float)pieces, (i + 1) / (float)pieces);
                            var middle = Mix(Mix(a, b, t), Mix(b, c, t), s);
                            var end = Mix(Mix(a, b, s), Mix(b, c, s), s);
                            bent.QuadTo(To(middle), To(end));
                        }
                        last = c;
                        break;
                    }
                case SKPathVerb.Cubic:
                    {
                        var (a, b, c, d) = (points[0], points[1], points[2], points[3]);
                        var pieces = Pieces([a, b, c, d], CurvePieces);
                        SKPoint Blossom(float r, float s, float t)
                        {
                            var (p, q, o) = (Mix(a, b, r), Mix(b, c, r), Mix(c, d, r));
                            return Mix(Mix(p, q, s), Mix(q, o, s), t);
                        }
                        for (var i = 0; i < pieces; i++)
                        {
                            var (t, s) = (i / (float)pieces, (i + 1) / (float)pieces);
                            bent.CubicTo(To(Blossom(t, t, s)), To(Blossom(t, s, s)), To(Blossom(s, s, s)));
                        }
                        last = d;
                        break;
                    }
                case SKPathVerb.Close:
                    Line(last, start);
                    last = start;
                    bent.Close();
                    break;
            }
        }
        return bent;

        void Line(SKPoint a, SKPoint b)
        {
            if (a == b)
                return;
            var pieces = Pieces([a, b], LinePieces);
            for (var i = 1; i <= pieces; i++)
                bent.LineTo(To(Mix(a, b, i / (float)pieces)));
        }
        static SKPoint Mix(SKPoint a, SKPoint b, float t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }

    /// <summary>The flat mapping closest at a point to the bend <paramref name="map"/> does to what spans <paramref name="ink"/>.</summary>
    public static SKMatrix Near(Func<double, double, SKPoint> map, SKRect ink, SKPoint at)
    {
        const double Step = 1e-3;
        var (u, v) = (Math.Clamp((at.X - ink.Left) / ink.Width, 0, 1), Math.Clamp((at.Y - ink.Top) / ink.Height, 0, 1));
        var (left, right, over, under, to) = (map(u - Step, v), map(u + Step, v), map(u, v - Step), map(u, v + Step), map(u, v));
        var (a, b) = ((float)((right.X - left.X) / (2 * Step * ink.Width)), (float)((under.X - over.X) / (2 * Step * ink.Height)));
        var (c, d) = ((float)((right.Y - left.Y) / (2 * Step * ink.Width)), (float)((under.Y - over.Y) / (2 * Step * ink.Height)));
        // At a point where the shape closes there is no room left: as large as the text was.
        if (!(Math.Abs(a * d - b * c) > 1e-4f))
            (a, b, c, d) = (1, 0, 0, 1);
        return new SKMatrix(a, b, to.X - a * at.X - b * at.Y, c, d, to.Y - c * at.X - d * at.Y, 0, 0, 1);
    }

    /// <summary>
    /// The box a text's outlines fill (null for an item without), which is what is bent; null when nothing is drawn. A dash
    /// isn't blown up to the shape's height.
    /// </summary>
    /// <param name="spaces">The spaces a line begins or ends with count as text.</param>
    public static SKRect? Ink(IReadOnlyList<PageItem> items, IReadOnlyList<SKPath?> outlines, bool spaces)
    {
        var ink = SKRect.Empty;
        var size = 0f;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is GlyphItem { Run: { Glyphs.Length: > 0 } run } && outlines[i] is { } outline)
            {
                size = Math.Max(size, run.Size);
                var bounds = outline.TightBounds;
                ink = ink.IsEmpty ? bounds : bounds.IsEmpty ? ink : SKRect.Union(ink, bounds);
            }
        }
        if (!(ink.Width > 0.01f) || !float.IsFinite(ink.Width * ink.Height))
            return null;
        if (ink.Height < size / 4)
            ink = new SKRect(ink.Left, ink.MidY - size / 2, ink.Right, ink.MidY + size / 2);
        if (!spaces)
            return ink;
        foreach (var run in items.OfType<GlyphItem>().Select(g => g.Run).Where(r => r.Glyphs.Length > 0 && r.Text.Length > 0 && (char.IsWhiteSpace(r.Text[0]) || char.IsWhiteSpace(r.Text[^1]))))
        {
            var place = run.Transform ?? SKMatrix.Identity;
            var (from, to) = (place.MapPoint(run.Positions.MinBy(p => p.X)), place.MapPoint(run.Positions.MaxBy(p => p.X)));
            ink = new SKRect(Math.Min(ink.Left, Math.Min(from.X, to.X)), ink.Top, Math.Max(ink.Right, Math.Max(from.X, to.X)), ink.Bottom);
        }
        return ink;
    }

    public static GlyphRun Moved(GlyphRun run, SKMatrix matrix) => run with { Transform = run.Transform is { } own ? matrix.PreConcat(own) : matrix };

    /// <summary>About the middle of a letter, where its run puts it.</summary>
    public static SKPoint Middle(GlyphRun letter) => (letter.Transform ?? SKMatrix.Identity)
        .MapPoint(new SKPoint((letter.Positions[0].X + letter.Positions[^1].X) / 2 + letter.Size * 0.25f, letter.Positions[0].Y - letter.Size * 0.3f));

    /// <summary>A run letter by letter (what the shaper made one cluster stays together), whichever way it runs.</summary>
    public static IEnumerable<GlyphRun> Letters(GlyphRun run)
    {
        int[] starts = [.. run.Clusters.Distinct().Order(), run.Text.Length];
        for (int start = 0, end; start < run.Glyphs.Length; start = end)
        {
            end = start + 1;
            while (end < run.Glyphs.Length && run.Clusters[end] == run.Clusters[start])
                end++;
            var from = run.Clusters[start];
            var next = Array.BinarySearch(starts, 0, starts.Length - 1, from) + 1;
            yield return run with
            {
                Glyphs = run.Glyphs[start..end],
                Positions = run.Positions[start..end],
                Text = run.Text[from..starts[next]],
                Clusters = new int[end - start],
            };
        }
    }
}
