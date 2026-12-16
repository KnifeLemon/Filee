// Colour arithmetic shared by the embroidery readers and writers.

using System.Globalization;

namespace Filee.Engines.Vector;

internal static class EmbroideryColors
{
    /// <summary>A #RRGGBB (or #RGB) colour as its 0-255 channels; anything else is black.</summary>
    public static (int R, int G, int B) Rgb(string hex)
    {
        var raw = hex.Trim().TrimStart('#');
        if (raw.Length == 3)
            raw = $"{raw[0]}{raw[0]}{raw[1]}{raw[1]}{raw[2]}{raw[2]}";
        if (raw.Length != 6 || !int.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            rgb = 0;
        return ((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }

    /// <summary>
    /// The index of the colour in <paramref name="chart"/> closest to <paramref name="color"/>, from
    /// <paramref name="first"/> on (a chart's 0 is often "no colour"). Green weighs twice, as eyes do.
    /// </summary>
    public static int Nearest(string color, IReadOnlyList<string> chart, int first = 1)
    {
        var (r, g, b) = Rgb(color);
        var best = first;
        var bestDistance = int.MaxValue;
        for (var i = first; i < chart.Count; i++)
        {
            var (cr, cg, cb) = Rgb(chart[i]);
            var dr = r - cr;
            var dg = g - cg;
            var db = b - cb;
            var distance = dr * dr + 2 * dg * dg + db * db;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return best;
    }
}
