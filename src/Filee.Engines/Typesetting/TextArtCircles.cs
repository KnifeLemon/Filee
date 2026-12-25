// 한글's text art on circles: ARCH_UP and ARCH_DOWN, SINGLE_LINE_CIRCLE1 and 2, TRIPLE_LINE_CIRCLE1 and 2 and
// DOUBLE_LINE_CIRCLE. Every letter keeps its form and stands on a circle that is then stretched with the box. No document
// says how; the measures below are what 한글 2024 drew, found from pictures of texts of one to seven lines and one to 32
// letters in one font (a line of it 1.33 em high), and hold for those within a few hundredths of the circle.
//
// - The longest line is as long as the circle or the half of it, and the others are set beside it as they are aligned. The
//   first line is the outermost, whichever way the text runs.
// - How high the lines are follows from how wide the letters are: they are Wide() times as wide for their height as the
//   font has them where the innermost line touches the circle within.
// - The triple circles put a third of the lines on the upper half, a third straight across the middle and a third on the
//   lower half (TRIPLE_LINE_CIRCLE2: on, clockwise, and so upside down there), the double one a half on each half; a text
//   of one line is an arch. Lines across the middle make both halves flatter.

using Filee.Engines.Metafiles;
using Filee.Engines.Rendering;
using SkiaSharp;

namespace Filee.Engines.Typesetting;

internal static class TextArtCircles
{
    /// <summary>From one line to the next, in lines.</summary>
    private const double Pitch = 1.04;

    /// <summary>Where in the innermost line the letters are as wide as their share of the circle.</summary>
    private const double Inner = 0.9;

    /// <summary>The baseline of letters whose feet are outside, in lines from the line's outer edge.</summary>
    private const double Foot = 0.055;

    public static bool Knows(string name) => name is "ARCH_UP" or "ARCH_DOWN" or "SINGLE_LINE_CIRCLE1" or "SINGLE_LINE_CIRCLE2"
        or "TRIPLE_LINE_CIRCLE1" or "TRIPLE_LINE_CIRCLE2" or "DOUBLE_LINE_CIRCLE";

    /// <summary>A line's letters, each with the middle of its foot, with the line's left end, width and alignment.</summary>
    private readonly record struct Line(List<(GlyphRun Letter, SKPoint Foot)> Letters, float Left, float Width, float Share);

    /// <summary>A circle's centre and the half or whole of it lines stand on, from <paramref name="Start"/> (0 = left, clockwise) on.</summary>
    /// <param name="Outward">The letters' heads are outside, and the text runs clockwise; else it runs the other way.</param>
    private readonly record struct Ring(double X, double Y, double Radius, double Start, double Sweep, bool Outward);

    public static void Stand(BentText result, PageContent text, IReadOnlyList<TextRow> rows, string name, SKRect area)
    {
        var lines = Lines(text, rows);
        var widest = lines.Max(l => l.Width);
        if (!(widest > 0))
            return;
        var first = lines.First(l => l.Letters.Count > 0).Letters[0].Letter;
        using var font = new SKFont(first.Font.Typeface, first.Size) { LinearMetrics = true };
        var metrics = font.Metrics;
        double height = metrics.Descent - metrics.Ascent;
        if (!(height > 0))
            return;
        var rise = -metrics.Ascent / height;

        var arch = name.StartsWith("ARCH", StringComparison.Ordinal) || !name.StartsWith("SINGLE", StringComparison.Ordinal) && lines.Count == 1;
        var frame = SKMatrix.CreateTranslation(area.Left, area.Top).PreConcat(SKMatrix.CreateScale(arch ? area.Width / 2 : area.Width, area.Height));
        if (arch || name.StartsWith("SINGLE", StringComparison.Ordinal))
        {
            var ring = name switch
            {
                "ARCH_DOWN" => new Ring(1, 0, 1, 0, Math.PI, false),
                "SINGLE_LINE_CIRCLE1" => new Ring(0.5, 0.5, 0.5, 0, 2 * Math.PI, true),
                "SINGLE_LINE_CIRCLE2" => new Ring(0.5, 0.5, 0.5, 0, 2 * Math.PI, false),
                _ => new Ring(1, 1, 1, 0, Math.PI, true),
            };
            var depth = Pitch * (lines.Count - 1) + Inner;
            Circle(lines, ring, ring.Sweep * ring.Radius / (Wide(lines.Count) * widest / height + ring.Sweep * depth), SKMatrix.Identity);
            return;
        }

        var triple = name != "DOUBLE_LINE_CIRCLE";
        var top = (lines.Count + (triple ? 2 : 1)) / (triple ? 3 : 2);
        var bottom = triple ? (lines.Count - top + 1) / 2 : lines.Count - top;
        var middle = lines.GetRange(top, lines.Count - top - bottom);
        // Both rings are as thick as one line on a half circle would be high. Lines across the middle push the halves apart,
        // which makes them flatter.
        var thick = Math.PI * 0.5 / (widest / height + Math.PI * Inner);
        var flat = (float)(middle.Count > 0 ? 1 / (1 + 1.25 * thick) : 1);
        Circle(lines.GetRange(0, top), new Ring(0.5, 0.5, 0.5, 0, Math.PI, true), thick / (1 + Pitch * (top - 1)), SKMatrix.CreateScale(1, flat));
        if (middle.Count > 0)
        {
            // Straight lines in the middle: as wide as the circle when the text's longest line is long, narrower for a short
            // one or around three lines on the half circle. Two lines are about as high together as one alone.
            var longest = middle.Max(l => l.Width);
            var em = widest / first.Size;
            var plain = Math.Min(1 / em, 1 / (1.9 + 0.77 * em)) / first.Size;
            var across = plain * (top > 2 ? 0.8 : 1);
            var line = plain * height / 1.45 / (1 + 1.17 * (middle.Count - 1));
            for (var i = 0; i < middle.Count; i++)
            {
                var y = 0.5 + (1.45 * (i - (middle.Count - 1) / 2.0) - 0.5 + rise) * line;
                foreach (var (letter, foot) in middle[i].Letters)
                    Put(letter, foot, 0.5 + across * (Along(middle[i], foot, longest) - longest / 2), y, 1, 0, across, line / height, SKMatrix.Identity);
            }
        }
        Circle(lines.GetRange(lines.Count - bottom, bottom), name == "TRIPLE_LINE_CIRCLE2"
            ? new Ring(0.5, 0.5, 0.5, Math.PI, Math.PI, true) : new Ring(0.5, 0.5, 0.5, 0, Math.PI, false), thick / (1 + Pitch * (bottom - 1)), SKMatrix.CreateScale(1, flat, 0, 1));

        // Lines on a circle, the first of them outside, each `line` high.
        void Circle(List<Line> on, Ring ring, double line, SKMatrix half)
        {
            var longest = on.Max(l => l.Width);
            if (!(longest > 0))
                return;
            var inner = Math.Max(ring.Radius * 0.1, ring.Radius - (Pitch * (on.Count - 1) + Inner) * line);
            var across = ring.Sweep * inner / widest;
            for (var i = 0; i < on.Count; i++)
            {
                var radius = ring.Radius - (Pitch * i + (ring.Outward ? rise : Foot)) * line;
                foreach (var (letter, foot) in on[i].Letters)
                {
                    var (sin, cos) = Math.SinCos(ring.Start + ring.Sweep * Along(on[i], foot, longest) / longest);
                    var way = ring.Outward ? 1 : -1;
                    Put(letter, foot, ring.X - radius * cos, ring.Y - way * radius * sin, sin, -way * cos, across, line / height, half);
                }
            }
        }

        // A letter with its foot at (x, y) and its line running along (ax, ay) before the half of the circle is made flatter.
        void Put(GlyphRun letter, SKPoint foot, double x, double y, double ax, double ay, double across, double down, SKMatrix half)
        {
            var place = frame.PreConcat(half).PreConcat(new SKMatrix((float)(ax * across), (float)(-ay * down), (float)x, (float)(ay * across), (float)(ax * down), (float)y, 0, 0, 1))
                .PreConcat(SKMatrix.CreateTranslation(-foot.X, -foot.Y));
            var moved = TextWarp.Moved(letter, place);
            using var outline = MetafileWriter.Outlines(moved);
            result.Add(outline, letter.Color);
            result.Letters.Add(moved);
        }
    }

    /// <summary>How far along a line <paramref name="longest"/> long a letter stands, its own line aligned on it.</summary>
    private static double Along(Line line, SKPoint foot, float longest) => foot.X - line.Left + line.Share * (longest - line.Width);

    private static List<Line> Lines(PageContent text, IReadOnlyList<TextRow> rows)
    {
        var lines = new List<Line>();
        var start = 0;
        foreach (var row in rows)
        {
            var letters = new List<(GlyphRun, SKPoint)>();
            foreach (var run in text.Items.Skip(start).Take(row.End - start).OfType<GlyphItem>().Select(g => g.Run).Where(r => r.Glyphs.Length > 0))
            {
                using var font = new SKFont(run.Font.Typeface, run.Size) { ScaleX = run.ScaleX, LinearMetrics = true, Subpixel = true };
                foreach (var letter in TextWarp.Letters(run))
                    letters.Add((letter, new SKPoint((letter.Positions[0].X + letter.Positions[^1].X + font.GetGlyphWidths(letter.Glyphs)[^1]) / 2, row.Baseline)));
            }
            lines.Add(new Line(letters, row.Left, letters.Count > 0 ? row.Width : 0, row.Share));
            start = row.End;
        }
        return lines;
    }

    /// <summary>How much wider for their height the letters of so many lines are than the font has them.</summary>
    private static double Wide(int lines) => lines == 1 ? 1.5 : 0.53 + 0.8 * lines;
}
