// Embroidery designs (DST, JEF, PES) drawn as SVG with the gradient renderer: glossy thread stitches, golden sequins
// and a subtle file-name stamp, on a transparent background.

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
    private const int MinMargin = 30;

    // The file-name stamp stays short and faint, as Embrocad stamps its captures.
    private const int StampMaxChars = 24;
    private const string StampColor = "#64748b";
    private const double StampOpacity = 0.45;

    // The stamp takes this share of the design's shorter side, kept between 1 mm and 6 mm: a stamp in
    // tenths of a millimetre that shrank proportionally would vanish on a big design and swamp a tiny one.
    private const double StampShare = 0.03;
    private const double StampMinSize = 10, StampMaxSize = 60;

    /// <summary>The colour of thread <paramref name="thread"/> when the design names none.</summary>
    public static string Fallback(int thread) => Palette[thread % Palette.Length];

    /// <summary>
    /// True for targets that can stay transparent (SVG, SVGZ and PNG): the stamp belongs there. On an opaque
    /// image it is baked in at the design's scale and can end up tiny or huge, so it is left off.
    /// </summary>
    public static bool Stamps(string targetFormat) => targetFormat is "svg" or "svgz" or "png";

    /// <summary>
    /// <paramref name="threads"/> (runs of (x, y) in 0.1 mm, Y up) as SVG with at least 3 mm around the design and
    /// no background, thread <c>t</c> in <paramref name="colorOf"/>(t) shaded with the gradient renderer;
    /// <paramref name="sequins"/> are drawn as golden discs under the threads, and <paramref name="name"/> is stamped
    /// faintly at the bottom right. <paramref name="format"/> names the format in the error for a design without
    /// stitches.
    /// </summary>
    public static string Write(
        List<List<List<(int X, int Y)>>> threads,
        Func<int, string> colorOf,
        string format,
        IReadOnlyList<(int X, int Y)>? sequins = null,
        string? name = null)
    {
        var points = threads.SelectMany(t => t).SelectMany(r => r).ToList();
        if (sequins is { Count: > 0 })
            points.AddRange(sequins);
        if (points.Count == 0)
            throw new InvalidDataException($"The {format} file has no stitches.");
        int left = points.Min(p => p.X), right = points.Max(p => p.X);
        int bottom = points.Min(p => p.Y), top = points.Max(p => p.Y);
        var fontSize = StampSizeFor(right - left, top - bottom);
        var margin = MarginFor(fontSize);
        int minX = left - margin, maxX = right + margin;
        int minY = bottom - margin, maxY = top + margin;
        int width = maxX - minX, height = maxY - minY;
        string Mm(int tenths) => (tenths / 10.0).ToString("0.#", CultureInfo.InvariantCulture);

        var svg = new StringBuilder();
        svg.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{Mm(width)}mm\" height=\"{Mm(height)}mm\" viewBox=\"0 0 {width} {height}\">");
        svg.Append("<defs>");
        for (var t = 0; t < threads.Count; t++)
        {
            if (threads[t].Count > 0)
                AppendThreadGradient(svg, t, colorOf(t));
        }
        if (sequins is { Count: > 0 })
            AppendSequinDefs(svg);
        svg.Append("</defs>");
        if (sequins is { Count: > 0 })
        {
            // Sequins go under the thread groups so tack-down stitches stay visible on top.
            foreach (var sequin in sequins)
                AppendSequin(svg, sequin.X - minX, maxY - sequin.Y);
        }
        for (var t = 0; t < threads.Count; t++)
        {
            if (threads[t].Count == 0)
                continue;
            svg.Append($"<g fill=\"url(#g{t})\">");
            foreach (var run in threads[t])
            {
                for (var i = 1; i < run.Count; i++)
                    AppendStitch(svg, run[i - 1], run[i], minX, maxY);
            }
            svg.Append("</g>");
        }
        if (name is not null)
            AppendStamp(svg, width, height, margin, fontSize, name);
        return svg.Append("</svg>").ToString();
    }

    /// <summary>
    /// The stamp's text size for a design of <paramref name="width"/> by <paramref name="height"/> tenths of a
    /// millimetre: <see cref="StampShare"/> of its shorter side, held between <see cref="StampMinSize"/> and
    /// <see cref="StampMaxSize"/> so it stays readable and never dominates.
    /// </summary>
    private static double StampSizeFor(int width, int height) =>
        Math.Clamp(Math.Min(width, height) * StampShare, StampMinSize, StampMaxSize);

    /// <summary>
    /// The padding for a stamp of <paramref name="fontSize"/>: at least <see cref="MinMargin"/>, and enough for
    /// the stamp's height plus half of it again below the design.
    /// </summary>
    private static int MarginFor(double fontSize) =>
        Math.Max(MinMargin, (int)Math.Ceiling(fontSize * 1.5));

    /// <summary>The file name in faint gray at the bottom right, inside the padding band.</summary>
    private static void AppendStamp(StringBuilder svg, int width, int height, int margin, double fontSize, string name)
    {
        var text = Truncate(name);
        if (text.Length == 0)
            return;
        var x = width - margin * 0.5;
        var y = height - margin + fontSize + 2;
        svg.Append($"<text x=\"{N(x)}\" y=\"{N(y)}\" text-anchor=\"end\" font-family=\"sans-serif\" font-weight=\"600\" font-size=\"{N(fontSize)}\" fill=\"{StampColor}\" fill-opacity=\"{StampOpacity.ToString(CultureInfo.InvariantCulture)}\">{Escape(text)}</text>");
    }

    /// <summary>
    /// The name cut to <see cref="StampMaxChars"/>, keeping its extension: "a very long design name.pes" becomes
    /// "a very long desig….pes".
    /// </summary>
    private static string Truncate(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length <= StampMaxChars)
            return trimmed;
        var dot = trimmed.LastIndexOf('.');
        var hasExtension = dot > 0 && dot < trimmed.Length - 1 && trimmed.Length - dot <= 8;
        if (!hasExtension)
            return $"{trimmed[..(StampMaxChars - 1)].TrimEnd()}…";
        var extension = trimmed[dot..];
        var stem = trimmed[..dot];
        var keep = Math.Max(1, StampMaxChars - extension.Length - 1);
        return $"{stem[..keep].TrimEnd()}…{extension}";
    }

    /// <summary>A name with the characters XML reserves replaced by entities.</summary>
    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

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
        svg.Append($"<rect x=\"{N(-total / 2)}\" y=\"{N(-ThreadDiameter / 2.0)}\" width=\"{N(total)}\" height=\"{ThreadDiameter}\" transform=\"matrix({N(cos)} {N(sin)} {N(-sin)} {N(cos)} {N(cx)} {N(cy)})\"/>");
    }

    /// <summary>Lightens (factor above 1) or darkens a #RRGGBB colour, clamped to 0–255.</summary>
    private static string Shift(string hex, double factor)
    {
        var raw = hex.Trim().TrimStart('#');
        if (raw.Length == 3)
            raw = $"{raw[0]}{raw[0]}{raw[1]}{raw[1]}{raw[2]}{raw[2]}";
        if (raw.Length != 6 || !int.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            rgb = 0;
        int Channel(int shift) => Math.Clamp((int)(((rgb >> shift) & 0xFF) * factor + 0.5), 0, 255);
        return $"#{Channel(16):x2}{Channel(8):x2}{Channel(0):x2}";
    }

    /// <summary>Compact SVG number at one decimal place, without a trailing .0 or negative zero.</summary>
    private static string N(double value)
    {
        var text = Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }
}
