// A freehand stroke of a drawn signature, smoothed into a filled outline: the PDF gets vector curves, not a picture.

namespace Filee.Engines.Pdf.Signing;

/// <summary>One pointer reading. <paramref name="Pressure"/> goes from 0 to 1.</summary>
public readonly record struct InkSample(double X, double Y, double Pressure, double TimeMs);

/// <summary>
/// A freehand stroke. A pen sets the width with its pressure; a mouse has none, so faster
/// movements draw thinner lines, as a real pen would.
/// </summary>
public sealed class InkStroke(bool usesPressure)
{
    private const double MinWidth = 1.6;
    private const double MaxWidth = 4.6;
    private const double MinDistance = 1.5;
    private const double SpeedInfluence = 0.9;
    private const double WidthInertia = 0.7;

    // Smoothing works on points this far apart, and blurs them over a distance that depends on the strength.
    private const double SmoothStep = 2;
    private const double MinBlur = 3;
    private const double MaxBlur = 15;
    private const double TaperLength = 16;
    private const double TaperWidth = 0.45;

    private readonly List<(PointD Point, double Radius)> _points = [];
    private double _lastTime;

    /// <summary>Adds a reading. Readings too close to the last one are ignored.</summary>
    public void Add(InkSample sample)
    {
        var point = new PointD(sample.X, sample.Y);
        if (_points.Count == 0)
        {
            var first = usesPressure ? PressureWidth(sample.Pressure) : (MinWidth + MaxWidth) / 2;
            _points.Add((point, first / 2));
            _lastTime = sample.TimeMs;
            return;
        }

        var (last, lastRadius) = _points[^1];
        var distance = Distance(last, point);
        if (distance < MinDistance) return;

        var elapsed = Math.Max(1, sample.TimeMs - _lastTime);
        var target = usesPressure
            ? PressureWidth(sample.Pressure)
            : Math.Max(MinWidth, MaxWidth / (1 + distance / elapsed * SpeedInfluence));
        var width = lastRadius * 2 * WidthInertia + target * (1 - WidthInertia);
        _points.Add((point, width / 2));
        _lastTime = sample.TimeMs;
    }

    /// <summary>Appends the smoothed outline of the stroke to <paramref name="path"/>.</summary>
    public void AppendTo(SignaturePath path)
    {
        if (_points.Count == 0) return;
        var (previous, previousRadius) = _points[0];
        path.AddCircle(previous, previousRadius);
        foreach (var (point, radius) in Curve().Skip(1))
        {
            path.AddSegment(previous, previousRadius, point, radius);
            path.AddCircle(point, radius);
            (previous, previousRadius) = (point, radius);
        }
    }

    /// <summary>
    /// A copy without the shake of the hand: an even line, with smooth changes of width. Both ends
    /// stay where they were and loops keep their size.
    /// </summary>
    /// <param name="strength">From 0, which only removes small trembles, to 1.</param>
    public InkStroke Smoothed(double strength)
    {
        var result = new InkStroke(usesPressure);
        var points = Resample([.. Curve()]);
        if (points.Count < 3)
        {
            result._points.AddRange(_points);
            return result;
        }

        var length = (points.Count - 1) * SmoothStep;
        // Short strokes, such as the dot of an i, would lose their shape with a wide blur.
        var blur = Math.Min(MinBlur + (MaxBlur - MinBlur) * Math.Clamp(strength, 0, 1), length / 8) / SmoothStep;
        var x = Smooth([.. points.Select(p => p.Point.X)], blur);
        var y = Smooth([.. points.Select(p => p.Point.Y)], blur);
        var radius = Blur([.. points.Select(p => p.Radius)], blur * 2);
        var taper = Math.Min(TaperLength, length / 4);
        for (var i = 0; i < points.Count; i++)
        {
            // Half of the points are enough to draw the curve, which is now smooth.
            if (i % 2 == 1 && i < points.Count - 1) continue;
            var fromEnd = Math.Min(i, points.Count - 1 - i) * SmoothStep;
            // A pen already thins the ends with its pressure.
            var width = usesPressure ? 1 : TaperWidth + (1 - TaperWidth) * Math.Sin(Math.Min(1, fromEnd / taper) * Math.PI / 2);
            result._points.Add((new(x[i], y[i]), radius[i] * width));
        }
        return result;
    }

    // A curve through every point, in short steps.
    private IEnumerable<(PointD Point, double Radius)> Curve()
    {
        if (_points.Count > 0) yield return _points[0];
        for (var i = 0; i < _points.Count - 1; i++)
        {
            var p0 = _points[Math.Max(0, i - 1)].Point;
            var (p1, r1) = _points[i];
            var (p2, r2) = _points[i + 1];
            var p3 = _points[Math.Min(_points.Count - 1, i + 2)].Point;
            var steps = Math.Clamp((int)Math.Ceiling(Distance(p1, p2) / 4), 1, 16);
            for (var s = 1; s <= steps; s++)
            {
                var t = (double)s / steps;
                yield return (new(CatmullRom(p0.X, p1.X, p2.X, p3.X, t), CatmullRom(p0.Y, p1.Y, p2.Y, p3.Y, t)), r1 + (r2 - r1) * t);
            }
        }
    }

    // The same line with its points evenly spaced, so the speed of the hand doesn't matter.
    private static List<(PointD Point, double Radius)> Resample(List<(PointD Point, double Radius)> line)
    {
        List<double> travelled = [0];
        for (var i = 1; i < line.Count; i++) travelled.Add(travelled[^1] + Distance(line[i - 1].Point, line[i].Point));
        var steps = (int)Math.Round(travelled[^1] / SmoothStep);
        if (steps < 2) return [];

        var result = new List<(PointD, double)>(steps + 1);
        var segment = 0;
        for (var i = 0; i <= steps; i++)
        {
            var target = travelled[^1] * i / steps;
            while (segment < line.Count - 2 && travelled[segment + 1] < target) segment++;
            var (a, ra) = line[segment];
            var (b, rb) = line[segment + 1];
            var size = travelled[segment + 1] - travelled[segment];
            var t = size > 0 ? Math.Clamp((target - travelled[segment]) / size, 0, 1) : 0;
            result.Add((new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t), ra + (rb - ra) * t));
        }
        return result;
    }

    // A blur alone shrinks the loops: blurring what it removed and adding it back restores them.
    private static double[] Smooth(double[] values, double sigma)
    {
        var blurred = Blur(values, sigma);
        var removed = Blur([.. values.Zip(blurred, (value, blur) => value - blur)], sigma);
        return [.. blurred.Zip(removed, (blur, rest) => blur + rest)];
    }

    // Gaussian blur. Past each end the line continues turned around it, which keeps the ends still.
    private static double[] Blur(double[] values, double sigma)
    {
        var last = values.Length - 1;
        var reach = Math.Min(last, (int)Math.Ceiling(sigma * 3));
        var result = new double[values.Length];
        for (var i = 0; i <= last; i++)
        {
            double sum = values[i], total = 1;
            for (var d = 1; d <= reach; d++)
            {
                var weight = Math.Exp(-d * d / (2 * sigma * sigma));
                sum += weight * (At(i - d) + At(i + d));
                total += weight * 2;
            }
            result[i] = sum / total;
        }
        return result;

        double At(int i) =>
            i < 0 ? 2 * values[0] - values[-i]
            : i > last ? 2 * values[last] - values[2 * last - i]
            : values[i];
    }

    /// <summary>Joins strokes into one artwork. Returns null when there is nothing drawn.</summary>
    public static VectorSignature? ToArtwork(IEnumerable<InkStroke> strokes, InkColor ink)
    {
        var path = new SignaturePath();
        foreach (var stroke in strokes) stroke.AppendTo(path);
        return VectorSignature.FromPath(path, ink);
    }

    private static double Distance(PointD a, PointD b) =>
        Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    private static double PressureWidth(double pressure) =>
        MinWidth + (MaxWidth - MinWidth) * Math.Clamp(pressure, 0, 1);

    private static double CatmullRom(double a, double b, double c, double d, double t) =>
        0.5 * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t * t * t);
}
