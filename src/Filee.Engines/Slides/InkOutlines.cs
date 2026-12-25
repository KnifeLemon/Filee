// Ink strokes as shapes of a slide: what a pen of even, round width drew as lines with that width, everything else as
// the area its tip passed over (the convex hulls of the tip at each two points after one another, all wound the same
// way so that overlaps stay filled). Strokes after one another with the same opaque brush are one shape.
//
// Hostile input: filling a path takes time with the square of the lines that cross in it. An opaque stroke is therefore
// drawn in pieces of MaxPiece points, and a see-through one, which must be one path to stay even where it crosses
// itself, has every nth of its points when it has more than MaxWhole.

using SkiaSharp;

namespace Filee.Engines.Slides;

internal static class InkOutlines
{
    /// <summary>Points of the areas made for one piece of ink; the strokes past it are drawn as lines of even width.</summary>
    private const int MaxAreaPoints = 2_000_000;

    /// <summary>The same for a deck written as another one, whose areas are merged into outlines that don't overlap.</summary>
    private const int MaxMergedPoints = 200_000;

    /// <summary>Points of one merged outline.</summary>
    private const int MaxOutline = 4000;

    private const int MaxPiece = 1000;

    /// <summary>Ten seconds of a pen that is read 200 times a second.</summary>
    private const int MaxWhole = 2000;

    /// <summary>
    /// The strokes of <paramref name="ink"/> in a box of <paramref name="size"/>: the box is that of the points, as
    /// PowerPoint writes it, so a stroke reaches out of it by half its pen.
    /// </summary>
    /// <param name="editable">For a deck written as another one: a highlighter's colour half see-through, as neither PPTX nor ODF has a shape that multiplies.</param>
    public static List<SlideShape> Shapes(Ink ink, SKSize size, bool editable)
    {
        var (left, top, right, bottom) = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
        foreach (var point in ink.Strokes.SelectMany(s => s.Points))
            (left, top, right, bottom) = (Math.Min(left, point.X), Math.Min(top, point.Y), Math.Max(right, point.X), Math.Max(bottom, point.Y));
        static (float Scale, float Offset) Fit(float from, float to, float length) =>
            to - from > 0 && length > 0 ? (length / (to - from), -from * length / (to - from)) : (1, (length - from - to) / 2);
        var (scaleX, moveX) = Fit(left, right, size.Width);
        var (scaleY, moveY) = Fit(top, bottom, size.Height);

        var shapes = new List<SlideShape>();
        var lines = new List<SKPath>();
        InkBrush? pen = null;
        var room = editable ? MaxMergedPoints : MaxAreaPoints;
        void Flush()
        {
            if (lines.Count > 0)
                shapes.Add(Shape(lines, null, new SlideLine(new SolidFill(pen!.Color), (pen.Width + pen.Height) / 2, Cap: SKStrokeCap.Round)));
            lines = [];
        }
        foreach (var stroke in ink.Strokes.SelectMany(Pieces))
        {
            var brush = stroke.Brush;
            var points = Array.ConvertAll(stroke.Points, p => new SKPoint(p.X * scaleX + moveX, p.Y * scaleY + moveY));
            var isRound = !brush.IsFlat && Math.Abs(brush.Width - brush.Height) < 0.01f && stroke.Pressure is null;
            // A dot, however many times the pen was read while it stood still.
            var single = Array.TrueForAll(points, p => p == points[0]);
            if (single)
                points = [points[0]];
            if (brush.IsMarker && editable)
                brush = brush with { Color = brush.Color.WithAlpha((byte)(brush.Color.Alpha / 2)) };
            if (single || (brush.IsMarker || !isRound) && room > 0)
            {
                var hulls = Area(points, stroke.Pressure, brush, ref room);
                var areas = editable ? Merged(hulls) : [Together(hulls)];
                // What shines through can't be put together from pieces that overlap.
                if (areas is not null && (areas.Count == 1 || brush.Color.Alpha == 255))
                {
                    Flush();
                    foreach (var area in areas)
                    {
                        var shape = Shape([area], new SolidFill(brush.Color), null);
                        shape.IsMarker = brush.IsMarker && !editable;
                        shapes.Add(shape);
                    }
                    continue;
                }
            }
            if (pen != brush || brush.Color.Alpha < 255)
                Flush();
            pen = brush;
            lines.Add(Line(points, brush.IsCurved));
        }
        Flush();
        return shapes;
    }

    private static IEnumerable<InkStroke> Pieces(InkStroke stroke)
    {
        var count = stroke.Points.Length;
        if (stroke.Brush.IsMarker || stroke.Brush.Color.Alpha < 255)
        {
            if (count <= MaxWhole)
                return [stroke];
            var step = (count + MaxWhole - 2) / (MaxWhole - 1);
            var kept = Enumerable.Range(0, count).Where(i => i % step == 0 || i == count - 1).ToArray();
            return [stroke with { Points = [.. kept.Select(i => stroke.Points[i])], Pressure = stroke.Pressure is { } p ? [.. kept.Select(i => p[i])] : null }];
        }
        if (count <= MaxPiece)
            return [stroke];
        // Each piece starts at the last point of the one before.
        return Enumerable.Range(0, (count - 2) / (MaxPiece - 1) + 1).Select(n =>
        {
            var from = n * (MaxPiece - 1);
            var to = Math.Min(count, from + MaxPiece);
            return stroke with { Points = stroke.Points[from..to], Pressure = stroke.Pressure?[from..to] };
        });
    }

    private static SlideShape Shape(List<SKPath> paths, SlideFill? fill, SlideLine? line)
    {
        var bounds = paths[0].Bounds;
        foreach (var path in paths)
        {
            var own = path.Bounds;
            bounds = new SKRect(Math.Min(bounds.Left, own.Left), Math.Min(bounds.Top, own.Top), Math.Max(bounds.Right, own.Right), Math.Max(bounds.Bottom, own.Bottom));
        }
        foreach (var path in paths)
            path.Offset(-bounds.Left, -bounds.Top);
        return new SlideShape { Bounds = bounds, Paths = [.. paths.Select(p => new SlidePath(p, fill is null ? PathFill.None : PathFill.Normal, line is not null))], Fill = fill, Line = line };
    }

    /// <summary>A line through the points; a curved one touches the middle between each two and bends at the points.</summary>
    private static SKPath Line(SKPoint[] points, bool isCurved)
    {
        var path = new SKPath();
        path.MoveTo(points[0]);
        if (!isCurved || points.Length < 3)
        {
            foreach (var point in points.AsSpan(1))
                path.LineTo(point);
            return path;
        }
        for (var i = 1; i < points.Length - 2; i++)
            path.QuadTo(points[i], new SKPoint((points[i].X + points[i + 1].X) / 2, (points[i].Y + points[i + 1].Y) / 2));
        path.QuadTo(points[^2], points[^1]);
        return path;
    }

    private static SKPath Together(IEnumerable<SKPoint[]> hulls)
    {
        var path = new SKPath { FillType = SKPathFillType.Winding };
        foreach (var hull in hulls)
            path.AddPoly(hull);
        return path;
    }

    /// <summary>
    /// The hulls as outlines that don't overlap in themselves, since DrawingML leaves a hole where two outlines of a path
    /// do: one, or several over each other for a long stroke. Null when they can't be merged.
    /// </summary>
    private static List<SKPath>? Merged(List<SKPoint[]> hulls)
    {
        var areas = new List<SKPath>();
        SKPath? area = null;
        foreach (var part in hulls.Chunk(64))
        {
            using var overlapping = Together(part);
            if (overlapping.Simplify() is not { } piece)
                return null;
            if (area is null)
            {
                area = piece;
                continue;
            }
            using (piece)
            using (var before = area)
                area = before.Op(piece, SKPathOp.Union);
            if (area is null)
                return null;
            if (area.PointCount > MaxOutline)
            {
                areas.Add(area);
                area = null;
            }
        }
        if (area is not null)
            areas.Add(area);
        return areas;
    }

    /// <summary>What the pen's tip passes over: the convex hulls of the tip at each two points.</summary>
    private static List<SKPoint[]> Area(SKPoint[] points, float[]? pressure, InkBrush brush, ref int room)
    {
        SKPoint[] Tip(int i)
        {
            var size = pressure is null ? 1 : 0.5f + pressure[i];
            var (w, h) = (brush.Width * size / 2, brush.Height * size / 2);
            var at = points[i];
            if (brush.IsFlat)
                return [new(at.X - w, at.Y - h), new(at.X + w, at.Y - h), new(at.X + w, at.Y + h), new(at.X - w, at.Y + h)];
            var corners = new SKPoint[Math.Max(w, h) switch { < 1 => 8, < 4 => 12, _ => 24 }];
            for (var c = 0; c < corners.Length; c++)
            {
                var (sin, cos) = MathF.SinCos(c * MathF.Tau / corners.Length);
                corners[c] = new SKPoint(at.X + w * cos, at.Y + h * sin);
            }
            return corners;
        }

        var last = Tip(0);
        if (points.Length == 1)
            return [last];
        var hulls = new List<SKPoint[]>();
        // Points closer than a tenth of the tip make no difference one sees.
        var near = Math.Max(0.05f, Math.Min(brush.Width, brush.Height) / 10);
        var from = 0;
        for (var i = 1; i < points.Length; i++)
        {
            if (i < points.Length - 1 && SKPoint.Distance(points[from], points[i]) < near)
                continue;
            var next = Tip(i);
            var hull = Hull([.. last, .. next]);
            room -= hull.Length;
            hulls.Add(hull);
            (last, from) = (next, i);
        }
        return hulls;
    }

    /// <summary>The convex hull of a few points, always the same way round.</summary>
    private static SKPoint[] Hull(SKPoint[] points)
    {
        Array.Sort(points, (a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        var hull = new SKPoint[points.Length * 2];
        var count = 0;
        static double Turn(SKPoint a, SKPoint b, SKPoint c) => ((double)b.X - a.X) * ((double)c.Y - a.Y) - ((double)b.Y - a.Y) * ((double)c.X - a.X);
        void Add(SKPoint point, int floor)
        {
            while (count >= floor && Turn(hull[count - 2], hull[count - 1], point) <= 0)
                count--;
            hull[count++] = point;
        }
        foreach (var point in points)
            Add(point, 2);
        var lower = count + 1;
        for (var i = points.Length - 2; i >= 0; i--)
            Add(points[i], lower);
        return hull[..Math.Max(1, count - 1)];
    }
}
