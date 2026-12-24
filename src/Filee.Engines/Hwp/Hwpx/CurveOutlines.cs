// The outlines of 한글's curves (hp:curve) and arcs (hp:arc): for the renderer, which draws them from their points, and as
// paths (HPath) for documents read to be written in other formats.

using SkiaSharp;

namespace Filee.Engines.Hwp.Hwpx;

internal static class CurveOutlines
{
    /// <summary>
    /// The outline of a curve or arc as a path in the geometry's own size; null for other geometry, one that draws nothing
    /// or one of more than <see cref="OpenPaths.MaxSegments"/> pieces.
    /// </summary>
    public static HPath? Path(HGeometry geometry)
    {
        static SKPoint Point(HPoint p) => new(p.X, p.Y);
        using var path = new SKPath();
        if (geometry.Segments is { Count: > 0 and <= OpenPaths.MaxSegments } segments)
            Curve(path, [.. segments.Select(s => (s.Curve, Point(s.Start), Point(s.End)))]);
        else if (geometry.Arc is { } arc)
            Arc(path, arc.Kind, Point(arc.Center), Point(arc.Axis1), Point(arc.Axis2));
        return OpenPaths.FromSkia(path, shape: true);
    }

    /// <summary>
    /// A 한글 curve: straight pieces as lines, curved ones as a smooth curve through the points (Catmull-Rom, its
    /// tangent at a point parallel to the line between its neighbours; a closed curve's ends are neighbours).
    /// </summary>
    public static void Curve(SKPath path, IReadOnlyList<(bool Curved, SKPoint Start, SKPoint End)> segments)
    {
        var closed = segments[0].Start == segments[^1].End;
        path.MoveTo(segments[0].Start);
        for (var i = 0; i < segments.Count; i++)
        {
            var (curved, p1, p2) = segments[i];
            if (!curved)
            {
                path.LineTo(p2);
                continue;
            }
            var p0 = i > 0 ? segments[i - 1].Start : closed ? segments[^1].Start : p1;
            var p3 = i + 1 < segments.Count ? segments[i + 1].End : closed ? segments[0].End : p2;
            path.CubicTo(
                new SKPoint(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6),
                new SKPoint(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6),
                p2);
        }
        if (closed)
            path.Close();
    }

    /// <summary>
    /// An arc of the ellipse about <paramref name="center"/> from its first axis point to its second, counterclockwise as
    /// 한글 draws it; a pie goes through the centre, a chord straight back.
    /// </summary>
    public static void Arc(SKPath path, HArcKind kind, SKPoint center, SKPoint first, SKPoint second)
    {
        var rx = Math.Max(Math.Abs(first.X - center.X), Math.Abs(second.X - center.X));
        var ry = Math.Max(Math.Abs(first.Y - center.Y), Math.Abs(second.Y - center.Y));
        if (rx <= 0 || ry <= 0)
            return;
        var start = Angle(first, center, rx, ry);
        var sweep = Angle(second, center, rx, ry) - start;
        if (sweep >= 0)
            sweep -= 360;
        path.AddArc(new SKRect(center.X - rx, center.Y - ry, center.X + rx, center.Y + ry), start, sweep);
        if (kind == HArcKind.Pie)
            path.LineTo(center);
        if (kind != HArcKind.Normal)
            path.Close();
    }

    /// <summary>The angle of a point on an ellipse, in degrees clockwise from the right (as Skia measures arcs).</summary>
    private static float Angle(SKPoint point, SKPoint center, float rx, float ry) =>
        (float)(Math.Atan2((point.Y - center.Y) / ry, (point.X - center.X) / rx) * 180 / Math.PI);
}
