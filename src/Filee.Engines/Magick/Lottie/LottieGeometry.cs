// 2-D affine matrices, Lottie shape primitives (ellipse, rectangle, polygon/star), cubic Bezier flattening and
// trim paths. All geometry is transformed into canvas pixels before rasterization.

namespace Filee.Engines.Magick.Lottie;

/// <summary>An affine 2-D transform: x' = m00*x + m10*y + tx, y' = m01*x + m11*y + ty.</summary>
internal readonly record struct LottieMatrix(double M00, double M01, double M10, double M11, double Tx, double Ty)
{
    public static LottieMatrix Identity => new(1, 0, 0, 1, 0, 0);

    public static LottieMatrix operator *(LottieMatrix a, LottieMatrix b) => new(
        a.M00 * b.M00 + a.M10 * b.M01,
        a.M01 * b.M00 + a.M11 * b.M01,
        a.M00 * b.M10 + a.M10 * b.M11,
        a.M01 * b.M10 + a.M11 * b.M11,
        a.M00 * b.Tx + a.M10 * b.Ty + a.Tx,
        a.M01 * b.Tx + a.M11 * b.Ty + a.Ty);

    public LottiePoint Apply(LottiePoint p) => new(
        M00 * p.X + M10 * p.Y + Tx,
        M01 * p.X + M11 * p.Y + Ty);

    public static LottieMatrix Translate(LottiePoint p) => new(1, 0, 0, 1, p.X, p.Y);

    public static LottieMatrix Scale(double x, double y) => new(x, 0, 0, y, 0, 0);

    public static LottieMatrix Rotate(double degrees)
    {
        double radians = degrees * Math.PI / 180;
        double c = Math.Cos(radians), s = Math.Sin(radians);
        return new LottieMatrix(c, s, -s, c, 0, 0);
    }

    /// <summary>The layer/group transform: translate(position) * rotate * scale * translate(-anchor).</summary>
    public static LottieMatrix FromTransform(LottieTransform transform, double frame, double frameRate = 60)
    {
        var anchor = LottieEasing.Point(transform.Anchor, frame, default, frameRate);
        var position = LottieEasing.Point(transform.Position, frame, default, frameRate);
        var scale = LottieEasing.Evaluate(transform.Scale, frame, frameRate);
        double sx = scale.Length > 0 ? scale[0] / 100 : 1;
        double sy = scale.Length > 1 ? scale[1] / 100 : (scale.Length > 0 ? scale[0] / 100 : 1);
        double rotation = LottieEasing.Number(transform.Rotation, frame);
        return Translate(position) * Rotate(rotation) * Scale(sx, sy) * Translate(new LottiePoint(-anchor.X, -anchor.Y));
    }

    /// <summary>Largest axis scale of the matrix, for choosing a flattening tolerance.</summary>
    public double MaxScale => Math.Max(Math.Sqrt(M00 * M00 + M01 * M01), Math.Sqrt(M10 * M10 + M11 * M11));
}

/// <summary>A flattened polyline in canvas coordinates, with its winding and closure.</summary>
internal sealed class LottieContour
{
    public List<LottiePoint> Points { get; init; } = [];
    public bool Closed { get; init; }
}

internal static class LottieGeometry
{
    private const double Kappa = 0.5522847498307936;
    private const double Flatness = 0.28;

    public static LottiePath Ellipse(LottiePoint center, LottiePoint size)
    {
        double rx = Math.Abs(size.X) * 0.5, ry = Math.Abs(size.Y) * 0.5;
        var v = new[]
        {
            new LottiePoint(center.X, center.Y - ry),
            new LottiePoint(center.X + rx, center.Y),
            new LottiePoint(center.X, center.Y + ry),
            new LottiePoint(center.X - rx, center.Y),
        };
        var i = new[]
        {
            new LottiePoint(-rx * Kappa, 0),
            new LottiePoint(0, -ry * Kappa),
            new LottiePoint(rx * Kappa, 0),
            new LottiePoint(0, ry * Kappa),
        };
        var o = new[]
        {
            new LottiePoint(rx * Kappa, 0),
            new LottiePoint(0, ry * Kappa),
            new LottiePoint(-rx * Kappa, 0),
            new LottiePoint(0, -ry * Kappa),
        };
        return new LottiePath { Vertices = v, InTangents = i, OutTangents = o, Closed = true };
    }

    public static LottiePath Rectangle(LottiePoint center, LottiePoint size, double radius)
    {
        double hw = Math.Abs(size.X) * 0.5, hh = Math.Abs(size.Y) * 0.5;
        double r = Math.Clamp(radius, 0, Math.Min(hw, hh));
        if (r < 0.01)
            return new LottiePath
            {
                Vertices =
                [
                    new(center.X - hw, center.Y - hh), new(center.X + hw, center.Y - hh),
                    new(center.X + hw, center.Y + hh), new(center.X - hw, center.Y + hh),
                ],
                InTangents = [new(0, 0), new(0, 0), new(0, 0), new(0, 0)],
                OutTangents = [new(0, 0), new(0, 0), new(0, 0), new(0, 0)],
                Closed = true,
            };
        double k = r * Kappa;
        var v = new[]
        {
            new LottiePoint(center.X - hw + r, center.Y - hh),
            new LottiePoint(center.X + hw - r, center.Y - hh),
            new LottiePoint(center.X + hw, center.Y - hh + r),
            new LottiePoint(center.X + hw, center.Y + hh - r),
            new LottiePoint(center.X + hw - r, center.Y + hh),
            new LottiePoint(center.X - hw + r, center.Y + hh),
            new LottiePoint(center.X - hw, center.Y + hh - r),
            new LottiePoint(center.X - hw, center.Y - hh + r),
        };
        var zero = new LottiePoint(0, 0);
        var i = new[] { new LottiePoint(-k, 0), zero, zero, new LottiePoint(0, -k), new LottiePoint(k, 0), zero, zero, new LottiePoint(0, k) };
        var o = new[] { zero, new LottiePoint(k, 0), new LottiePoint(0, k), zero, zero, new LottiePoint(-k, 0), new LottiePoint(0, -k), zero };
        return new LottiePath { Vertices = v, InTangents = i, OutTangents = o, Closed = true };
    }

    public static LottiePath Polystar(LottiePoint center, int points, double outerRadius, double innerRadius,
        double outerRound, double innerRound, double rotation, bool star)
    {
        points = Math.Clamp(points, 2, 64);
        outerRadius = Math.Max(0, outerRadius);
        innerRadius = Math.Max(0, innerRadius);
        int count = star ? points * 2 : points;
        var vertices = new LottiePoint[count];
        var zero = new LottiePoint(0, 0);
        for (int n = 0; n < count; n++)
        {
            double angle = (rotation + n * 360.0 / count) * Math.PI / 180 - Math.PI / 2;
            double r = star && n % 2 == 1 ? innerRadius : outerRadius;
            vertices[n] = new LottiePoint(center.X + Math.Cos(angle) * r, center.Y + Math.Sin(angle) * r);
        }
        return new LottiePath
        {
            Vertices = vertices,
            InTangents = Enumerable.Repeat(zero, count).ToArray(),
            OutTangents = Enumerable.Repeat(zero, count).ToArray(),
            Closed = true,
        };
    }

    /// <summary>Transforms a Lottie cubic polybezier into flattened contours in canvas coordinates.</summary>
    public static List<LottieContour> Flatten(LottiePath path, LottieMatrix matrix, double tolerance = Flatness)
    {
        int count = path.Vertices.Length;
        if (count == 0)
            return [];
        var contours = new List<LottieContour>();
        var current = new List<LottiePoint> { matrix.Apply(path.Vertices[0]) };
        int segments = path.Closed ? count : count - 1;
        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % count;
            var p0 = path.Vertices[i];
            var c1 = p0 + path.OutTangents[i];
            var c2 = path.Vertices[next] + path.InTangents[next];
            var p3 = path.Vertices[next];
            var a = matrix.Apply(p0);
            var b = matrix.Apply(c1);
            var c = matrix.Apply(c2);
            var d = matrix.Apply(p3);
            AddCubic(current, a, b, c, d, tolerance);
        }
        if (current.Count > 1)
            contours.Add(new LottieContour { Points = current, Closed = path.Closed });
        return contours;
    }

    private static void AddCubic(List<LottiePoint> output, LottiePoint a, LottiePoint b, LottiePoint c, LottiePoint d,
        double tolerance)
    {
        // Flatness test: distance of both control points from the chord a..d.
        double dx = d.X - a.X, dy = d.Y - a.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        double flat;
        if (length < 1e-6)
        {
            flat = Math.Max(Dist(b, a), Dist(c, a));
        }
        else
        {
            flat = Math.Max(LineDistance(b, a, d, length), LineDistance(c, a, d, length));
        }
        if (flat <= tolerance || output.Count > 16_384)
        {
            output.Add(d);
            return;
        }
        var ab = Mid(a, b);
        var bc = Mid(b, c);
        var cd = Mid(c, d);
        var abc = Mid(ab, bc);
        var bcd = Mid(bc, cd);
        var mid = Mid(abc, bcd);
        AddCubic(output, a, ab, abc, mid, tolerance);
        AddCubic(output, mid, bcd, cd, d, tolerance);
    }

    private static LottiePoint Mid(LottiePoint a, LottiePoint b) => new((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);

    private static double Dist(LottiePoint a, LottiePoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double LineDistance(LottiePoint p, LottiePoint a, LottiePoint b, double length) =>
        Math.Abs((b.X - a.X) * (a.Y - p.Y) - (a.X - p.X) * (b.Y - a.Y)) / length;

    /// <summary>Applies a Lottie Trim Paths modifier to flattened contours, as a list of visible sub-contours.</summary>
    public static List<LottieContour> Trim(List<LottieContour> contours, double startPercent, double endPercent,
        double offsetDegrees, bool sequential)
    {
        double start = Math.Clamp(startPercent, 0, 100) / 100;
        double end = Math.Clamp(endPercent, 0, 100) / 100;
        if (end < start)
            (start, end) = (end, start);
        if (end - start < 1e-6)
            return [];
        if (start <= 0 && end >= 1 && Math.Abs(offsetDegrees % 360) < 1e-6)
            return contours;

        var result = new List<LottieContour>();
        if (sequential)
        {
            double total = contours.Sum(Length);
            if (total <= 0)
                return result;
            double from = total * start + total * (offsetDegrees / 360);
            double to = from + total * (end - start);
            double at = 0;
            foreach (var contour in contours)
            {
                double len = Length(contour);
                AddSlice(result, contour, from - at, to - at);
                at += len;
            }
        }
        else
        {
            foreach (var contour in contours)
            {
                double len = Length(contour);
                if (len <= 0)
                    continue;
                double from = len * start + len * (offsetDegrees / 360);
                double to = from + len * (end - start);
                AddSlice(result, contour, from, to);
            }
        }
        return result;
    }

    private static double Length(LottieContour contour)
    {
        double sum = 0;
        for (int i = 0; i + 1 < contour.Points.Count; i++)
            sum += Dist(contour.Points[i], contour.Points[i + 1]);
        if (contour.Closed && contour.Points.Count > 1)
            sum += Dist(contour.Points[^1], contour.Points[0]);
        return sum;
    }

    private static void AddSlice(List<LottieContour> result, LottieContour contour, double from, double to)
    {
        double len = Length(contour);
        if (len <= 0 || to <= 0 || from >= len)
            return;
        from = Math.Max(0, from);
        to = Math.Min(len, to);
        var points = new List<LottiePoint>();
        double at = 0;
        int segments = contour.Points.Count - 1 + (contour.Closed ? 1 : 0);
        for (int i = 0; i < segments; i++)
        {
            var a = contour.Points[i];
            var b = contour.Points[(i + 1) % contour.Points.Count];
            double seg = Dist(a, b);
            if (seg <= 1e-9)
                continue;
            double segFrom = Math.Max(from, at);
            double segTo = Math.Min(to, at + seg);
            if (segTo > segFrom)
            {
                double u0 = (segFrom - at) / seg;
                double u1 = (segTo - at) / seg;
                var p0 = new LottiePoint(a.X + (b.X - a.X) * u0, a.Y + (b.Y - a.Y) * u0);
                var p1 = new LottiePoint(a.X + (b.X - a.X) * u1, a.Y + (b.Y - a.Y) * u1);
                if (points.Count == 0)
                    points.Add(p0);
                points.Add(p1);
            }
            at += seg;
        }
        if (points.Count > 1)
            result.Add(new LottieContour { Points = points, Closed = false });
    }
}
