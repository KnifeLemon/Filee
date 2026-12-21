// Embroidery designs (DST, JEF, PES) drawn as SVG on white: glossy gradient thread stitches for small and medium
// designs, plain lines above GradientStitchLimit (and for CAD) so large designs stay fast and light, and golden
// sequin discs.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Vector;

internal static class EmbroiderySvg
{
    /// <summary>Colours for threads whose format names none (DST has no colours at all), in turn.</summary>
    private static readonly string[] Palette =
        ["#1D3557", "#E63946", "#2A9D8F", "#F4A261", "#6A4C93", "#264653", "#E9C46A", "#8D99AE"];

    // Gradient renderer geometry in 0.1 mm units, matching Embrocad's Gradient mode.
    private const int ThreadDiameter = 4;
    private const int SequinDiameter = 40;
    private const string SequinGold = "#eab308";

    // Light shading factors for the five-stop thread gradient (edge, shoulder, highlight centre).
    private const double GlowEdge = 0.65, GlowShoulder = 1.3, GlowHighlight = 2.0;

    // Smallest padding around the design in 0.1 mm units: 3 mm, which keeps a sequin disc (radius 20) clear.
    private const int Margin = 30;

    // Above this stitch count, fall back to plain polylines so large designs stay fast and small in PDF/SVG.
    internal const int GradientStitchLimit = 5000;

    /// <summary>What a shaded sequin counts as towards <see cref="GradientStitchLimit"/>: it takes about as much room in a PDF as this many stitches.</summary>
    internal const int SequinWeight = 8;

    /// <summary>The colour of thread <paramref name="thread"/> when the design names none.</summary>
    public static string Fallback(int thread) => Palette[thread % Palette.Length];

    /// <summary>
    /// <paramref name="threads"/> (runs of (x, y) in 0.1 mm, Y up) as SVG on white with 3 mm around the design,
    /// thread <c>t</c> in <paramref name="colorOf"/>(t) shaded with the gradient renderer up to
    /// <see cref="GradientStitchLimit"/> stitches (sequins counted in) and as plain lines beyond it, or always with
    /// <paramref name="plain"/>; <paramref name="sequins"/> are drawn as golden discs under the threads, flat ones
    /// where the threads are plain. <paramref name="format"/> names the format in the error for a design without
    /// stitches.
    /// </summary>
    public static string Write(
        List<List<List<(int X, int Y)>>> threads,
        Func<int, string> colorOf,
        string format,
        IReadOnlyList<(int X, int Y)>? sequins = null,
        bool plain = false)
    {
        var points = threads.SelectMany(t => t).SelectMany(r => r).ToList();
        if (sequins is { Count: > 0 })
            points.AddRange(sequins);
        if (points.Count == 0)
            throw new InvalidDataException($"The {format} file has no stitches.");
        int minX = points.Min(p => p.X) - Margin, maxX = points.Max(p => p.X) + Margin;
        int minY = points.Min(p => p.Y) - Margin, maxY = points.Max(p => p.Y) + Margin;
        int width = maxX - minX, height = maxY - minY;
        string Mm(int tenths) => (tenths / 10.0).ToString("0.#", CultureInfo.InvariantCulture);

        var stitchCount = threads.Sum(t => t.Sum(r => Math.Max(0, r.Count - 1)));
        var hasSequins = sequins is { Count: > 0 };
        var useGradient = !plain && stitchCount + (long)SequinWeight * (sequins?.Count ?? 0) <= GradientStitchLimit;

        var svg = new StringBuilder();
        svg.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{Mm(width)}mm\" height=\"{Mm(height)}mm\" viewBox=\"0 0 {width} {height}\">");
        if (useGradient)
        {
            svg.Append("<defs>");
            for (var t = 0; t < threads.Count; t++)
            {
                if (threads[t].Count > 0)
                    AppendThreadGradient(svg, t, colorOf(t));
            }
            if (hasSequins)
                AppendSequinDefs(svg);
            svg.Append("</defs>");
        }
        svg.Append($"<rect width=\"{width}\" height=\"{height}\" fill=\"#FFFFFF\"/>");
        if (hasSequins)
        {
            // Sequins go under the thread groups so tack-down stitches stay visible on top.
            if (!useGradient)
                svg.Append($"<g fill=\"{SequinGold}\" stroke=\"{Shift(SequinGold, 0.6)}\" stroke-width=\"1\">");
            foreach (var sequin in sequins!)
            {
                if (useGradient)
                    AppendSequin(svg, sequin.X - minX, maxY - sequin.Y);
                else
                    svg.Append($"<circle cx=\"{sequin.X - minX}\" cy=\"{maxY - sequin.Y}\" r=\"{SequinDiameter / 2}\"/>");
            }
            if (!useGradient)
                svg.Append("</g>");
        }
        for (var t = 0; t < threads.Count; t++)
        {
            if (threads[t].Count == 0)
                continue;
            if (useGradient)
            {
                svg.Append($"<g fill=\"url(#g{t})\">");
                foreach (var run in threads[t])
                {
                    for (var i = 1; i < run.Count; i++)
                        AppendStitch(svg, run[i - 1], run[i], minX, maxY);
                }
                svg.Append("</g>");
            }
            else
            {
                svg.Append($"<g fill=\"none\" stroke=\"{colorOf(t)}\" stroke-width=\"{ThreadDiameter}\" stroke-linecap=\"round\" stroke-linejoin=\"round\">");
                foreach (var run in threads[t])
                    svg.Append("<polyline points=\"").AppendJoin(' ', run.Select(p => $"{p.X - minX},{maxY - p.Y}")).Append("\"/>");
                svg.Append("</g>");
            }
        }
        return svg.Append("</svg>").ToString();
    }

    /// <summary>A five-stop lengthwise thread gradient for thread <paramref name="thread"/>.</summary>
    private static void AppendThreadGradient(StringBuilder svg, int thread, string hex)
    {
        string[] stops =
        [
            Shift(hex, GlowEdge),
            Shift(hex, GlowShoulder),
            Shift(hex, GlowHighlight),
            Shift(hex, GlowShoulder),
            Shift(hex, GlowEdge),
        ];
        string[] offsets = ["0%", "25%", "50%", "75%", "100%"];
        svg.Append($"<linearGradient id=\"g{thread}\" x1=\"0%\" y1=\"0%\" x2=\"100%\" y2=\"0%\">");
        for (var i = 0; i < stops.Length; i++)
            svg.Append($"<stop offset=\"{offsets[i]}\" stop-color=\"{stops[i]}\"/>");
        svg.Append("</linearGradient>");
    }

    /// <summary>Radial fill, shimmer and rim gradients shared by every sequin.</summary>
    private static void AppendSequinDefs(StringBuilder svg)
    {
        svg.Append(
            "<radialGradient id=\"sq\" gradientUnits=\"objectBoundingBox\" cx=\"0.3\" cy=\"0.2\" r=\"0.65\">" +
            $"<stop offset=\"0\" stop-color=\"{Shift(SequinGold, 2.0)}\"/>" +
            $"<stop offset=\"0.45\" stop-color=\"{Shift(SequinGold, 1.35)}\"/>" +
            $"<stop offset=\"1\" stop-color=\"{Shift(SequinGold, 0.9)}\"/>" +
            "</radialGradient>" +
            "<linearGradient id=\"sqShim\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"1\">" +
            "<stop offset=\"0\" stop-color=\"#fff\" stop-opacity=\"0.55\"/>" +
            "<stop offset=\"0.26\" stop-color=\"#fff\" stop-opacity=\"0.08\"/>" +
            "<stop offset=\"0.5\" stop-color=\"#000\" stop-opacity=\"0.22\"/>" +
            "<stop offset=\"0.74\" stop-color=\"#fff\" stop-opacity=\"0.1\"/>" +
            "<stop offset=\"1\" stop-color=\"#fff\" stop-opacity=\"0.42\"/>" +
            "</linearGradient>" +
            "<linearGradient id=\"sqRim\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"1\">" +
            "<stop offset=\"0\" stop-color=\"#fff\" stop-opacity=\"0.75\"/>" +
            "<stop offset=\"0.5\" stop-color=\"#fff\" stop-opacity=\"0.1\"/>" +
            "<stop offset=\"1\" stop-color=\"#000\" stop-opacity=\"0.55\"/>"
            + "</linearGradient>");
    }

    /// <summary>One golden sequin disc with shimmer, rim highlight and centre hole.</summary>
    private static void AppendSequin(StringBuilder svg, int x, int y)
    {
        var r = SequinDiameter / 2.0;
        var hole = Shift(SequinGold, 0.4);
        svg.Append($"<g transform=\"translate({N(x)} {N(y)})\">");
        svg.Append($"<circle r=\"{N(r - 0.5)}\" fill=\"url(#sq)\" stroke=\"#fff\" stroke-width=\"1\"/>");
        svg.Append($"<circle r=\"{N(r * 0.885)}\" fill=\"url(#sqShim)\" opacity=\"0.75\"/>");
        svg.Append($"<circle r=\"{N(r * 0.87)}\" fill=\"none\" stroke=\"url(#sqRim)\" stroke-width=\"0.6\"/>");
        svg.Append($"<circle r=\"{N(r * 0.9)}\" fill=\"none\" stroke=\"#fff\" stroke-opacity=\"0.96\" stroke-width=\"0.8\"/>");
        svg.Append($"<circle r=\"{N(r * 0.3)}\" fill=\"{hole}\"/>");
        svg.Append("</g>");
    }

    /// <summary>One square-ended stitch as a rotated rectangle, shaded by its thread gradient.</summary>
    private static void AppendStitch(StringBuilder svg, (int X, int Y) from, (int X, int Y) to, int minX, int maxY)
    {
        double x1 = from.X - minX, y1 = maxY - from.Y;
        double x2 = to.X - minX, y2 = maxY - to.Y;
        double dx = x2 - x1, dy = y2 - y1;
        var lenSq = dx * dx + dy * dy;
        if (lenSq <= 0)
            return;
        var len = Math.Sqrt(lenSq);
        var total = len + ThreadDiameter;
        var cos = dx / len;
        var sin = dy / len;
        var cx = (x1 + x2) / 2;
        var cy = (y1 + y2) / 2;
        svg.Append($"<rect x=\"{N(-total / 2)}\" y=\"{N(-ThreadDiameter / 2.0)}\" width=\"{N(total)}\" height=\"{ThreadDiameter}\" transform=\"matrix({R(cos)} {R(sin)} {R(-sin)} {R(cos)} {N(cx)} {N(cy)})\"/>");
    }

    /// <summary>Lightens (factor above 1) or darkens a #RRGGBB colour, clamped to 0–255.</summary>
    private static string Shift(string hex, double factor)
    {
        var (r, g, b) = EmbroideryColors.Rgb(hex);
        int Channel(int value) => Math.Clamp((int)(value * factor + 0.5), 0, 255);
        return $"#{Channel(r):x2}{Channel(g):x2}{Channel(b):x2}";
    }

    /// <summary>Compact SVG number at one decimal place, without a trailing .0 or negative zero.</summary>
    private static string N(double value)
    {
        var text = Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    /// <summary>Rotation matrix component at four decimal places so stitch angles hit the needle holes.</summary>
    private static string R(double value)
    {
        var text = Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }
}
