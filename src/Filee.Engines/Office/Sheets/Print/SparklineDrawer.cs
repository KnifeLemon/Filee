// Draws one sparkline into its cell: a line with its marked points, columns, or the upper and lower halves of win/loss.

using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

internal static class SparklineDrawer
{
    /// <param name="cell">The cell on the page.</param>
    /// <param name="scale">The page's scale: widths and distances are for 100 %.</param>
    public static void Draw(SKCanvas canvas, SparklineFigures sparkline, SKRect cell, float scale)
    {
        var points = sparkline.Points;
        var group = sparkline.Group;
        var room = SKRect.Inflate(cell, -Math.Min(2.25f * scale, cell.Width / 6), -Math.Min(2.25f * scale, cell.Height / 6));
        if (points.Count == 0 || room.Width <= 0 || room.Height <= 0)
            return;
        using var paint = new SKPaint { IsAntialias = true };
        var marks = Marks(sparkline);
        if (group.Type == SparklineType.Line)
            Line(canvas, paint, sparkline, marks, room, scale);
        else
            Columns(canvas, paint, sparkline, marks, room, scale);
    }

    private static void Line(SKCanvas canvas, SKPaint paint, SparklineFigures sparkline, string?[] marks, SKRect room, float scale)
    {
        var (points, group) = (sparkline.Points, sparkline.Group);
        var weight = (float)Math.Clamp(group.Weight, 0.25, 1584) * scale;
        var dot = Math.Max(weight * 1.4f, 1.2f * scale);
        // Room for the points at the ends.
        room = SKRect.Inflate(room, -Math.Min(dot, room.Width / 4), -Math.Min(dot, room.Height / 4));
        var (low, high) = (sparkline.Low, sparkline.High);
        float X(int i) => sparkline.Places is { } places && sparkline.Step < 1 ? room.Left + (float)(group.RightToLeft ? 1 - places[i] : places[i]) * room.Width
            : At(group.RightToLeft ? points.Count - 1 - i : i, points.Count, room);
        // Equal values are a line through the middle.
        float Y(double value) => high > low ? (float)(room.Bottom - (Math.Clamp(value, low, high) - low) / (high - low) * room.Height) : room.MidY;

        if (group.Axis is { } axis && low <= 0 && high >= 0 && high > low)
            Axis(canvas, paint, axis, room, Y(0), scale);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = weight;
        paint.StrokeJoin = SKStrokeJoin.Round;
        paint.StrokeCap = SKStrokeCap.Round;
        paint.Color = SheetColors.Parse(group.Color, SKColors.Black);
        using (var path = new SKPath())
        {
            var open = false;
            for (var i = 0; i < points.Count; i++)
            {
                if (points[i] is not { } value)
                {
                    open = open && group.Blanks == SparklineBlanks.Span;
                    continue;
                }
                if (open)
                    path.LineTo(X(i), Y(value));
                else
                    path.MoveTo(X(i), Y(value));
                open = true;
            }
            canvas.DrawPath(path, paint);
        }
        paint.Style = SKPaintStyle.Fill;
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i] is { } value && (marks[i] ?? group.Markers) is { } color)
            {
                paint.Color = SheetColors.Parse(color, SKColors.Black);
                canvas.DrawCircle(X(i), Y(value), dot, paint);
            }
        }
    }

    private static void Columns(SKCanvas canvas, SKPaint paint, SparklineFigures sparkline, string?[] marks, SKRect room, float scale)
    {
        var (points, group) = (sparkline.Points, sparkline.Group);
        var (low, high) = group.Type == SparklineType.WinLoss ? (-1, 1) : (sparkline.Low, sparkline.High);
        // The columns stand on zero, or on the end of the scale nearest to it.
        var foot = Math.Clamp(0, Math.Min(low, high), Math.Max(low, high));
        float Y(double value) => high > low ? (float)(room.Bottom - (Math.Clamp(value, low, high) - low) / (high - low) * room.Height)
            : value < 0 ? room.Bottom : room.Top;
        var ground = high > low ? Y(foot) : low < 0 ? room.Top : room.Bottom;
        // By date: as many slots as the shortest time between two points fits in, though never thinner than a line.
        var slot = sparkline.Places is null ? room.Width / points.Count
            : Math.Max((float)(room.Width / (1 / sparkline.Step + (sparkline.Step < 1 ? 1 : 0))), Math.Min(room.Width / points.Count, 0.75f * scale));
        float Left(int i) => sparkline.Places is { } places ? room.Left + (float)(group.RightToLeft ? 1 - places[i] : places[i]) * (room.Width - slot)
            : room.Left + (group.RightToLeft ? points.Count - 1 - i : i) * slot;
        paint.Style = SKPaintStyle.Fill;
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i] is not { } value || value == 0 && foot == 0)
                continue;
            var left = Left(i);
            var end = Y(group.Type == SparklineType.WinLoss ? Math.Sign(value) : value);
            // The one at the end of the scale still shows as a thin line.
            if (Math.Abs(end - ground) < 0.75f * scale)
                end = ground + (value < 0 ? 0.75f : -0.75f) * scale;
            paint.Color = SheetColors.Parse(marks[i] ?? group.Color, SKColors.Black);
            canvas.DrawRect(new SKRect(left + slot * 0.12f, Math.Min(end, ground), left + slot * 0.88f, Math.Max(end, ground)), paint);
        }
        if (group.Axis is { } axis && low <= 0 && high >= 0)
            Axis(canvas, paint, axis, room, ground, scale);
    }

    /// <summary>The colours of the points marked for what they are: the highest and lowest before the ends, and those before one below zero.</summary>
    private static string?[] Marks(SparklineFigures sparkline)
    {
        var (points, group) = (sparkline.Points, sparkline.Group);
        var marks = new string?[points.Count];
        var (high, low) = (points.Max(), points.Min());
        int first = -1, last = -1;
        for (var i = 0; i < marks.Length; i++)
        {
            if (points[i] is not { } value)
                continue;
            first = first < 0 ? i : first;
            last = i;
            marks[i] = (value == high ? group.High : null) ?? (value == low ? group.Low : null) ?? (value < 0 ? group.Negative : null);
        }
        if (first < 0)
            return marks;
        foreach (var (at, color) in new[] { (last, group.Last), (first, group.First) })
        {
            if (color is not null && !(points[at] == high && group.High is not null) && !(points[at] == low && group.Low is not null))
                marks[at] = color;
        }
        return marks;
    }

    private static float At(int index, int count, SKRect room) => count == 1 ? room.MidX : room.Left + index * room.Width / (count - 1);

    private static void Axis(SKCanvas canvas, SKPaint paint, string color, SKRect room, float y, float scale)
    {
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 0.75f * scale;
        paint.Color = SheetColors.Parse(color, SKColors.Black);
        canvas.DrawLine(room.Left, y, room.Right, y, paint);
    }
}
