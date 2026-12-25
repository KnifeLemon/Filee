// Text art bent into a shape (HTextWarp): where a point of the unbent text goes, and glyph outlines taken there. Both the
// text and the shape are in the unit square, y down. Straight pieces of an outline are cut short enough to bend with the
// shape, curves cut into shorter ones whose control points are moved. Slides' WordArt (Slides/TextWarps) is bent the
// same way.

using Filee.Engines.Hwp.Hwpx;
using SkiaSharp;

namespace Filee.Engines.Typesetting;

internal static class TextWarp
{
    /// <summary>A straight piece as long as the text is wide or high is cut into this many.</summary>
    private const int LinePieces = 32;
    private const int CurvePieces = 12;

    /// <summary>Points of outlines that are bent piece by piece; beyond, only the outlines' own points are moved.</summary>
    private const int MaxPoints = 200_000;

    /// <summary>Where the point <paramref name="u"/> across and <paramref name="v"/> down goes.</summary>
    public static (double X, double Y) Map(HTextWarp warp, double u, double v)
    {
        if (warp.FlipHorizontal)
            u = 1 - u;
        if (warp.FlipVertical)
            v = 1 - v;
        var (x, y) = Unflipped(warp.Kind, warp.Amount, u, v);
        return (warp.FlipHorizontal ? 1 - x : x, warp.FlipVertical ? 1 - y : y);
    }

    private static (double X, double Y) Unflipped(HTextWarpKind kind, double amount, double u, double v)
    {
        // 0 at both ends and 1 in the middle: straight, and round.
        var tent = 1 - Math.Abs(2 * u - 1);
        var round = 4 * u * (1 - u);
        switch (kind)
        {
            case HTextWarpKind.Taper:
                return Between(0, 1 - (1 - amount) * u);
            case HTextWarpKind.Reduce:
                return Between(Half(amount) * u, 1 - Half(amount) * u);
            case HTextWarpKind.Trapezoid:
                return (Narrowed(Math.Min(amount, 0.49) * (1 - v)), v);
            case HTextWarpKind.Notch:
                return Between(amount * tent, 1);
            case HTextWarpKind.Chevron:
                return Between(amount * (1 - tent), 1 - amount * tent);
            case HTextWarpKind.BowTie:
                return Between(Half(amount) * tent, 1 - Half(amount) * tent);
            case HTextWarpKind.Hexagon:
                return Between(Half(amount) * (1 - tent), 1 - Half(amount) * (1 - tent));
            case HTextWarpKind.Wave:
                {
                    var top = amount * (1 + Math.Sin(2 * Math.PI * u)) / 2;
                    return Between(top, top + 1 - amount);
                }
            case HTextWarpKind.Hill:
                {
                    var top = amount * (1 + Math.Cos(2 * Math.PI * u)) / 2;
                    return Between(top, top + 1 - amount);
                }
            case HTextWarpKind.SunkenTop:
                return Between(amount * round, 1);
            case HTextWarpKind.Deflate:
                return Between(Half(amount) * round, 1 - Half(amount) * round);
            case HTextWarpKind.Inflate:
                return Between(Half(amount) * (1 - round), 1 - Half(amount) * (1 - round));
            case HTextWarpKind.RoundTop:
                return Between(amount * (1 - round), 1);
            case HTextWarpKind.Grow:
                {
                    var edge = Math.Min(2 * Half(amount) * (1 - u), 0.37);
                    return Between(edge, 1 - edge);
                }
            case HTextWarpKind.Fan:
                return (Narrowed(amount * v), 0.15 * round + 0.85 * v);
            case HTextWarpKind.Bowl:
                return (Narrowed(amount * v), 0.25 * round + 0.75 * v);
            case HTextWarpKind.Arch:
                {
                    var (sin, cos) = Math.SinCos(Math.PI * (1 - u));
                    var radius = 1 - amount * v;
                    return (0.5 + 0.5 * radius * cos, 1 - radius * sin);
                }
            default:
                return (u, v);
        }

        (double, double) Between(double top, double bottom) => (u, top + (bottom - top) * v);
        double Narrowed(double side) => side + (1 - 2 * side) * u;
        static double Half(double share) => Math.Min(share, 0.49); // of two edges that must not meet
    }

    /// <summary><paramref name="outlines"/>, whose text spans <paramref name="from"/>, bent into the shape in <paramref name="into"/>.</summary>
    public static SKPath Bend(SKPath outlines, SKRect from, HTextWarp warp, SKRect into) => Bend(outlines, from, (u, v) =>
    {
        var (x, y) = Map(warp, u, v);
        return new SKPoint((float)(into.Left + x * into.Width), (float)(into.Top + y * into.Height));
    });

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
}
