// Paths of the document model (HShapeKind.Path, HPath): bent and curved connectors, open free-form lines and closed
// free-form shapes, as the readers make them and the writers take them apart.
//
// - DrawingML's connector presets (ECMA-376 Part 1, presetShapeDefinitions: bentConnector2..5, curvedConnector2..5)
//   are drawn by the slide renderer's preset definitions (Slides.PresetShapes) at the shape's size with its adjust
//   values, and the outline read back from the path they give; the preset's name, adjust values and flips go with it
//   (HConnector), so DOCX can write the connector back as itself. A connector of ODF or 한글 has only its route:
//   AsConnector finds the preset that draws the same.
// - A Skia path becomes an HPath: one open contour for a line, any contours, open or closed, for a shape (holes, several
//   parts); quadratic pieces and conics (Skia's arcs) become cubics.
// - Contours fill even-odd, as DrawingML, Word's shapes and LibreOffice do, unless the path says non-zero (HPath.NonZero):
//   EvenOdd gives such a path's outline for formats without a fill rule. OneRing joins contours into the one ring 한글's
//   polygon has, by lines there and back that enclose nothing.
// - Writers that only have polylines flatten the curves; 한글's curved connector stores two controls per cubic and
//   takes the joint between two cubics halfway between their neighbouring controls (Smooth tells when a path is so).

using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Hwp.Hwpx;

internal static class OpenPaths
{
    /// <summary>Pieces of one path at most (a damaged file can have millions of points); a longer one isn't read.</summary>
    public const int MaxSegments = 4096;

    /// <summary>Straight pieces a curve is flattened into for writers without curves: this many, a large one more (see Steps).</summary>
    public const int FlattenSteps = 8;
    private const int MaxFlattenSteps = 32;

    /// <summary>Units (1/100 pt) the straight pieces may be off a flattened curve.</summary>
    private const double FlattenTolerance = 10;

    /// <summary>The DrawingML presets that are bent or curved connectors.</summary>
    public static bool IsConnectorPreset(string? name) =>
        name is "bentConnector2" or "bentConnector3" or "bentConnector4" or "bentConnector5"
            or "curvedConnector2" or "curvedConnector3" or "curvedConnector4" or "curvedConnector5";

    /// <summary>
    /// The geometry of connector preset <paramref name="name"/> in a box <paramref name="width"/> × <paramref name="height"/>
    /// with its adjust values, mirrored by the flips, and the preset itself (<see cref="HGeometry.Connector"/>); null for
    /// another preset.
    /// </summary>
    public static HGeometry? PresetGeometry(string? name, int width, int height, IReadOnlyDictionary<string, string>? adjust, bool flipHorizontal, bool flipVertical)
    {
        if (Preset(name, width, height, adjust) is not { } path)
            return null;
        // The adjust values written back: the preset's own (adj1 .. adj3), as plain numbers.
        var kept = new List<HAdjustValue>();
        foreach (var guide in (string[])["adj1", "adj2", "adj3"])
        {
            if (adjust?.GetValueOrDefault(guide)?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["val", var number]
                && long.TryParse(number, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value))
                kept.Add(new HAdjustValue(guide, Math.Clamp(value, -10_000_000, 10_000_000)));
        }
        return new HGeometry(width, height, Path: Mirrored(path, width, height, flipHorizontal, flipVertical),
            Connector: new HConnector(name!, kept, flipHorizontal, flipVertical));
    }

    /// <summary>Units a preset's points may be from a connector's: files round them to 1/100 mm (2.8 units) or to a unit.</summary>
    private const int PresetTolerance = 5;

    /// <summary>
    /// <paramref name="geometry"/> marked as a connector's, with the preset that draws its open path when one does: right
    /// angles, or cubics joined halfway between their controls, that leave horizontally, between opposite corners of the box.
    /// </summary>
    public static HGeometry AsConnector(HGeometry geometry) =>
        geometry.Path is { Closed: false, More: null } path
            ? geometry with { Connector = PresetOf(path, geometry.Width, geometry.Height) ?? new HConnector(null, [], false, false) }
            : geometry;

    private static HConnector? PresetOf(HPath path, int width, int height)
    {
        var count = path.Segments.Count;
        var curved = path.Segments[0].Curved;
        if (width <= 0 || height <= 0 || path.Segments.Any(s => s.Curved != curved))
            return null;
        var number = curved ? count + 1 : count;
        if (number is < 2 or > 5)
            return null;
        var (flipH, flipV) = (path.End.X < path.Start.X, path.End.Y < path.Start.Y);
        var upright = Mirrored(path, width, height, flipH, flipV);
        // Each adjust value places one joint: the first and third across, the second down.
        var adjust = new List<HAdjustValue>();
        for (var i = 0; i < number - 2; i++)
        {
            var joint = upright.Segments[i].End;
            var part = i == 1 ? joint.Y / (double)height : joint.X / (double)width;
            adjust.Add(new HAdjustValue($"adj{i + 1}", (long)Math.Round(Math.Clamp(part, -100, 100) * 100_000)));
        }
        var name = (curved ? "curvedConnector" : "bentConnector") + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var drawn = Preset(name, width, height, adjust.ToDictionary(a => a.Name, a => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"val {a.Value}")));
        return drawn is not null && drawn.Segments.Count == count
            && Points(drawn).Zip(Points(upright)).All(p => Math.Abs(p.First.X - p.Second.X) <= PresetTolerance && Math.Abs(p.First.Y - p.Second.Y) <= PresetTolerance)
            ? new HConnector(name, adjust, flipH, flipV)
            : null;
    }

    /// <summary>
    /// The outline of connector preset <paramref name="name"/> in a box <paramref name="width"/> × <paramref name="height"/>
    /// (model units) with the shape's adjust values (a:gd name / fmla, as "val 50000"); null for another preset.
    /// </summary>
    public static HPath? Preset(string? name, int width, int height, IReadOnlyDictionary<string, string>? adjust)
    {
        if (!IsConnectorPreset(name) || PresetShapes.Find(name) is not { } definition)
            return null;
        var result = ShapeGeometry.Evaluate(definition, Math.Max(0, width), Math.Max(0, height), adjust, 1);
        try
        {
            return result.Paths.Where(p => p.Stroke).Select(p => FromSkia(p.Path)).FirstOrDefault(p => p is not null);
        }
        finally
        {
            foreach (var path in result.Paths)
                path.Path.Dispose();
        }
    }

    /// <summary>
    /// The one open contour of <paramref name="path"/>, or with <paramref name="shape"/> all its contours, open and
    /// closed; each point through <paramref name="map"/> (rounded to model units without it). Null when the path is empty
    /// or has more than <see cref="MaxSegments"/> pieces, and for a line when it is closed or has more than one contour.
    /// </summary>
    public static HPath? FromSkia(SKPath path, Func<SKPoint, HPoint>? map = null, bool shape = false)
    {
        map ??= p => new HPoint(Round(p.X), Round(p.Y));
        using var iterator = path.CreateRawIterator();
        var points = new SKPoint[4];
        HPoint? start = null;
        var current = default(SKPoint);
        var segments = new List<HPathSegment>();
        var contours = new List<HPath>();
        var pieces = 0;
        void Cubic(SKPoint c1, SKPoint c2, SKPoint end)
        {
            segments.Add(new HPathSegment(map(end), map(c1), map(c2)));
            current = end;
        }
        void End(bool shut)
        {
            if (start is { } first && Contour(first, segments, shut) is { } contour)
            {
                contours.Add(contour);
                pieces += contour.Segments.Count;
            }
            segments = [];
        }
        SKPathVerb verb;
        while ((verb = iterator.Next(points)) != SKPathVerb.Done)
        {
            if (pieces + segments.Count > MaxSegments)
                return null;
            switch (verb)
            {
                case SKPathVerb.Move:
                    End(shut: false);
                    // A second contour is not one open line.
                    if (!shape && contours.Count > 0)
                        return null;
                    start = map(points[0]);
                    current = points[0];
                    break;
                case SKPathVerb.Line:
                    segments.Add(new HPathSegment(map(points[1])));
                    current = points[1];
                    break;
                case SKPathVerb.Quad:
                    Cubic(Lerp(points[0], points[1], 2 / 3f), Lerp(points[2], points[1], 2 / 3f), points[2]);
                    break;
                case SKPathVerb.Conic:
                    {
                        var quads = SKPath.ConvertConicToQuads(points[0], points[1], points[2], iterator.ConicWeight(), 2);
                        for (var i = 1; i + 1 < quads.Length; i += 2)
                            Cubic(Lerp(current, quads[i], 2 / 3f), Lerp(quads[i + 1], quads[i], 2 / 3f), quads[i + 1]);
                        break;
                    }
                case SKPathVerb.Cubic:
                    Cubic(points[1], points[2], points[3]);
                    break;
                case SKPathVerb.Close:
                    if (!shape)
                        return null;
                    End(shut: true);
                    break;
            }
        }
        End(shut: false);
        return pieces <= MaxSegments ? Joined(contours) : null;
    }

    /// <summary>
    /// A contour from its pieces; null for one that draws nothing: no pieces, or closed round a single straight one (a line
    /// there and back, without an inside).
    /// </summary>
    public static HPath? Contour(HPoint start, List<HPathSegment> segments, bool closed)
    {
        if (closed && segments.Count > 1 && segments[^1] is { Curved: false } last && last.End == start)
            segments.RemoveAt(segments.Count - 1); // the straight piece back to the start: the close draws it
        return segments.Count == 0 || closed && segments is [{ Curved: false }] ? null : new HPath(start, segments, closed);
    }

    /// <summary>Contours as one path; null for none.</summary>
    public static HPath? Joined(IReadOnlyList<HPath> contours, bool nonZero = false) => contours.Count switch
    {
        0 => null,
        1 => contours[0] with { More = null, NonZero = nonZero },
        _ => contours[0] with { More = [.. contours.Skip(1).Select(c => c with { More = null, NonZero = false })], NonZero = nonZero },
    };

    /// <summary>The path with its open contours closed; null when none of them has an inside.</summary>
    public static HPath? Shut(HPath path)
    {
        var closed = path.Contours.Select(c => c.Closed ? c : Contour(c.Start, [.. c.Segments], closed: true)).OfType<HPath>().ToList();
        return Joined(closed, path.NonZero);
    }

    /// <summary>The same path with each contour through <paramref name="change"/>.</summary>
    private static HPath Each(HPath path, Func<HPath, HPath> change) =>
        change(path) with { More = path.More is null ? null : [.. path.More.Select(change)], NonZero = path.NonZero };

    /// <summary>The path as a Skia path, each point through <paramref name="map"/>.</summary>
    public static SKPath ToSkia(HPath path, Func<HPoint, SKPoint> map)
    {
        var result = new SKPath { FillType = path.NonZero ? SKPathFillType.Winding : SKPathFillType.EvenOdd };
        foreach (var contour in path.Contours)
        {
            result.MoveTo(map(contour.Start));
            foreach (var segment in contour.Segments)
            {
                if (segment is { Control1: { } c1, Control2: { } c2 })
                    result.CubicTo(map(c1), map(c2), map(segment.End));
                else
                    result.LineTo(map(segment.End));
            }
            if (contour.Closed)
                result.Close();
        }
        return result;
    }

    /// <summary>The path mirrored in a box <paramref name="width"/> × <paramref name="height"/>.</summary>
    public static HPath Mirrored(HPath path, int width, int height, bool horizontal, bool vertical)
    {
        if (!horizontal && !vertical)
            return path;
        HPoint Flip(HPoint p) => new(horizontal ? width - p.X : p.X, vertical ? height - p.Y : p.Y);
        HPoint? FlipOptional(HPoint? p) => p is { } point ? Flip(point) : null;
        return Each(path, c => new HPath(Flip(c.Start), [.. c.Segments.Select(s => new HPathSegment(Flip(s.End), FlipOptional(s.Control1), FlipOptional(s.Control2)))], c.Closed));
    }

    /// <summary>The path moved by (<paramref name="dx"/>, <paramref name="dy"/>).</summary>
    public static HPath Moved(HPath path, int dx, int dy)
    {
        if (dx == 0 && dy == 0)
            return path;
        HPoint Move(HPoint p) => new(p.X + dx, p.Y + dy);
        HPoint? MoveOptional(HPoint? p) => p is { } point ? Move(point) : null;
        return Each(path, c => new HPath(Move(c.Start), [.. c.Segments.Select(s => new HPathSegment(Move(s.End), MoveOptional(s.Control1), MoveOptional(s.Control2)))], c.Closed));
    }

    /// <summary>The smallest box around the path's points and controls (a Bézier stays inside its controls' hull).</summary>
    public static (int Left, int Top, int Right, int Bottom) Bounds(HPath path)
    {
        var points = path.Contours.SelectMany(Points).ToList();
        return (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
    }

    /// <summary>The corners of the path (its first contour) with each curve flattened into straight pieces.</summary>
    public static List<HPoint> Flattened(HPath path)
    {
        var result = new List<HPoint> { path.Start };
        var current = path.Start;
        foreach (var segment in path.Segments)
        {
            if (segment is { Control1: { } c1, Control2: { } c2 })
            {
                var steps = Steps(current, c1, c2, segment.End);
                for (var i = 1; i <= steps; i++)
                {
                    var t = i / (double)steps;
                    var u = 1 - t;
                    double At(int a, int b, int c, int d) => u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
                    result.Add(new HPoint(Round(At(current.X, c1.X, c2.X, segment.End.X)), Round(At(current.Y, c1.Y, c2.Y, segment.End.Y))));
                }
            }
            else
            {
                result.Add(segment.End);
            }
            current = segment.End;
        }
        return result;
    }

    /// <summary>
    /// The pieces that keep a cubic within <see cref="FlattenTolerance"/>: a chord over 1/n of it is off by at most its
    /// second derivative (6 times the larger second difference of its points) / 8n².
    /// </summary>
    private static int Steps(HPoint a, HPoint b, HPoint c, HPoint d)
    {
        static double Bend(HPoint p, HPoint q, HPoint r) => Math.Sqrt(Math.Pow((double)p.X - 2.0 * q.X + r.X, 2) + Math.Pow((double)p.Y - 2.0 * q.Y + r.Y, 2));
        var needed = Math.Sqrt(6 * Math.Max(Bend(a, b, c), Bend(b, c, d)) / (8 * FlattenTolerance));
        return (int)Math.Clamp(Math.Ceiling(needed), FlattenSteps, MaxFlattenSteps);
    }

    /// <summary>
    /// Every piece is a cubic and every joint lies halfway between the controls on either side of it (within
    /// <paramref name="tolerance"/> units), as in DrawingML's curved connectors: the controls alone then say the path.
    /// </summary>
    public static bool Smooth(HPath path, int tolerance = 2)
    {
        if (path.Segments.Count == 0 || path.Segments.Any(s => !s.Curved))
            return false;
        for (var i = 0; i + 1 < path.Segments.Count; i++)
        {
            var (before, after, joint) = (path.Segments[i].Control2!.Value, path.Segments[i + 1].Control1!.Value, path.Segments[i].End);
            if (Math.Abs(before.X + after.X - 2 * joint.X) > 2 * tolerance || Math.Abs(before.Y + after.Y - 2 * joint.Y) > 2 * tolerance)
                return false;
        }
        return true;
    }

    /// <summary>
    /// A path from its controls in 한글's way: two controls make a cubic; with more, each pair makes one, joined halfway
    /// between neighbouring controls; one control is a quadratic curve, none a straight line.
    /// </summary>
    public static HPath FromControls(HPoint start, HPoint end, IReadOnlyList<HPoint> controls)
    {
        if (controls.Count == 0)
            return new HPath(start, [new HPathSegment(end)]);
        if (controls.Count == 1)
        {
            var q = controls[0];
            return new HPath(start, [new HPathSegment(end, Third(start, q), Third(end, q))]);
        }
        var segments = new List<HPathSegment>();
        for (var i = 0; i + 1 < controls.Count && segments.Count < MaxSegments; i += 2)
        {
            var (c1, c2) = (controls[i], controls[i + 1]);
            // An odd last control: the last cubic ends at the end through it.
            var last = i + 3 >= controls.Count;
            var to = last ? end : Middle(c2, controls[i + 2]);
            segments.Add(new HPathSegment(to, c1, c2));
            if (last && i + 2 < controls.Count)
            {
                var q = controls[i + 2];
                segments[^1] = new HPathSegment(Middle(c2, q), c1, c2);
                segments.Add(new HPathSegment(end, Third(segments[^1].End, q), Third(end, q)));
            }
        }
        return new HPath(start, segments);
    }

    /// <summary>All the points of the path (its first contour) in order: the start, then each piece's controls (of a curve) and end.</summary>
    public static IEnumerable<HPoint> Points(HPath path)
    {
        yield return path.Start;
        foreach (var segment in path.Segments)
        {
            if (segment is { Control1: { } c1, Control2: { } c2 })
            {
                yield return c1;
                yield return c2;
            }
            yield return segment.End;
        }
    }

    /// <summary>Pieces a non-zero path is worked out from at most; a longer one keeps its contours as they are.</summary>
    private const int MaxOutlinePieces = 512;

    /// <summary>
    /// The path for a format that fills even-odd: itself, or, when it fills non-zero and that covers more (overlapping parts,
    /// contours in each other turning the same way), the outline of what it fills.
    /// </summary>
    public static HPath EvenOdd(HPath path)
    {
        if (!path.NonZero)
            return path;
        var same = path with { NonZero = false };
        if (path.Contours.Any(c => !c.Closed) || path.Contours.Sum(c => c.Segments.Count) > MaxOutlinePieces)
            return same;
        using var filled = ToSkia(path, p => new SKPoint(p.X, p.Y));
        using var alternate = ToSkia(same, p => new SKPoint(p.X, p.Y));
        using var missing = filled.Op(alternate, SKPathOp.Difference);
        // Slivers along the edges are rounding, not parts the other rule leaves empty.
        if (missing is null || missing.TightBounds is { Width: < 2 } or { Height: < 2 })
            return same;
        using var outline = filled.Simplify();
        return outline is not null && FromSkia(outline, shape: true) is { } simple ? simple : same;
    }

    /// <summary>Contours whose nesting <see cref="OneRing"/> works out; with more, they keep the way they turn.</summary>
    private const int MaxNested = 256;

    /// <summary>
    /// All the contours as one ring of corners that fills what they fill together even-odd, its curves flattened: from the
    /// first contour's start a line to each further contour, around it and back the same way, which encloses nothing. A
    /// contour inside another turns against it, so the ring fills alike by either rule.
    /// </summary>
    public static List<HPoint> OneRing(HPath path)
    {
        var rings = new List<List<HPoint>>();
        foreach (var contour in path.Contours)
        {
            var corners = Flattened(contour);
            if (corners[^1] != corners[0])
                corners.Add(corners[0]);
            rings.Add(corners);
        }
        if (rings.Count is > 1 and <= MaxNested)
        {
            for (var i = 0; i < rings.Count; i++)
            {
                var depth = rings.Where((ring, j) => j != i && Inside(ring, rings[i][0])).Count();
                if (Area(rings[i]) > 0 != (depth % 2 == 0))
                    rings[i].Reverse();
            }
        }
        var result = rings[0];
        var home = result[0];
        foreach (var ring in rings.Skip(1))
        {
            result.AddRange(ring);
            result.Add(home);
        }
        return result;
    }

    /// <summary>Twice the area of a closed ring, negative when it turns the other way.</summary>
    private static double Area(List<HPoint> ring)
    {
        double area = 0;
        for (var i = 0; i + 1 < ring.Count; i++)
            area += (double)ring[i].X * ring[i + 1].Y - (double)ring[i + 1].X * ring[i].Y;
        return area;
    }

    /// <summary>Whether a point lies inside a closed ring (an odd number of its edges to the right of it).</summary>
    private static bool Inside(List<HPoint> ring, HPoint point)
    {
        var inside = false;
        for (var i = 0; i + 1 < ring.Count; i++)
        {
            var (a, b) = (ring[i], ring[i + 1]);
            if (a.Y > point.Y != b.Y > point.Y && point.X < ((double)b.X - a.X) * ((double)point.Y - a.Y) / ((double)b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }

    private static HPoint Middle(HPoint a, HPoint b) => new(Round((a.X + (double)b.X) / 2), Round((a.Y + (double)b.Y) / 2));

    /// <summary>The cubic control of a quadratic curve: two thirds of the way from its end to its control.</summary>
    private static HPoint Third(HPoint end, HPoint control) => new(Round(end.X + (control.X - end.X) * 2 / 3.0), Round(end.Y + (control.Y - end.Y) * 2 / 3.0));

    private static SKPoint Lerp(SKPoint from, SKPoint to, float t) => new(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t);

    internal static int Round(double value) => (int)Math.Round(Math.Clamp(value, -1e9, 1e9));
}
