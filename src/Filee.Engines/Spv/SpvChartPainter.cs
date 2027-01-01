// Draws the common SPSS chart kinds (histogram, bar, clustered bar, boxplot, scatter/line, pie) to PNG.

using System.Globalization;
using SkiaSharp;

namespace Filee.Engines.Spv;

/// <summary>Renders one chart spec and its legacy data source to a PNG picture.</summary>
internal static class SpvChartPainter
{
    private const int Width = 960;
    private const int Height = 640;
    private static readonly SKColor[] Palette =
    [
        new(0x3E, 0x58, 0xAC), new(0xD7, 0x00, 0x33), new(0x29, 0x86, 0x26), new(0xF3, 0x67, 0x2A),
        new(0xE3, 0xD7, 0x10), new(0x00, 0xB4, 0xA0), new(0xCC, 0x7F, 0xE4), new(0xED, 0x4B, 0x4B),
    ];
    private static readonly SKTypeface Face = PickTypeface();
    private static readonly SKTypeface BoldFace = PickBoldTypeface();

    public static bool TryPaint(ChartSpec spec, SpvLegacySource source, List<ChartVariable> variables, string? title, string outputPath)
    {
        if (string.IsNullOrEmpty(spec.XVariable))
            return false;
        var xVariable = Resolve(source, variables, spec.XVariable);
        if (xVariable is null)
            return false;
        ApplyRelabels(source, variables);
        using var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            var drawn = spec.Kind switch
            {
                "histogram" => DrawHistogram(canvas, spec, source, variables, xVariable, title),
                "bar" => DrawBars(canvas, spec, source, variables, xVariable, title),
                "boxplot" => DrawBoxplot(canvas, spec, source, variables, xVariable, title),
                "pie" => DrawPie(canvas, spec, source, variables, xVariable, title),
                "scatter" or "line" => DrawScatter(canvas, spec, source, variables, xVariable, title),
                _ => false,
            };
            if (!drawn)
                return false;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(outputPath);
        data.SaveTo(stream);
        return true;
    }

    private static void ApplyRelabels(SpvLegacySource source, List<ChartVariable> variables)
    {
        foreach (var variable in variables)
        {
            if (variable.Relabels.Count == 0)
                continue;
            var data = source.Variable(variable.SourceName);
            if (data is null)
                continue;
            for (var i = 0; i < data.Count; i++)
            {
                var raw = data.TextAt(i) ?? (data.NumberAt(i) is { } number ? FormatNumber(number) : null);
                if (raw is not null && variable.Relabels.TryGetValue(raw, out var label))
                    data.SetText(i, label);
            }
        }
    }

    private static SpvLegacyVariable? Resolve(SpvLegacySource source, List<ChartVariable> variables, string? id)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        var name = variables.FirstOrDefault(v => v.Id == id)?.SourceName;
        if (!string.IsNullOrEmpty(name))
            return source.Variable(name);
        return source.Variable(id);
    }

    private static bool DrawHistogram(SKCanvas canvas, ChartSpec spec, SpvLegacySource source, List<ChartVariable> variables,
        SpvLegacyVariable xVariable, string? title)
    {
        var weightId = spec.WeightVariable ?? spec.YVariable;
        var weight = Resolve(source, variables, weightId);
        var pairs = new List<(double X, double Y, string Label, double Order)>();
        var count = xVariable.Count;
        for (var i = 0; i < count; i++)
        {
            var xNumber = xVariable.NumberAt(i);
            var label = Label(xVariable, i);
            var y = weight is not null && i < weight.Count ? ParseNumber(weight, i) : 1;
            if (y is null || !double.IsFinite(y.Value))
                continue;
            var order = xNumber ?? i;
            pairs.Add((xNumber ?? i, y.Value, label, order));
        }
        if (pairs.Count == 0)
            return false;
        pairs.Sort((a, b) => a.Order.CompareTo(b.Order));
        var grouped = new List<(string Label, double Value)>();
        foreach (var pair in pairs)
        {
            if (grouped.Count > 0 && grouped[^1].Label == pair.Label)
                grouped[^1] = (pair.Label, grouped[^1].Value + pair.Y);
            else
                grouped.Add((pair.Label, pair.Y));
        }
        return DrawBarChart(canvas, title, spec.XLabel, spec.YLabel, grouped.Select(g => g.Label).ToArray(),
            [new Series(spec.YLabel ?? "Frequency", grouped.Select(g => g.Value).ToArray())]);
    }

    private static bool DrawBars(SKCanvas canvas, ChartSpec spec, SpvLegacySource source, List<ChartVariable> variables,
        SpvLegacyVariable xVariable, string? title)
    {
        var yVariable = Resolve(source, variables, spec.YVariable);
        var clusterVariable = Resolve(source, variables, spec.ClusterVariable);
        var categories = new List<string>();
        var seriesNames = new List<string>();
        var values = new Dictionary<(int Category, int Series), double>();
        var count = xVariable.Count;
        for (var i = 0; i < count; i++)
        {
            var category = Label(xVariable, i);
            var value = yVariable is not null && i < yVariable.Count ? ParseNumber(yVariable, i) : 1;
            if (value is null || !double.IsFinite(value.Value))
                continue;
            var series = clusterVariable is not null && i < clusterVariable.Count ? Label(clusterVariable, i) : (spec.YLabel ?? "Value");
            var categoryIndex = categories.IndexOf(category);
            if (categoryIndex < 0)
            {
                categoryIndex = categories.Count;
                categories.Add(category);
            }
            var seriesIndex = seriesNames.IndexOf(series);
            if (seriesIndex < 0)
            {
                seriesIndex = seriesNames.Count;
                seriesNames.Add(series);
            }
            values[(categoryIndex, seriesIndex)] = values.GetValueOrDefault((categoryIndex, seriesIndex)) + value.Value;
        }
        if (categories.Count == 0 || seriesNames.Count == 0)
            return false;
        var seriesList = new List<Series>();
        for (var s = 0; s < seriesNames.Count; s++)
        {
            var data = new double[categories.Count];
            for (var c = 0; c < categories.Count; c++)
                data[c] = values.GetValueOrDefault((c, s));
            seriesList.Add(new Series(seriesNames[s], data));
        }
        return DrawBarChart(canvas, title, spec.XLabel, spec.YLabel, [.. categories], seriesList);
    }

    private static bool DrawBarChart(SKCanvas canvas, string? chartTitle, string? xLabel, string? yLabel, string[] categories,
        List<Series> series)
    {
        if (categories.Length == 0 || series.Count == 0)
            return false;
        var min = 0.0;
        var max = double.MinValue;
        foreach (var s in series)
            foreach (var v in s.Values)
                max = Math.Max(max, v);
        if (max == double.MinValue)
            return false;
        if (max < 0)
            min = max;
        max = max == min ? max + 1 : max + Math.Abs(max - min) * 0.08;
        var legendHeight = series.Count > 1 ? 26 : 0;
        var plot = PlotArea(canvas, chartTitle, xLabel, yLabel, out var top, out var bottom);
        DrawTitle(canvas, chartTitle);
        DrawLegend(canvas, series, top - 12);
        DrawHorizontalGrid(canvas, plot, min, max, 5);
        var slot = plot.Width / categories.Length;
        var barWidth = Math.Max(1f, slot / (series.Count + (series.Count > 1 ? 0.8f : 0.25f)) * 0.85f);
        for (var c = 0; c < categories.Length; c++)
        {
            var center = plot.Left + slot * (c + 0.5f);
            for (var s = 0; s < series.Count; s++)
            {
                var value = series[s].Values[c];
                var y = MapY(value, min, max, plot);
                var zero = MapY(Math.Clamp(0, min, max), min, max, plot);
                var yTop = Math.Min(y, zero);
                var yBottom = Math.Max(y, zero);
                var x = center - (series.Count * barWidth) / 2 + s * barWidth;
                using var paint = new SKPaint { Color = Palette[s % Palette.Length], Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawRect(new SKRect(x, yTop, x + barWidth - 1, Math.Max(yTop + 1, yBottom)), paint);
            }
        }
        DrawCategoryLabels(canvas, categories, plot, slot);
        return true;
    }

    private static bool DrawBoxplot(SKCanvas canvas, ChartSpec spec, SpvLegacySource source, List<ChartVariable> variables,
        SpvLegacyVariable xVariable, string? title)
    {
        var yVariable = Resolve(source, variables, spec.YVariable);
        if (yVariable is null)
            return false;
        var groups = new Dictionary<string, List<double>>();
        var order = new List<string>();
        var count = Math.Min(xVariable.Count, yVariable.Count);
        for (var i = 0; i < count; i++)
        {
            var y = ParseNumber(yVariable, i);
            if (y is null || !double.IsFinite(y.Value))
                continue;
            var key = Label(xVariable, i);
            if (!groups.TryGetValue(key, out var list))
            {
                list = [];
                groups[key] = list;
                order.Add(key);
            }
            list.Add(y.Value);
        }
        if (order.Count == 0)
            return false;
        var all = groups.Values.SelectMany(v => v).ToList();
        var min = all.Min();
        var max = all.Max();
        if (max == min)
            max = min + 1;
        var padding = (max - min) * 0.06;
        min -= padding;
        max += padding;
        var plot = PlotArea(canvas, title, spec.XLabel, spec.YLabel, out _, out _);
        DrawTitle(canvas, title);
        DrawHorizontalGrid(canvas, plot, min, max, 5);
        var slot = plot.Width / order.Count;
        for (var g = 0; g < order.Count; g++)
        {
            var values = groups[order[g]].OrderBy(v => v).ToArray();
            var q1 = Quantile(values, 0.25);
            var median = Quantile(values, 0.5);
            var q3 = Quantile(values, 0.75);
            var iqr = q3 - q1;
            var low = values.FirstOrDefault(v => v >= q1 - 1.5 * iqr, values[0]);
            var high = values.LastOrDefault(v => v <= q3 + 1.5 * iqr, values[^1]);
            var center = plot.Left + slot * (g + 0.5f);
            var boxWidth = Math.Min(slot * 0.5f, 46f);
            using var line = new SKPaint { Color = new SKColor(0x33, 0x3A, 0x4A), StrokeWidth = 1.6f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            canvas.DrawLine(center, MapY(low, min, max, plot), center, MapY(high, min, max, plot), line);
            var top = MapY(q3, min, max, plot);
            var bottom = MapY(q1, min, max, plot);
            using var cap1 = new SKPaint { Color = line.Color, StrokeWidth = 1.6f, Style = SKPaintStyle.Stroke };
            canvas.DrawLine(center - boxWidth / 2, MapY(high, min, max, plot), center + boxWidth / 2, MapY(high, min, max, plot), cap1);
            canvas.DrawLine(center - boxWidth / 2, MapY(low, min, max, plot), center + boxWidth / 2, MapY(low, min, max, plot), cap1);
            using var box = new SKPaint { Color = new SKColor(0xD3, 0xCE, 0x97, 0xCC), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var outline = new SKPaint { Color = new SKColor(0x6B, 0x63, 0x2E), StrokeWidth = 1.6f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            var rect = new SKRect(center - boxWidth / 2, top, center + boxWidth / 2, bottom);
            canvas.DrawRect(rect, box);
            canvas.DrawRect(rect, outline);
            canvas.DrawLine(center - boxWidth / 2, MapY(median, min, max, plot), center + boxWidth / 2, MapY(median, min, max, plot), outline);
            foreach (var outlier in values.Where(v => v < q1 - 1.5 * iqr || v > q3 + 1.5 * iqr))
            {
                using var dot = new SKPaint { Color = line.Color, Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawCircle(center, MapY(outlier, min, max, plot), 2.8f, dot);
            }
        }
        DrawCategoryLabels(canvas, [.. order], plot, slot);
        return true;
    }

    private static bool DrawScatter(SKCanvas canvas, ChartSpec spec, SpvLegacySource source, List<ChartVariable> variables,
        SpvLegacyVariable xVariable, string? title)
    {
        var yVariable = Resolve(source, variables, spec.YVariable);
        if (yVariable is null)
            return false;
        var points = new List<(double X, double Y)>();
        var count = Math.Min(xVariable.Count, yVariable.Count);
        for (var i = 0; i < count; i++)
        {
            var x = ParseNumber(xVariable, i);
            var y = ParseNumber(yVariable, i);
            if (x is null || y is null || !double.IsFinite(x.Value) || !double.IsFinite(y.Value))
                continue;
            points.Add((x.Value, y.Value));
        }
        if (points.Count == 0)
            return false;
        var xMin = points.Min(p => p.X);
        var xMax = points.Max(p => p.X);
        var yMin = points.Min(p => p.Y);
        var yMax = points.Max(p => p.Y);
        if (xMin == xMax) { xMin -= 1; xMax += 1; }
        if (yMin == yMax) { yMin -= 1; yMax += 1; }
        var yPad = (yMax - yMin) * 0.06;
        yMin -= yPad;
        yMax += yPad;
        var plot = PlotArea(canvas, title, spec.XLabel, spec.YLabel, out _, out _);
        DrawTitle(canvas, title);
        DrawHorizontalGrid(canvas, plot, yMin, yMax, 5);
        const int XTicks = 5;
        for (var i = 0; i <= XTicks; i++)
        {
            var value = xMin + (xMax - xMin) * i / XTicks;
            var x = plot.Left + plot.Width * i / XTicks;
            DrawText(canvas, FormatNumber(value), x, plot.Bottom + 18, 12, SKColors.DimGray, SKTextAlign.Center);
        }
        if (spec.Kind == "line")
        {
            using var line = new SKPaint { Color = Palette[0], StrokeWidth = 2f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            var sorted = points.OrderBy(p => p.X).ToList();
            for (var i = 1; i < sorted.Count; i++)
                canvas.DrawLine(MapX(sorted[i - 1].X, xMin, xMax, plot), MapY(sorted[i - 1].Y, yMin, yMax, plot),
                    MapX(sorted[i].X, xMin, xMax, plot), MapY(sorted[i].Y, yMin, yMax, plot), line);
        }
        using var dot = new SKPaint { Color = Palette[0], Style = SKPaintStyle.Fill, IsAntialias = true };
        foreach (var (x, y) in points)
            canvas.DrawCircle(MapX(x, xMin, xMax, plot), MapY(y, yMin, yMax, plot), points.Count > 200 ? 1.7f : 2.8f, dot);
        return true;
    }

    private static bool DrawPie(SKCanvas canvas, ChartSpec spec, SpvLegacySource source, List<ChartVariable> variables,
        SpvLegacyVariable xVariable, string? title)
    {
        var yVariable = Resolve(source, variables, spec.YVariable);
        var slices = new List<(string Label, double Value)>();
        var count = Math.Min(xVariable.Count, yVariable?.Count ?? xVariable.Count);
        for (var i = 0; i < count; i++)
        {
            var value = yVariable is not null ? ParseNumber(yVariable, i) : 1;
            if (value is null || !double.IsFinite(value.Value) || value.Value <= 0)
                continue;
            var label = Label(xVariable, i);
            var exists = slices.FindIndex(s => s.Label == label);
            if (exists >= 0)
                slices[exists] = (label, slices[exists].Value + value.Value);
            else
                slices.Add((label, value.Value));
        }
        if (slices.Count == 0)
            return false;
        DrawTitle(canvas, title);
        var total = slices.Sum(s => s.Value);
        var center = new SKPoint(Width * 0.42f, Height * 0.54f);
        var radius = 190f;
        var rect = new SKRect(center.X - radius, center.Y - radius, center.X + radius, center.Y + radius);
        var angle = -90f;
        for (var i = 0; i < slices.Count; i++)
        {
            var sweep = (float)(360.0 * slices[i].Value / total);
            using var path = new SKPath();
            path.MoveTo(center);
            path.ArcTo(rect, angle, sweep, false);
            path.Close();
            using var paint = new SKPaint { Color = Palette[i % Palette.Length], Style = SKPaintStyle.Fill, IsAntialias = true };
            using var edge = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };
            canvas.DrawPath(path, paint);
            canvas.DrawPath(path, edge);
            angle += sweep;
        }
        for (var i = 0; i < Math.Min(slices.Count, 18); i++)
        {
            var y = 120 + i * 22;
            using var swatch = new SKPaint { Color = Palette[i % Palette.Length], Style = SKPaintStyle.Fill };
            canvas.DrawRect(new SKRect(Width * 0.72f, y, Width * 0.72f + 14, y + 14), swatch);
            DrawText(canvas, $"{slices[i].Label} ({slices[i].Value / total:P0})", Width * 0.72f + 20, y + 12, 13, SKColors.Black, SKTextAlign.Left);
        }
        return true;
    }

    private static SKRect PlotArea(SKCanvas canvas, string? title, string? xLabel, string? yLabel,
        out float top, out float bottom)
    {
        top = string.IsNullOrWhiteSpace(title) ? 34 : 66;
        bottom = Height - (string.IsNullOrWhiteSpace(xLabel) ? 58 : 82);
        var left = string.IsNullOrWhiteSpace(yLabel) ? 72 : 88;
        var right = Width - 28;
        var rect = new SKRect(left, top, right, bottom);
        if (!string.IsNullOrWhiteSpace(yLabel))
        {
            canvas.Save();
            canvas.RotateDegrees(-90, 20, (top + bottom) / 2f);
            DrawText(canvas, yLabel, 20, (top + bottom) / 2f, 13, SKColors.Black, SKTextAlign.Center);
            canvas.Restore();
        }
        if (!string.IsNullOrWhiteSpace(xLabel))
            DrawText(canvas, xLabel, (left + right) / 2f, bottom + 54, 13, SKColors.Black, SKTextAlign.Center);
        return rect;
    }

    private static void DrawTitle(SKCanvas canvas, string? title)
    {
        if (!string.IsNullOrWhiteSpace(title))
            DrawText(canvas, title!, Width / 2f, 34, 19, SKColors.Black, SKTextAlign.Center, bold: true);
    }

    private static void DrawLegend(SKCanvas canvas, List<Series> series, float y)
    {
        if (series.Count <= 1)
            return;
        var x = Width - 30f;
        for (var i = series.Count - 1; i >= 0; i--)
        {
            var text = series[i].Name;
            var width = Measure(text, 12);
            x -= width;
            DrawText(canvas, text, x, y, 12, SKColors.Black, SKTextAlign.Left);
            x -= 16;
            using var paint = new SKPaint { Color = Palette[i % Palette.Length], Style = SKPaintStyle.Fill };
            canvas.DrawRect(new SKRect(x, y - 10, x + 12, y + 2), paint);
            x -= 18;
            if (x < 100)
                break;
        }
    }

    private static void DrawHorizontalGrid(SKCanvas canvas, SKRect plot, double min, double max, int ticks)
    {
        using var grid = new SKPaint { Color = new SKColor(0xCF, 0xD5, 0xDF), StrokeWidth = 1f, Style = SKPaintStyle.Stroke };
        for (var i = 0; i <= ticks; i++)
        {
            var value = min + (max - min) * i / ticks;
            var y = MapY(value, min, max, plot);
            canvas.DrawLine(plot.Left, y, plot.Right, y, grid);
            DrawText(canvas, FormatNumber(value), plot.Left - 8, y + 4, 11, SKColors.DimGray, SKTextAlign.Right);
        }
        using var axis = new SKPaint { Color = SKColors.Black, StrokeWidth = 1.4f, Style = SKPaintStyle.Stroke };
        canvas.DrawLine(plot.Left, plot.Top, plot.Left, plot.Bottom, axis);
        canvas.DrawLine(plot.Left, plot.Bottom, plot.Right, plot.Bottom, axis);
    }

    private static void DrawCategoryLabels(SKCanvas canvas, string[] categories, SKRect plot, float slot)
    {
        var step = Math.Max(1, (int)Math.Ceiling(categories.Length / 14.0));
        for (var i = 0; i < categories.Length; i += step)
        {
            var label = categories[i];
            if (label.Length > 16)
                label = label[..15] + "…";
            DrawText(canvas, label, plot.Left + slot * (i + 0.5f), plot.Bottom + 18, 11, SKColors.Black, SKTextAlign.Center);
        }
    }

    private static float MapY(double value, double min, double max, SKRect plot) =>
        (float)(plot.Bottom - (value - min) / (max - min) * plot.Height);

    private static float MapX(double value, double min, double max, SKRect plot) =>
        plot.Left + (float)((value - min) / (max - min) * plot.Width);

    private static double Quantile(double[] sorted, double q)
    {
        if (sorted.Length == 1)
            return sorted[0];
        var position = (sorted.Length - 1) * q;
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        if (lower == upper)
            return sorted[lower];
        return sorted[lower] + (sorted[upper] - sorted[lower]) * (position - lower);
    }

    private static string Label(SpvLegacyVariable variable, int i)
    {
        var text = variable.TextAt(i);
        if (!string.IsNullOrEmpty(text))
            return text;
        var number = variable.NumberAt(i);
        return number is null ? "" : FormatNumber(number.Value);
    }

    private static double? ParseNumber(SpvLegacyVariable variable, int i)
    {
        var number = variable.NumberAt(i);
        if (number is not null)
            return number.Value;
        var text = variable.TextAt(i);
        if (!string.IsNullOrEmpty(text) && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    private static string FormatNumber(double value)
    {
        if (Math.Abs(value - Math.Round(value)) < 1e-9 && Math.Abs(value) < 1e15)
            return Math.Round(value).ToString("0", CultureInfo.InvariantCulture);
        if (Math.Abs(value) >= 1e6 || (Math.Abs(value) < 1e-4 && value != 0))
            return value.ToString("0.###E+0", CultureInfo.InvariantCulture);
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static void DrawText(SKCanvas canvas, string text, float x, float y, float size, SKColor color,
        SKTextAlign align, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
            return;
        using var font = new SKFont(bold ? BoldFace : Face, size) { Edging = SKFontEdging.Antialias, Subpixel = true };
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        var width = font.MeasureText(text);
        var left = align switch
        {
            SKTextAlign.Center => x - width / 2,
            SKTextAlign.Right => x - width,
            _ => x,
        };
        canvas.DrawText(text, left, y, font, paint);
    }

    private static float Measure(string text, float size)
    {
        using var font = new SKFont(Face, size);
        return font.MeasureText(text);
    }

    private static SKTypeface PickTypeface()
    {
        foreach (var name in new[] { "Segoe UI", "Arial", "DejaVu Sans", "Noto Sans", "Liberation Sans" })
        {
            var face = SKTypeface.FromFamilyName(name);
            if (face is not null)
                return face;
        }
        return SKTypeface.Default;
    }

    private static SKTypeface PickBoldTypeface() =>
        SKTypeface.FromFamilyName(Face.FamilyName, SKFontStyle.Bold) ?? Face;

    private sealed record Series(string Name, double[] Values);
}

