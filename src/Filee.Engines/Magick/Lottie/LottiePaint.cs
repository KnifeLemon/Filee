// Paint (solid colour or Lottie linear/radial gradient) used by the .tgs software rasterizer.

namespace Filee.Engines.Magick.Lottie;

internal sealed class LottiePaint
{
    public byte Red { get; init; }
    public byte Green { get; init; }
    public byte Blue { get; init; }
    public byte Alpha { get; init; } = 255;

    /// <summary>Gradient stops: sorted (position 0..1, red, green, blue, alpha 0..1).</summary>
    public double[]? Stops { get; init; }
    public int StopCount { get; init; }
    public int GradientType { get; init; }
    public LottiePoint Start { get; init; }
    public LottiePoint End { get; init; }
    public double HighlightLength { get; init; }
    public double HighlightAngle { get; init; }

    public bool IsGradient => Stops is { Length: >= 8 };

    /// <summary>Builds a solid or gradient paint from Lottie shape properties at <paramref name="frame"/>.</summary>
    public static LottiePaint Create(LottieShape shape, double frame, LottieMatrix matrix, double opacity)
    {
        double o = Math.Clamp(LottieEasing.Number(shape.Opacity, frame, 100) * opacity, 0, 100) / 100;
        if (shape.GradientStops is { } stops && shape.Type is "gf" or "gs")
        {
            var raw = LottieEasing.Evaluate(stops, frame);
            var parsed = ParseStops(raw, shape.GradientStopCount);
            var start = matrix.Apply(LottieEasing.Point(shape.GradientStart, frame));
            var end = matrix.Apply(LottieEasing.Point(shape.GradientEnd, frame));
            return new LottiePaint
            {
                Stops = parsed,
                StopCount = shape.GradientStopCount,
                GradientType = shape.GradientType,
                Start = start,
                End = end,
                HighlightLength = shape.GradientHighlightLength ?? -1,
                HighlightAngle = shape.GradientHighlightAngle ?? 0,
                Alpha = (byte)Math.Round(o * 255),
            };
        }
        var color = LottieEasing.Evaluate(shape.Color ?? new LottieValue(), frame);
        byte r = (byte)Math.Round(Math.Clamp(color.Length > 0 ? color[0] : 0, 0, 1) * 255);
        byte g = (byte)Math.Round(Math.Clamp(color.Length > 1 ? color[1] : 0, 0, 1) * 255);
        byte b = (byte)Math.Round(Math.Clamp(color.Length > 2 ? color[2] : 0, 0, 1) * 255);
        double a = color.Length > 3 ? Math.Clamp(color[3], 0, 1) : 1;
        return new LottiePaint
        {
            Red = r,
            Green = g,
            Blue = b,
            Alpha = (byte)Math.Round(o * a * 255),
        };
    }

    /// <summary>Converts Bodymovin's flat gradient array into sorted (position, r, g, b, alpha) tuples in 0..1.</summary>
    private static double[]? ParseStops(double[] raw, int colorCount)
    {
        if (colorCount < 2 || colorCount > 64 || raw.Length < colorCount * 4)
            return null;
        var stops = new List<double[]>();
        for (int i = 0; i < colorCount; i++)
        {
            int at = i * 4;
            if (at + 3 >= raw.Length)
                return null;
            stops.Add([Clamp01(raw[at]), Clamp01(raw[at + 1]), Clamp01(raw[at + 2]), Clamp01(raw[at + 3]), 1]);
        }
        // Opacity stops follow the colour stops: (position, alpha) pairs.
        int opacityStart = colorCount * 4;
        if (raw.Length > opacityStart + 1)
        {
            int count = (raw.Length - opacityStart) / 2;
            var alphas = new List<(double Pos, double Alpha)>();
            for (int i = 0; i < count; i++)
                alphas.Add((Clamp01(raw[opacityStart + i * 2]), Clamp01(raw[opacityStart + i * 2 + 1])));
            alphas.Sort((a, b) => a.Pos.CompareTo(b.Pos));
            foreach (var stop in stops)
                stop[4] *= SampleAlpha(alphas, stop[0]);
        }
        stops.Sort((a, b) => a[0].CompareTo(b[0]));
        var flat = new double[stops.Count * 5];
        for (int i = 0; i < stops.Count; i++)
            Array.Copy(stops[i], 0, flat, i * 5, 5);
        return flat;
    }

    private static double SampleAlpha(List<(double Pos, double Alpha)> stops, double position)
    {
        if (stops.Count == 0)
            return 1;
        if (position <= stops[0].Pos)
            return stops[0].Alpha;
        for (int i = 1; i < stops.Count; i++)
        {
            if (position <= stops[i].Pos)
            {
                double span = stops[i].Pos - stops[i - 1].Pos;
                double u = span <= 0 ? 0 : (position - stops[i - 1].Pos) / span;
                return stops[i - 1].Alpha + (stops[i].Alpha - stops[i - 1].Alpha) * u;
            }
        }
        return stops[^1].Alpha;
    }

    private static double Clamp01(double value) => Math.Clamp(value, 0, 1);

    /// <summary>Samples straight RGBA paint at a canvas pixel; <see cref="LottieCanvas"/> applies the alpha once.</summary>
    public (byte R, byte G, byte B, byte A) Sample(double x, double y, double coverage)
    {
        double opacity = Alpha / 255.0 * coverage;
        if (!IsGradient)
            return (Red, Green, Blue, ToByte(opacity));

        double t = GradientType == 2
            ? RadialPosition(x, y)
            : LinearPosition(x, y);
        var stops = Stops!;
        int count = stops.Length / 5;
        if (t <= stops[0])
            return GradientAt(stops, 0, opacity);
        for (int i = 1; i < count; i++)
        {
            if (t <= stops[i * 5])
            {
                double p0 = stops[(i - 1) * 5], p1 = stops[i * 5];
                double u = p1 <= p0 ? 0 : (t - p0) / (p1 - p0);
                int o0 = (i - 1) * 5, o1 = i * 5;
                double r = stops[o0 + 1] + (stops[o1 + 1] - stops[o0 + 1]) * u;
                double g = stops[o0 + 2] + (stops[o1 + 2] - stops[o0 + 2]) * u;
                double b = stops[o0 + 3] + (stops[o1 + 3] - stops[o0 + 3]) * u;
                double alpha = stops[o0 + 4] + (stops[o1 + 4] - stops[o0 + 4]) * u;
                return GradientAt(r, g, b, alpha, opacity);
            }
        }
        int last = (count - 1) * 5;
        return GradientAt(stops[last + 1], stops[last + 2], stops[last + 3], stops[last + 4], opacity);
    }

    private (byte R, byte G, byte B, byte A) GradientAt(double[] stops, int index, double opacity) =>
        GradientAt(stops[index + 1], stops[index + 2], stops[index + 3], stops[index + 4], opacity);

    private static (byte R, byte G, byte B, byte A) GradientAt(double r, double g, double b, double alpha, double opacity)
    {
        double a = Clamp01(alpha * opacity);
        return (ToByte(Clamp01(r)), ToByte(Clamp01(g)), ToByte(Clamp01(b)), ToByte(a));
    }

    private double LinearPosition(double x, double y)
    {
        double dx = End.X - Start.X, dy = End.Y - Start.Y;
        double len2 = dx * dx + dy * dy;
        return len2 < 1e-9 ? 0 : ((x - Start.X) * dx + (y - Start.Y) * dy) / len2;
    }

    private double RadialPosition(double x, double y)
    {
        double radius = Math.Sqrt((End.X - Start.X) * (End.X - Start.X) + (End.Y - Start.Y) * (End.Y - Start.Y));
        return radius < 1e-6 ? 0 : Math.Sqrt((x - Start.X) * (x - Start.X) + (y - Start.Y) * (y - Start.Y)) / radius;
    }

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
}
