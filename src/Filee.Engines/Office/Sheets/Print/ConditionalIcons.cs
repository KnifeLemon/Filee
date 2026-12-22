// The icons of icon set rules, drawn as vectors in a square of their own: arrows, traffic lights, flags, signs, symbols,
// ratings, quarters, stars, triangles and boxes. The shapes and the order (lowest first) are what the names of Excel's
// sets mean; the drawings and colours are Filee's own.

using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

internal static class ConditionalIcons
{
    /// <summary>The set name of "no icon" in a set put together by hand.</summary>
    public const string None = "NoIcons";

    private static readonly SKColor Red = new(0xD6, 0x45, 0x41);
    private static readonly SKColor Pink = new(0xF0, 0xA8, 0xA2);
    private static readonly SKColor Yellow = new(0xF2, 0xB1, 0x34);
    private static readonly SKColor Green = new(0x3C, 0x9D, 0x57);
    private static readonly SKColor Gray = new(0x7F, 0x86, 0x8C);
    private static readonly SKColor LightGray = new(0xD3, 0xD7, 0xDA);
    private static readonly SKColor Dark = new(0x33, 0x38, 0x3D);
    private static readonly SKColor Blue = new(0x3F, 0x74, 0xB5);

    /// <summary>How many icons a set has; 0 for a name that isn't one.</summary>
    public static int Count(string set) => set switch
    {
        "3Arrows" or "3ArrowsGray" or "3Flags" or "3TrafficLights1" or "3TrafficLights2" or "3Signs" or "3Symbols" or "3Symbols2" or "3Stars" or "3Triangles" => 3,
        "4Arrows" or "4ArrowsGray" or "4RedToBlack" or "4Rating" or "4TrafficLights" => 4,
        "5Arrows" or "5ArrowsGray" or "5Rating" or "5Quarters" or "5Boxes" => 5,
        _ => 0,
    };

    /// <summary>Draws the icon in <paramref name="box"/>, a square.</summary>
    public static void Draw(SKCanvas canvas, CellIcon icon, SKRect box)
    {
        if (icon.Index < 0 || icon.Index >= Count(icon.Set))
            return;
        canvas.Save();
        canvas.Translate(box.Left, box.Top);
        canvas.Scale(box.Width / 16, box.Height / 16);
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        var index = icon.Index;
        switch (icon.Set)
        {
            case "3Arrows":
                // Clockwise turns of an arrow that points up: down, sideways, up.
                Arrow(canvas, paint, Three(index), 180 - 90 * index);
                break;
            case "3ArrowsGray":
                Arrow(canvas, paint, Gray, 180 - 90 * index);
                break;
            case "4Arrows" or "4ArrowsGray":
                Arrow(canvas, paint, icon.Set == "4ArrowsGray" ? Gray : index switch { 0 => Red, 3 => Green, _ => Yellow }, index switch { 0 => 180, 1 => 135, 2 => 45, _ => 0 });
                break;
            case "5Arrows" or "5ArrowsGray":
                Arrow(canvas, paint, icon.Set == "5ArrowsGray" ? Gray : index switch { 0 => Red, 4 => Green, _ => Yellow }, 180 - 45 * index);
                break;
            case "3Flags":
                Flag(canvas, paint, Three(index));
                break;
            case "3TrafficLights1":
                Disc(canvas, paint, Three(index), 6);
                break;
            case "3TrafficLights2":
                paint.Color = Dark;
                canvas.DrawRoundRect(SKRect.Create(1, 1, 14, 14), 2.5f, 2.5f, paint);
                Disc(canvas, paint, Three(index), 5);
                break;
            case "4TrafficLights":
                Disc(canvas, paint, index == 0 ? Dark : Three(index - 1), 6);
                break;
            case "4RedToBlack":
                Disc(canvas, paint, index switch { 0 => Dark, 1 => Gray, 2 => Pink, _ => Red }, 6);
                break;
            case "3Signs":
                Sign(canvas, paint, index);
                break;
            case "3Symbols":
                Disc(canvas, paint, Three(index), 6.5f);
                Symbol(canvas, paint, SKColors.White, index, 0.62f);
                break;
            case "3Symbols2":
                Symbol(canvas, paint, Three(index), index, 1);
                break;
            case "4Rating":
                Bars(canvas, paint, 4, index + 1);
                break;
            case "5Rating":
                Bars(canvas, paint, 4, index);
                break;
            case "5Quarters":
                Quarters(canvas, paint, index);
                break;
            case "3Stars":
                Star(canvas, paint, index);
                break;
            case "3Triangles":
                Triangle(canvas, paint, index);
                break;
            case "5Boxes":
                Boxes(canvas, paint, index);
                break;
        }
        canvas.Restore();
    }

    private static SKColor Three(int index) => index switch { 0 => Red, 1 => Yellow, _ => Green };

    private static void Fill(SKCanvas canvas, SKPaint paint, SKColor color, params ReadOnlySpan<(float X, float Y)> points)
    {
        using var path = new SKPath();
        path.MoveTo(points[0].X, points[0].Y);
        foreach (var (x, y) in points[1..])
            path.LineTo(x, y);
        path.Close();
        paint.Color = color;
        canvas.DrawPath(path, paint);
    }

    private static void Arrow(SKCanvas canvas, SKPaint paint, SKColor color, float turn)
    {
        canvas.Save();
        canvas.RotateDegrees(turn, 8, 8);
        Fill(canvas, paint, color, (8, 1.5f), (14, 8), (10.4f, 8), (10.4f, 14.5f), (5.6f, 14.5f), (5.6f, 8), (2, 8));
        canvas.Restore();
    }

    private static void Disc(SKCanvas canvas, SKPaint paint, SKColor color, float radius)
    {
        paint.Color = color;
        canvas.DrawCircle(8, 8, radius, paint);
    }

    private static void Flag(SKCanvas canvas, SKPaint paint, SKColor color)
    {
        paint.Color = Dark;
        canvas.DrawRect(SKRect.Create(3, 1.5f, 1.4f, 13), paint);
        Fill(canvas, paint, color, (4.4f, 2), (14, 5.4f), (4.4f, 9));
    }

    private static void Sign(SKCanvas canvas, SKPaint paint, int index)
    {
        if (index == 0)
            Fill(canvas, paint, Red, (8, 1), (15, 8), (8, 15), (1, 8));
        else if (index == 1)
            Fill(canvas, paint, Yellow, (8, 1.5f), (15, 14), (1, 14));
        else
            Disc(canvas, paint, Green, 6);
    }

    /// <summary>A cross, an exclamation mark or a tick.</summary>
    private static void Symbol(SKCanvas canvas, SKPaint paint, SKColor color, int index, float size)
    {
        canvas.Save();
        canvas.Scale(size, size, 8, 8);
        paint.Color = color;
        if (index == 1)
        {
            canvas.DrawRoundRect(SKRect.Create(6.7f, 2, 2.6f, 7.6f), 1.2f, 1.2f, paint);
            canvas.DrawCircle(8, 12.6f, 1.5f, paint);
        }
        else
        {
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = 2.6f;
            paint.StrokeCap = SKStrokeCap.Round;
            if (index == 0)
            {
                canvas.DrawLine(3.4f, 3.4f, 12.6f, 12.6f, paint);
                canvas.DrawLine(12.6f, 3.4f, 3.4f, 12.6f, paint);
            }
            else
            {
                canvas.DrawLine(2.8f, 8.6f, 6.4f, 12.2f, paint);
                canvas.DrawLine(6.4f, 12.2f, 13.2f, 4, paint);
            }
            paint.Style = SKPaintStyle.Fill;
        }
        canvas.Restore();
    }

    private static void Bars(SKCanvas canvas, SKPaint paint, int count, int filled)
    {
        for (var i = 0; i < count; i++)
        {
            paint.Color = i < filled ? Blue : LightGray;
            var height = 3.5f + 3 * i;
            canvas.DrawRect(SKRect.Create(1.5f + 3.4f * i, 14 - height, 2.7f, height), paint);
        }
    }

    /// <summary>A disc with no, one, two, three or four dark quarters, clockwise from the top.</summary>
    private static void Quarters(SKCanvas canvas, SKPaint paint, int quarters)
    {
        Disc(canvas, paint, Dark, 6.5f);
        if (quarters == 4)
            return;
        Disc(canvas, paint, SKColors.White, 5.6f);
        if (quarters == 0)
            return;
        paint.Color = Dark;
        canvas.DrawArc(SKRect.Create(1.5f, 1.5f, 13, 13), -90, 90 * quarters, true, paint);
    }

    /// <summary>A star that is empty, half full or full.</summary>
    private static void Star(SKCanvas canvas, SKPaint paint, int index)
    {
        Span<(float, float)> points = stackalloc (float, float)[10];
        for (var i = 0; i < points.Length; i++)
        {
            var angle = -Math.PI / 2 + i * Math.PI / 5;
            var radius = i % 2 == 0 ? 7.2 : 3.1;
            points[i] = ((float)(8 + radius * Math.Cos(angle)), (float)(8.6 + radius * Math.Sin(angle)));
        }
        Fill(canvas, paint, index == 2 ? Yellow : LightGray, points);
        if (index != 1)
            return;
        canvas.Save();
        canvas.ClipRect(SKRect.Create(0, 0, 8, 16));
        Fill(canvas, paint, Yellow, points);
        canvas.Restore();
    }

    private static void Triangle(SKCanvas canvas, SKPaint paint, int index)
    {
        if (index == 0)
            Fill(canvas, paint, Red, (2, 5), (14, 5), (8, 12));
        else if (index == 2)
            Fill(canvas, paint, Green, (2, 11), (14, 11), (8, 4));
        else
        {
            paint.Color = Yellow;
            canvas.DrawRect(SKRect.Create(2, 6.6f, 12, 2.8f), paint);
        }
    }

    /// <summary>Four boxes, as many of them filled as the icon counts.</summary>
    private static void Boxes(SKCanvas canvas, SKPaint paint, int filled)
    {
        for (var i = 0; i < 4; i++)
        {
            // From the bottom left, the upper row last.
            paint.Color = i < filled ? Blue : LightGray;
            canvas.DrawRect(SKRect.Create(i % 2 == 0 ? 2 : 8.5f, i < 2 ? 8.5f : 2, 5.5f, 5.5f), paint);
        }
    }
}
