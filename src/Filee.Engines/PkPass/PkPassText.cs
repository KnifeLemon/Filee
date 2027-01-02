// Text wrapping, measuring and drawing for pass cards and the pass details page, with Filee's usual sans-serif face and
// the fallback faces other Skia drawings use for letters the main face lacks.

using System.Text;
using Filee.Engines.Cad;
using Filee.Engines.Vector.Canvas;
using SkiaSharp;

namespace Filee.Engines.PkPass;

/// <summary>A placed block of wrapped text, aligned inside <see cref="Width"/>.</summary>
internal sealed record PkPassTextBlock(
    float X, float Y, float Width, IReadOnlyList<string> Lines, SKTypeface Face, float Size, SKColor Color,
    PkPassTextAlignment Align, float LineHeight)
{
    public float Height => Lines.Count * LineHeight;
}

/// <summary>Measuring, wrapping and drawing text for Wallet pass renderings.</summary>
internal static class PkPassText
{
    public static SKTypeface Regular => CadFonts.Resolve(null, bold: false, italic: false);
    public static SKTypeface Bold => CadFonts.Resolve(null, bold: true, italic: false);

    public static float Measure(string text, SKTypeface face, float size)
    {
        if (text.Length == 0)
            return 0;
        double advance = 0;
        foreach (var run in CanvasFonts.Layout(text, face))
            advance += run.Advance;
        return (float)(advance * size);
    }

    /// <summary>Wraps <paramref name="text"/> to <paramref name="width"/> pixels, keeping explicit line breaks.</summary>
    public static List<string> Wrap(string text, SKTypeface face, float size, float width)
    {
        var lines = new List<string>();
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var paragraph in normalized.Split('\n'))
        {
            if (paragraph.Length == 0)
            {
                lines.Add("");
                continue;
            }
            var words = paragraph.Split(' ');
            var current = new StringBuilder();
            foreach (var word in words)
            {
                if (word.Length == 0)
                    continue;
                if (current.Length > 0)
                {
                    var candidate = current + " " + word;
                    if (Measure(candidate, face, size) <= width)
                    {
                        current.Append(' ').Append(word);
                        continue;
                    }
                    lines.Add(current.ToString());
                    current.Clear();
                }
                if (Measure(word, face, size) <= width)
                {
                    current.Append(word);
                    continue;
                }
                // A word wider than the cell is split between characters.
                var part = new StringBuilder();
                foreach (var rune in word.EnumerateRunes())
                {
                    var ch = rune.ToString();
                    if (part.Length > 0 && Measure(part + ch, face, size) > width)
                    {
                        lines.Add(part.ToString());
                        part.Clear();
                    }
                    part.Append(ch);
                }
                current.Append(part);
            }
            if (current.Length > 0)
                lines.Add(current.ToString());
            else
                lines.Add("");
        }
        if (lines.Count == 0)
            lines.Add("");
        // Split() drops trailing empty paragraphs; keep one empty line when the whole text ended in a newline.
        if (normalized.EndsWith('\n'))
            lines.Add("");
        return lines;
    }

    public static PkPassTextBlock Place(float x, float y, float width, string text, SKTypeface face, float size, SKColor color,
        PkPassTextAlignment align, float lineHeightRatio = 1.2f, IReadOnlyList<string>? lines = null)
    {
        var wrapped = lines ?? Wrap(text, face, size, width);
        return new PkPassTextBlock(x, y, width, wrapped, face, size, color, align, size * lineHeightRatio);
    }

    public static void Draw(SKCanvas canvas, PkPassTextBlock block)
    {
        using var paint = new SKPaint { Color = block.Color, IsAntialias = true };
        for (var lineIndex = 0; lineIndex < block.Lines.Count; lineIndex++)
        {
            var text = block.Lines[lineIndex];
            if (text.Length == 0)
                continue;
            var lineWidth = Measure(text, block.Face, block.Size);
            var x = block.Align switch
            {
                PkPassTextAlignment.Center => block.X + ((block.Width - lineWidth) / 2),
                PkPassTextAlignment.Right => block.X + block.Width - lineWidth,
                _ => block.X,
            };
            var baseline = block.Y + (lineIndex * block.LineHeight) + (block.Size * 0.84f);
            foreach (var run in CanvasFonts.Layout(text, block.Face))
            {
                using var font = CadFonts.CreateFont(run.Typeface, block.Size);
                canvas.DrawText(run.Text, x, baseline, font, paint);
                x += (float)(run.Advance * block.Size);
            }
        }
    }

    public static bool IsRightToLeft(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (var rune in text.EnumerateRunes().Take(16))
        {
            if (rune.Value is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFEFC)
                return true;
            if (char.IsLetter((char)Math.Min(rune.Value, 0xFFFF)))
                return false;
        }
        return false;
    }
}
