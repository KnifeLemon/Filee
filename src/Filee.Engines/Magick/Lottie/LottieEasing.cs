// Evaluates Lottie keyframed values and paths at a frame: cubic Bezier easing, spatial position curves, and
// interpolation of colors, transforms, primitives and shape paths.

using System.Text.RegularExpressions;

namespace Filee.Engines.Magick.Lottie;

internal static partial class LottieEasing
{
    /// <summary>Expressions Bodymovin writes that only echo the property's own keyframed value.</summary>
    [GeneratedRegex(@"^(?:var\s+\$bm_rt\s*;\s*)?\$bm_rt\s*=\s*(?:value|(?:[^;]*\.)?transform\.(?:scale|position|opacity|rotation|anchorPoint))\s*;?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrivialExpression();

    /// <summary>The "Pseudo/MDS Elastic Controller" expression Bodymovin-TG exports for animated stickers (#2224).</summary>
    [GeneratedRegex(@"effect\(['""](?<name>Elastic:[^'""]+)['""]\)\(1\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ElasticExpression();

    /// <summary>True when <paramref name="expression"/> is a recognised, supported Lottie expression.</summary>
    public static bool IsSupported(string expression)
    {
        string trimmed = expression.Trim();
        return TrivialExpression().IsMatch(trimmed)
            || (ElasticExpression().IsMatch(trimmed) && trimmed.Contains("velocityAtTime", StringComparison.Ordinal)
                && trimmed.Contains("Math.sin", StringComparison.Ordinal));
    }

    /// <summary>The effect name an Elastic expression reads its amplitude, frequency and decay from.</summary>
    public static string? ElasticEffectName(string expression) =>
        ElasticExpression().Match(expression).Groups["name"].Value is { Length: > 0 } name ? name : null;

    /// <summary>Refuses any real expression with a clear message; recognised expressions are ignored here.</summary>
    public static void CheckExpressions(IEnumerable<string> expressions, string name)
    {
        foreach (var expression in expressions)
        {
            if (!IsSupported(expression))
                throw new InvalidDataException(
                    $"This .tgs uses a Lottie expression on '{name}', which Filee cannot evaluate.");
        }
    }

    /// <summary>Evaluates a numeric/vector property at <paramref name="frame"/>.</summary>
    public static double[] Evaluate(LottieValue value, double frame, double frameRate = 60)
    {
        var result = EvaluateBase(value, frame);
        if (value.Elastic is { Length: >= 3 } elastic && value.Keyframes is { Count: > 0 } keys)
        {
            double amp = elastic[0] / 200, freq = elastic[1] / 30, decay = elastic[2] / 10;
            int n = 0;
            for (int i = 0; i < keys.Count; i++)
                if (keys[i].Time <= frame)
                    n = i + 1;
            if (n > 0)
            {
                double keyTime = keys[n - 1].Time;
                double t = (frame - keyTime) / frameRate;
                double h = 0.1; // thisComp.frameDuration / 10, in frames
                double scaleVelocity = 5 * frameRate; // 1 / (2 * h / frameRate)
                double wave = amp * Math.Sin(freq * t * 2 * Math.PI) * Math.Exp(-decay * t);
                for (int c = 0; c < Math.Min(2, result.Length); c++)
                {
                    double before = EvalComponent(value, keyTime - h, c);
                    double after = EvalComponent(value, keyTime + h, c);
                    double velocity = (after - before) * scaleVelocity;
                    result[c] += velocity * wave;
                }
            }
        }
        return result;
    }

    private static double EvalComponent(LottieValue value, double frame, int component)
    {
        var v = EvaluateBase(value, frame);
        return v.Length > component ? v[component] : 0;
    }

    private static double[] EvaluateBase(LottieValue value, double frame)
    {
        if (value.Keyframes is not { Count: > 0 } keys)
            return value.Constant;

        if (frame <= keys[0].Time)
            return keys[0].Value;
        if (frame >= keys[^1].Time)
            return keys[^1].Value;

        int i = 0;
        while (i + 1 < keys.Count && keys[i + 1].Time <= frame)
            i++;
        var from = keys[i];
        var to = keys[i + 1];
        double span = to.Time - from.Time;
        if (span <= 0)
            return to.Value;

        double[] start = from.Value.Length > 0 ? from.Value : value.Constant;
        double[] end = from.EndValue is { Length: > 0 } explicitEnd ? explicitEnd : to.Value;
        int count = Math.Max(start.Length, end.Length);
        if (count == 0)
            return [];
        var result = new double[count];
        for (int c = 0; c < count; c++)
        {
            double a = c < start.Length ? start[c] : (start.Length > 0 ? start[^1] : 0);
            double b = c < end.Length ? end[c] : (end.Length > 0 ? end[^1] : 0);
            double t = Ease((frame - from.Time) / span,
                [Channel(from.OutX, c)], [Channel(from.OutY, c)], [Channel(to.InX, c)], [Channel(to.InY, c)]);
            result[c] = a + (b - a) * t;
        }
        return result;
    }

    /// <summary>Solves the cubic Bezier easing curve for normalized time <paramref name="x"/> in [0, 1].</summary>
    private static double Ease(double x, double[]? outX, double[]? outY, double[]? inX, double[]? inY)
    {
        if (x <= 0)
            return 0;
        if (x >= 1)
            return 1;
        double x1 = outX is { Length: > 0 } ? Clamp01(outX[0]) : 0.333;
        double y1 = outY is { Length: > 0 } ? outY[0] : 0;
        double x2 = inX is { Length: > 0 } ? Clamp01(inX[0]) : 0.667;
        double y2 = inY is { Length: > 0 } ? inY[0] : 1;
        if (Math.Abs(x1 - y1) < 1e-6 && Math.Abs(x2 - y2) < 1e-6)
            return x; // linear

        // Newton iterations with a bisection fallback (handles vertical tangents and flat segments).
        double u = x;
        for (int i = 0; i < 8; i++)
        {
            double current = Bezier(u, x1, x2) - x;
            if (Math.Abs(current) < 1e-6)
                return ClampBezier(Bezier(u, y1, y2));
            double slope = BezierDerivative(u, x1, x2);
            if (Math.Abs(slope) < 1e-6)
                break;
            u -= current / slope;
            if (u is < 0 or > 1)
                break;
        }
        double low = 0, high = 1;
        for (int i = 0; i < 24; i++)
        {
            u = (low + high) * 0.5;
            if (Bezier(u, x1, x2) < x)
                low = u;
            else
                high = u;
        }
        return ClampBezier(Bezier((low + high) * 0.5, y1, y2));
    }

    private static double Channel(double[]? values, int index) =>
        values is null || values.Length == 0 ? 0.333 : values[Math.Min(index, values.Length - 1)];

    private static double Clamp01(double value) => Math.Clamp(value, 0, 1);

    private static double ClampBezier(double value) => value is < -0.05 or > 1.05 ? Math.Clamp(value, 0, 1) : value;

    private static double Bezier(double u, double p1, double p2)
    {
        double v = 1 - u;
        return 3 * v * v * u * p1 + 3 * v * u * u * p2 + u * u * u;
    }

    private static double BezierDerivative(double u, double p1, double p2)
    {
        double v = 1 - u;
        return 3 * v * v * p1 + 6 * v * u * (p2 - p1) + 3 * u * u * (1 - p2);
    }

    /// <summary>Evaluates a property at <paramref name="frame"/>, taking the first value or falling back.</summary>
    public static double Number(LottieValue? value, double frame, double fallback = 0)
    {
        if (value is null)
            return fallback;
        var v = Evaluate(value, frame);
        return v.Length > 0 ? v[0] : fallback;
    }

    /// <summary>Evaluates a 2-D property at <paramref name="frame"/> with spatial tangents when present.</summary>
    public static LottiePoint Point(LottieValue? value, double frame, LottiePoint fallback = default, double frameRate = 60)
    {
        if (value?.Keyframes is not { Count: > 0 } keys)
        {
            var constant = Evaluate(value ?? new LottieValue(), frame, frameRate);
            return constant.Length >= 2 ? new LottiePoint(constant[0], constant[1]) : fallback;
        }
        if (value.Elastic is { Length: >= 3 })
        {
            var eased = Evaluate(value, frame, frameRate);
            return eased.Length >= 2 ? new LottiePoint(eased[0], eased[1]) : fallback;
        }
        if (frame <= keys[0].Time)
            return From(keys[0].Value, fallback);
        if (frame >= keys[^1].Time)
            return From(keys[^1].Value, fallback);

        int i = 0;
        while (i + 1 < keys.Count && keys[i + 1].Time <= frame)
            i++;
        var from = keys[i];
        var to = keys[i + 1];
        double span = to.Time - from.Time;
        if (span <= 0)
            return From(to.Value, fallback);

        double u = Ease((frame - from.Time) / span, from.OutX, from.OutY, to.InX, to.InY);
        var p0 = From(from.Value, fallback);
        var p1 = From(from.EndValue is { Length: >= 2 } explicitEnd ? explicitEnd : to.Value, fallback);
        if (from.SpatialOut is { } outTangent && from.SpatialIn is { } inTangent)
        {
            var c1 = p0 + outTangent;
            var c2 = p1 + inTangent;
            double v = 1 - u;
            return new LottiePoint(
                v * v * v * p0.X + 3 * v * v * u * c1.X + 3 * v * u * u * c2.X + u * u * u * p1.X,
                v * v * v * p0.Y + 3 * v * v * u * c1.Y + 3 * v * u * u * c2.Y + u * u * u * p1.Y);
        }
        return new LottiePoint(p0.X + (p1.X - p0.X) * u, p0.Y + (p1.Y - p0.Y) * u);
    }

    private static LottiePoint From(double[] values, LottiePoint fallback) =>
        values.Length >= 2 ? new LottiePoint(values[0], values[1]) : fallback;

    /// <summary>Evaluates a path property, interpolating matching vertices between keyframes.</summary>
    public static LottiePath Evaluate(LottiePathValue value, double frame)
    {
        if (value.Keyframes is not { Count: > 0 } keys)
            return value.Constant;

        if (frame <= keys[0].Time)
            return keys[0].Shape;
        if (frame >= keys[^1].Time)
            return keys[^1].Shape;

        int i = 0;
        while (i + 1 < keys.Count && keys[i + 1].Time <= frame)
            i++;
        var from = keys[i];
        var to = keys[i + 1];
        if (from.Hold || to.Time <= from.Time)
            return from.Shape;
        var end = from.EndShape ?? to.Shape;
        double u = Ease((frame - from.Time) / (to.Time - from.Time), from.OutX, from.OutY, to.InX, to.InY);
        int count = Math.Min(Math.Min(from.Shape.Vertices.Length, end.Vertices.Length), LottieParser.MaxVertices);
        if (count == 0)
            return from.Shape;
        var vertices = new LottiePoint[count];
        var inTangents = new LottiePoint[count];
        var outTangents = new LottiePoint[count];
        for (int v = 0; v < count; v++)
        {
            vertices[v] = Lerp(from.Shape.Vertices[v], end.Vertices[v], u);
            inTangents[v] = Lerp(from.Shape.InTangents[v], end.InTangents[v], u);
            outTangents[v] = Lerp(from.Shape.OutTangents[v], end.OutTangents[v], u);
        }
        return new LottiePath
        {
            Vertices = vertices,
            InTangents = inTangents,
            OutTangents = outTangents,
            Closed = from.Shape.Closed,
        };
    }

    private static LottiePoint Lerp(LottiePoint a, LottiePoint b, double u) =>
        new(a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u);
}
