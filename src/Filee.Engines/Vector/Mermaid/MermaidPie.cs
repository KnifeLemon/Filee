// Mermaid pie charts: titled slices with values, percentages and a legend.

using System.Globalization;
using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Mermaid;

internal static class MermaidPie
{
    internal sealed record Slice(string Label, double Value, string Colour);

    internal sealed class Diagram
    {
        internal required IReadOnlyList<Slice> Slices { get; init; }
        public required string? Title { get; init; }
        public required bool ShowData { get; init; }
        public double Width { get; set; }
        public double Height { get; set; }

        public void Draw(MermaidCanvas canvas)
        {
            var total = Slices.Sum(s => Math.Max(0, s.Value));
            if (total <= 0)
                throw new ConversionRefusedException("error.mermaid_empty");
            var cx = 210;
            var cy = Height / 2 + (Title is null ? 0 : 10);
            var radius = Math.Min(165, (Height - 2 * MermaidCanvas.Margin - (Title is null ? 0 : 36)) / 2);
            var angle = -Math.PI / 2;
            for (var i = 0; i < Slices.Count; i++)
            {
                var slice = Slices[i];
                var sweep = Math.Max(0, slice.Value) / total * 2 * Math.PI;
                if (sweep <= 0)
                    continue;
                var end = angle + sweep;
                var large = sweep > Math.PI ? 1 : 0;
                var x1 = cx + radius * Math.Cos(angle);
                var y1 = cy + radius * Math.Sin(angle);
                var x2 = cx + radius * Math.Cos(end);
                var y2 = cy + radius * Math.Sin(end);
                var d = Slices.Count == 1
                    ? $"M {N(cx - radius)} {N(cy)} A {N(radius)} {N(radius)} 0 1 1 {N(cx + radius)} {N(cy)} A {N(radius)} {N(radius)} 0 1 1 {N(cx - radius)} {N(cy)} Z"
                    : $"M {N(cx)} {N(cy)} L {N(x1)} {N(y1)} A {N(radius)} {N(radius)} 0 {large} 1 {N(x2)} {N(y2)} Z";
                canvas.Path(d, "#666666", 1, fill: slice.Colour);
                var mid = angle + sweep / 2;
                var percent = slice.Value / total * 100;
                if (sweep > 0.28)
                {
                    var lx = cx + radius * 0.62 * Math.Cos(mid);
                    var ly = cy + radius * 0.62 * Math.Sin(mid) - 6;
                    canvas.Text(lx, ly, percent.ToString("0.##", CultureInfo.InvariantCulture) + "%",
                        MermaidText.SmallSize, bold: true);
                    if (ShowData)
                        canvas.Text(lx, ly + 14, slice.Value.ToString("0.##", CultureInfo.InvariantCulture),
                            MermaidText.SmallSize - 1);
                }
                angle = end;
            }
            var legendX = cx + radius + 40;
            var legendY = Math.Max(MermaidCanvas.Margin + (Title is null ? 28 : 64), cy - Slices.Count * 12);
            for (var i = 0; i < Slices.Count; i++)
            {
                var slice = Slices[i];
                var y = legendY + i * 24;
                canvas.Rect(legendX, y - 10, 14, 14, slice.Colour, "#666666");
                var value = ShowData
                    ? $" ({N(slice.Value)})"
                    : "";
                canvas.Text(legendX + 22, y - 10, slice.Label + value, MermaidText.SmallSize, align: "start");
            }
        }
    }

    public static Diagram Build(MermaidSource source, CancellationToken ct)
    {
        var showData = source.KindName.Contains("showData", StringComparison.OrdinalIgnoreCase);
        var slices = new List<Slice>();
        foreach (var raw in source.Lines)
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.StartsWith("showData", StringComparison.OrdinalIgnoreCase))
            {
                showData = true;
                continue;
            }
            var colon = line.LastIndexOf(':');
            if (colon <= 0)
                continue;
            var label = MermaidText.Label(line[..colon]);
            var valueText = line[(colon + 1)..].Trim();
            if (!double.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                throw new ConversionRefusedException("error.mermaid_invalid", valueText);
            slices.Add(new Slice(label, value, MermaidPalette.Series[slices.Count % MermaidPalette.Series.Length]));
        }
        if (slices.Count == 0)
            throw new ConversionRefusedException("error.mermaid_empty");
        var legendWidth = slices.Max(s => MermaidText.Width(s.Label, MermaidText.SmallSize)
            + (showData ? MermaidText.Width($" ({N(s.Value)})", MermaidText.SmallSize) : 0)) + 70;
        return new Diagram
        {
            Slices = slices,
            Title = source.Title,
            ShowData = showData,
            Width = 420 + legendWidth + MermaidCanvas.Margin,
            Height = Math.Max(280, slices.Count * 24 + 2 * MermaidCanvas.Margin + (source.Title is null ? 0 : 40)),
        };
    }

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
