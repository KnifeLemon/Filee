// Whether a preset shape draws the outlines a shape has, so a writer names the preset (which PowerPoint then lets one
// adjust, connect to and change) only where it looks the same. Both are evaluated at the shape's size; they match when
// they have as many outlines, filled and stroked alike, and the corners and points between them of each lie on the other.

using System.Globalization;
using SkiaSharp;

namespace Filee.Engines.Slides;

internal static class PresetMatch
{
    private const double EmuPerPoint = 12700;

    /// <summary>Lines a curve is compared as.</summary>
    private const int Pieces = 12;

    /// <summary>Points of an outline compared at most; a shape with more keeps its own geometry.</summary>
    private const int MaxPoints = 600;

    /// <summary>The geometry of <paramref name="preset"/> at the size of a shape in points; null for a name Filee doesn't know.</summary>
    public static GeometryResult? Evaluate(SlidePreset preset, float width, float height)
    {
        return PresetShapes.Find(preset.Name) is { } definition ? Evaluate(definition, preset.Adjust, width, height) : null;
    }

    /// <summary>A geometry with these adjust values at a size in points.</summary>
    public static GeometryResult Evaluate(GeometryDefinition definition, IReadOnlyDictionary<string, double>? adjust, float width, float height) =>
        ShapeGeometry.Evaluate(definition, width * EmuPerPoint, height * EmuPerPoint,
            adjust?.ToDictionary(a => a.Key, a => "val " + a.Value.ToString("0", CultureInfo.InvariantCulture), StringComparer.Ordinal), 1 / EmuPerPoint);

    /// <summary>
    /// The geometry of <paramref name="preset"/> when it draws <paramref name="paths"/> in a box of
    /// <paramref name="width"/> × <paramref name="height"/> points; null when it doesn't.
    /// </summary>
    public static GeometryResult? Of(SlidePreset preset, IReadOnlyList<SlidePath> paths, float width, float height)
    {
        if (paths.Count == 0 || !(width > 0 && height > 0) || Evaluate(preset, width, height) is not { } geometry || geometry.Paths.Count != paths.Count)
            return null;
        for (var i = 0; i < paths.Count; i++)
        {
            var (own, other) = (paths[i], geometry.Paths[i]);
            if (own.Fill != other.Fill || own.Stroke != other.Stroke)
                return null;
            if (!Same(own.Path, other.Path, Math.Max(width, height)))
                return null;
        }
        return geometry;
    }

    /// <summary>Whether two outlines of a shape with a longer side <paramref name="side"/> are the same line.</summary>
    internal static bool Same(SKPath own, SKPath other, float side)
    {
        // Half a point, or a hundredth of a large shape's longer side: what a curve and its pieces may be apart.
        var tolerance = Math.Max(0.5f, side * 0.008f);
        return Flatten(own) is { } a && Flatten(other) is { } b && Within(a, b, tolerance) && Within(b, a, tolerance);
    }

    /// <summary>
    /// A path's contours as polylines through its own corners, curves in pieces; null for one that draws nothing, has too
    /// many points to compare or broken numbers.
    /// </summary>
    internal static List<List<SKPoint>>? Flatten(SKPath path)
    {
        var contours = new List<List<SKPoint>>();
        List<SKPoint>? contour = null;
        var total = 0;
        void Add(SKPoint point)
        {
            contour!.Add(point);
            total++;
        }
        using var iterator = path.CreateRawIterator();
        var p = new SKPoint[4];
        SKPathVerb verb;
        while ((verb = iterator.Next(p)) != SKPathVerb.Done)
        {
            if (verb == SKPathVerb.Move)
            {
                contours.Add(contour = []);
                Add(p[0]);
                continue;
            }
            if (contour is null)
                return null;
            var weight = verb == SKPathVerb.Conic ? iterator.ConicWeight() : 1;
            for (var i = 1; verb is SKPathVerb.Quad or SKPathVerb.Conic or SKPathVerb.Cubic && i <= Pieces; i++)
            {
                var t = i / (float)Pieces;
                var u = 1 - t;
                if (verb == SKPathVerb.Cubic)
                {
                    var (c0, c1, c2, c3) = (u * u * u, 3 * u * u * t, 3 * u * t * t, t * t * t);
                    Add(new SKPoint(c0 * p[0].X + c1 * p[1].X + c2 * p[2].X + c3 * p[3].X, c0 * p[0].Y + c1 * p[1].Y + c2 * p[2].Y + c3 * p[3].Y));
                }
                else
                {
                    var (c0, c1, c2) = (u * u, 2 * u * t * weight, t * t);
                    var sum = c0 + c1 + c2;
                    Add(new SKPoint((c0 * p[0].X + c1 * p[1].X + c2 * p[2].X) / sum, (c0 * p[0].Y + c1 * p[1].Y + c2 * p[2].Y) / sum));
                }
            }
            if (verb == SKPathVerb.Line)
                Add(p[1]);
            else if (verb == SKPathVerb.Close)
                Add(contour[0]);
            if (total > MaxPoints)
                return null;
        }
        contours.RemoveAll(c => c.Count < 2);
        return contours.Count == 0 || contours.Any(c => c.Any(q => !float.IsFinite(q.X) || !float.IsFinite(q.Y))) ? null : contours;
    }

    /// <summary>Whether <paramref name="a"/>'s corners and the points between them lie on <paramref name="b"/>'s lines.</summary>
    private static bool Within(List<List<SKPoint>> a, List<List<SKPoint>> b, float tolerance)
    {
        bool Near(SKPoint point) => b.Any(contour => Enumerable.Range(1, contour.Count - 1).Any(i => Distance(point, contour[i - 1], contour[i]) <= tolerance));
        foreach (var contour in a)
        {
            for (var i = 1; i < contour.Count; i++)
            {
                var (from, to) = (contour[i - 1], contour[i]);
                for (var part = 0; part < 4; part++)
                {
                    if (!Near(new SKPoint(from.X + (to.X - from.X) * part / 4, from.Y + (to.Y - from.Y) * part / 4)))
                        return false;
                }
            }
        }
        return true;
    }

    private static float Distance(SKPoint p, SKPoint a, SKPoint b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var square = dx * dx + dy * dy;
        var t = square > 0 ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / square, 0, 1) : 0;
        return SKPoint.Distance(p, new SKPoint(a.X + dx * t, a.Y + dy * t));
    }
}
