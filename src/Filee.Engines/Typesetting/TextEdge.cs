// The lines text art is bent between or stands on, and the lines of the text itself, for slides
// (Slides/SlideRenderer.Letters) and documents (TextArtBend) alike.

using SkiaSharp;

namespace Filee.Engines.Typesetting;

/// <summary>
/// A line of a text about to be bent: where its items end on the layer, how it is aligned (0 left, 1 right), its left end,
/// width and baseline there.
/// </summary>
internal readonly record struct TextRow(int End, float Share, float Left, float Width, float Baseline)
{
    /// <summary>
    /// The items for each of <paramref name="bands"/> bands one below the other: the lines are dealt out to them, the first
    /// ones getting one more. Bands without a line are left out.
    /// </summary>
    public static IEnumerable<(int Band, int Start, int End)> Deal(IReadOnlyList<TextRow> rows, int bands)
    {
        var start = 0;
        for (int band = 0, line = 0; band < bands && line < rows.Count; band++)
        {
            line += rows.Count / bands + (band < rows.Count % bands ? 1 : 0);
            yield return (band, start, rows[line - 1].End);
            start = rows[line - 1].End;
        }
    }
}

/// <summary>A line cut into short straight pieces, measured by its length.</summary>
internal sealed class TextEdge
{
    /// <summary>Straight pieces a line is measured as.</summary>
    private const int Pieces = 1024;

    private readonly SKPoint[] _points;
    private readonly double[] _lengths;

    private TextEdge(SKPoint[] points)
    {
        _points = points;
        _lengths = new double[points.Length];
        for (var i = 1; i < points.Length; i++)
            _lengths[i] = _lengths[i - 1] + SKPoint.Distance(points[i - 1], points[i]);
    }

    public float Length => (float)_lengths[^1];

    /// <summary>A path's first contour; null for one without numbers a canvas can take.</summary>
    public static TextEdge? Of(SKPath path)
    {
        using var measure = new SKPathMeasure(path, false, 4);
        var length = measure.Length;
        if (!float.IsFinite(length) || path.PointCount == 0)
            return null;
        var points = new SKPoint[Pieces + 1];
        for (var i = 0; i < points.Length; i++)
            points[i] = length > 0 ? measure.GetPosition(length * i / Pieces) : path.Points[0];
        return points.All(p => float.IsFinite(p.X) && float.IsFinite(p.Y)) ? new TextEdge(points) : null;
    }

    /// <summary>The point at a share of the length; past the ends straight on.</summary>
    public SKPoint At(double share)
    {
        var (from, part) = Find(share * _lengths[^1]);
        var (a, b) = (_points[from], _points[from + 1]);
        return new SKPoint((float)(a.X + (b.X - a.X) * part), (float)(a.Y + (b.Y - a.Y) * part));
    }

    /// <summary>The point so far along, and the direction there.</summary>
    public (SKPoint Point, SKPoint Along) On(double length)
    {
        var (from, part) = Find(length);
        var (a, b) = (_points[from], _points[from + 1]);
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var piece = MathF.Sqrt(dx * dx + dy * dy);
        var along = piece > 0 ? new SKPoint(dx / piece, dy / piece) : new SKPoint(1, 0);
        return (new SKPoint((float)(a.X + dx * part), (float)(a.Y + dy * part)), along);
    }

    /// <summary>The piece a length falls in, and where in it.</summary>
    private (int From, double Part) Find(double length)
    {
        if (!double.IsFinite(length))
            length = 0;
        var at = Array.BinarySearch(_lengths, length);
        at = Math.Clamp(at < 0 ? ~at - 1 : at, 0, _lengths.Length - 2);
        var piece = _lengths[at + 1] - _lengths[at];
        return (at, piece > 0 ? (length - _lengths[at]) / piece : 0);
    }

    /// <summary>
    /// What stands on a line of text at <paramref name="x"/> put on this one, <paramref name="length"/> along it, turned
    /// with it and stretched by <paramref name="across"/> along it and <paramref name="up"/> away from it.
    /// </summary>
    public SKMatrix Stand(float x, float baseline, double length, float across, float up)
    {
        var (point, along) = On(length);
        return SKMatrix.CreateTranslation(point.X, point.Y)
            .PreConcat(new SKMatrix(along.X * across, -along.Y * up, 0, along.Y * across, along.X * up, 0, 0, 0, 1))
            .PreConcat(SKMatrix.CreateTranslation(-x, -baseline));
    }

    /// <summary>
    /// The room between two edges: a point goes to the line between the points at its share across of each edge's length,
    /// at its share down.
    /// </summary>
    public static Func<double, double, SKPoint> Between(TextEdge top, TextEdge bottom) => (u, v) =>
    {
        var (a, b) = (top.At(u), bottom.At(u));
        return new SKPoint((float)(a.X + (b.X - a.X) * v), (float)(a.Y + (b.Y - a.Y) * v));
    };

    /// <summary>How far down a line that runs from left to right is at <paramref name="x"/>; past its ends straight on.</summary>
    public double Down(double x) => Beyond(x, p => p.X, p => p.Y);

    /// <summary>How far right a line that runs from top to bottom is at <paramref name="y"/>; past its ends straight on.</summary>
    public double Right(double y) => Beyond(y, p => p.Y, p => p.X);

    private double Beyond(double at, Func<SKPoint, float> along, Func<SKPoint, float> away)
    {
        var (low, high) = (0, _points.Length - 2);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (along(_points[middle]) <= at)
                low = middle;
            else
                high = middle - 1;
        }
        var (a, b) = (_points[low], _points[low + 1]);
        var piece = along(b) - along(a);
        return piece > 0 ? away(a) + (away(b) - away(a)) * (at - along(a)) / piece : away(a);
    }

    /// <summary>The line <paramref name="down"/> points beside it, on the side a text on it has its next line.</summary>
    public TextEdge Beside(float down)
    {
        if (down == 0 || !float.IsFinite(down))
            return this;
        var points = new SKPoint[_points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            var (a, b) = (_points[Math.Max(0, i - 1)], _points[Math.Min(points.Length - 1, i + 1)]);
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            var length = MathF.Sqrt(dx * dx + dy * dy);
            points[i] = length > 0 ? new SKPoint(_points[i].X - dy / length * down, _points[i].Y + dx / length * down) : _points[i];
        }
        return new TextEdge(points);
    }
}
