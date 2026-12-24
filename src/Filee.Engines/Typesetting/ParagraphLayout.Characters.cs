// Text set as one character of its line (HTextObject), as 한글 sets it:
//
// - 덧말 (ruby): the main text as it is, the small text over or under it, half as high unless the file says otherwise.
//   The wider of the two is the character's width and the other goes along it: the main text in the middle, the small
//   one as its alignment says. The room over (or under) the main text makes the line taller. Both are runs of the line,
//   so vertical text stands their characters upright and the small text goes on the right, and a PDF's text has the main
//   text and then the small one.
// - 글자 겹치기: the characters over each other in one character's room; in a frame (a circle, a square ...), or side by
//   side in it, narrowed to fit. The frame is as wide as the text is high.
//
// The frames' sizes and the room in them are ours: not compared with a page printed by 한글.

using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Rendering;
using SkiaSharp;

namespace Filee.Engines.Typesetting;

internal sealed partial class ParagraphLayouter
{
    /// <summary>A text laid out on a line of its own from x = 0, its baseline at 0.</summary>
    private readonly record struct LaidText(IReadOnlyList<PlacedRun> Runs, IReadOnlyList<Decoration> Decorations, float Width)
    {
        public LaidText Moved(float x, float y) => this with
        {
            Runs = [.. Runs.Select(r => r with { Positions = [.. r.Positions.Select(p => new SKPoint(p.X + x, p.Y + y))] })],
            Decorations = [.. Decorations.Select(d => d with { Left = d.Left + x, Right = d.Right + x, Top = d.Top + y, Bottom = d.Bottom + y })],
        };
    }

    /// <summary>A text object laid out: its parts on the line's baseline from x = 0, its size, and its frame.</summary>
    private sealed record LaidTextObject(IReadOnlyList<LaidText> Parts, float Width, float Ascent, float Descent, Action<SKCanvas, SKPoint>? Frame = null);

    private readonly Dictionary<HTextObject, LaidTextObject> _textObjects = new(ReferenceEqualityComparer.Instance);

    private LaidTextObject Laid(HTextObject item)
    {
        if (_textObjects.TryGetValue(item, out var laid))
            return laid;
        if (_textObjects.Count > 10_000)
            _textObjects.Clear();
        return _textObjects[item] = item switch
        {
            HRuby ruby => Ruby(ruby),
            HCompose compose => Composed(compose),
            _ => new LaidTextObject([], 0, 0, 0),
        };
    }

    private LaidText Line(string text, HCharFormat format)
    {
        var paragraph = new HParagraph { Format = new HParaFormat(Align: HAlign.Left, Before: 0, After: 0), MarkFormat = format };
        paragraph.Inlines.Add(new HText(text.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' '), format));
        // Laid out while its paragraph is: the column stays that one's.
        var room = _equationRoom;
        var lines = Layout(paragraph, 100_000).Lines;
        _equationRoom = room;
        return lines is [var line, ..] ? new LaidText(line.Runs, line.Decorations, line.Width).Moved(-line.Left, 0) : new LaidText([], [], 0);
    }

    private static float Points(HCharFormat format) => (format.Size ?? 1000) / 100f;

    // ───────────────────────── Ruby ─────────────────────────

    private LaidTextObject Ruby(HRuby ruby)
    {
        var smallFormat = ruby.SmallFormat with { Size = ruby.SmallSize(ruby.Format.Size ?? 1000) };
        var (main, small) = (Line(ruby.Text, ruby.Format), Line(ruby.Small, smallFormat));
        var (size, smallSize) = (Points(ruby.Format), Points(smallFormat));
        var width = Math.Max(main.Width, small.Width);
        var left = (width - main.Width) / 2;
        // The small text's em box on the main text's, whose baseline is 85 % down as in every line of 한글's.
        var shift = ruby.Below
            ? (1 - HwpAscent) * size + HwpAscent * smallSize
            : -(ruby.Raise / 100f ?? HwpAscent * size + (1 - HwpAscent) * smallSize);
        return new LaidTextObject([main.Moved(left, 0), Along(small, width, ruby.Align).Moved(0, shift)], width,
            Math.Max(HwpAscent * size, HwpAscent * smallSize - shift), Math.Max((1 - HwpAscent) * size, (1 - HwpAscent) * smallSize + shift));
    }

    /// <summary><paramref name="small"/> along a width no less than its own.</summary>
    private static LaidText Along(LaidText small, float width, HRubyAlign align)
    {
        var room = width - small.Width;
        if (room <= 0 || align == HRubyAlign.Left)
            return small;
        if (align == HRubyAlign.Right)
            return small.Moved(room, 0);
        var clusters = small.Runs.Sum(r => r.Clusters.Distinct().Count());
        if (align == HRubyAlign.Center || clusters < 2)
            return small.Moved(room / 2, 0);

        var gap = room / (align == HRubyAlign.SpreadAround ? clusters : clusters - 1);
        var x = align == HRubyAlign.SpreadAround ? gap / 2 : 0;
        var runs = new List<PlacedRun>(small.Runs.Count);
        foreach (var run in small.Runs)
        {
            var positions = new SKPoint[run.Positions.Length];
            for (var g = 0; g < positions.Length; g++)
            {
                if (g > 0 && run.Clusters[g] != run.Clusters[g - 1])
                    x += gap;
                positions[g] = new SKPoint(run.Positions[g].X + x, run.Positions[g].Y);
            }
            x += gap;
            runs.Add(run with { Positions = positions });
        }
        return small with { Runs = runs, Decorations = [.. small.Decorations.Select(d => d with { Right = d.Right + room })] };
    }

    // ───────────────────────── Overlapping characters ─────────────────────────

    private LaidTextObject Composed(HCompose compose)
    {
        var em = Points(compose.Format);
        var framed = compose.Frame != HComposeFrame.None;
        var color = ParagraphText.Color(compose.Format.Color) ?? SKColors.Black;
        var size = Math.Max(1, em * compose.Scale / 100f);
        var characters = new List<LaidText>();
        foreach (var rune in compose.Text.EnumerateRunes())
        {
            var format = compose.Formats.ElementAtOrDefault(characters.Count) ?? compose.Format;
            // The lines and shades of the text belong to the character as a whole, which has none.
            format = format with { Size = (int)Math.Round(size * 100), Underline = false, Strike = false, Shade = null };
            if (compose.Reversed)
                format = format with { Color = "#FFFFFF" };
            characters.Add(Line(rune.ToString(), format));
        }

        var width = framed ? em : characters.Select(c => c.Width).DefaultIfEmpty(0).Max();
        // The frame goes about the middle of the em box; a triangle's room is below it.
        var (room, middle) = FrameRoom(compose.Frame, em);
        if (framed && !compose.Overlap)
        {
            var together = characters.Sum(c => c.Width);
            var narrow = together > room ? room / together : 1;
            var x = (width - together * narrow) / 2;
            for (var i = 0; i < characters.Count; i++)
            {
                var character = characters[i];
                characters[i] = (narrow < 1 ? Narrowed(character, narrow) : character).Moved(x, 0);
                x += character.Width * narrow;
            }
        }
        else
        {
            for (var i = 0; i < characters.Count; i++)
                characters[i] = characters[i].Moved((width - characters[i].Width) / 2, 0);
        }
        if (framed && Ink(characters.SelectMany(c => c.Runs)) is { IsEmpty: false } ink)
        {
            for (var i = 0; i < characters.Count; i++)
                characters[i] = characters[i].Moved(0, middle - ink.MidY);
        }
        return new LaidTextObject(characters, width, HwpAscent * em, (1 - HwpAscent) * em,
            framed ? (canvas, origin) => Frame(canvas, compose, origin, em, color) : null);
    }

    private static LaidText Narrowed(LaidText text, float scale) => text with
    {
        Runs = [.. text.Runs.Select(r => r with { ScaleX = r.ScaleX * scale, Positions = [.. r.Positions.Select(p => new SKPoint(p.X * scale, p.Y))] })],
        Width = text.Width * scale,
    };

    /// <summary>The middle of a frame <paramref name="em"/> high, from the baseline.</summary>
    private static float FrameMiddle(float em) => (0.5f - HwpAscent) * em;

    /// <summary>How wide the text in a frame may be, and where its middle is from the baseline.</summary>
    private static (float Width, float Middle) FrameRoom(HComposeFrame frame, float em) => frame switch
    {
        HComposeFrame.Rectangle or HComposeFrame.RoundedRectangle => (0.8f * em, FrameMiddle(em)),
        HComposeFrame.Triangle or HComposeFrame.RoundedTriangle or HComposeFrame.ThinRoundedTriangle => (0.46f * em, FrameMiddle(em) + 0.16f * em),
        HComposeFrame.Rhombus => (0.54f * em, FrameMiddle(em)),
        HComposeFrame.Light => (0.5f * em, FrameMiddle(em)),
        _ => (0.7f * em, FrameMiddle(em)),
    };

    /// <summary>Draws a frame as wide as it is high, its left end on the baseline at <paramref name="origin"/>.</summary>
    private static void Frame(SKCanvas canvas, HCompose compose, SKPoint origin, float em, SKColor color)
    {
        var line = em * (compose.Frame == HComposeFrame.ThinRoundedTriangle ? 0.025f : 0.045f);
        var inset = line / 2 + em * 0.02f;
        var (x, y) = (origin.X + em / 2, origin.Y + FrameMiddle(em));
        var area = new SKRect(x - em / 2 + inset, y - em / 2 + inset, x + em / 2 - inset, y + em / 2 - inset);
        using var path = new SKPath();
        switch (compose.Frame)
        {
            case HComposeFrame.Circle:
                path.AddOval(area);
                break;
            case HComposeFrame.Light:
                const int Rays = 12;
                path.AddCircle(x, y, area.Width * 0.36f);
                for (var i = 0; i < Rays; i++)
                {
                    var (sin, cos) = MathF.SinCos(MathF.Tau * i / Rays);
                    path.MoveTo(x + cos * area.Width * 0.42f, y + sin * area.Width * 0.42f);
                    path.LineTo(x + cos * area.Width * 0.5f, y + sin * area.Width * 0.5f);
                }
                break;
            case HComposeFrame.RoundedRectangle:
                path.AddRoundRect(area, em * 0.2f, em * 0.2f);
                break;
            case HComposeFrame.Rhombus:
                path.AddPoly([new(x, area.Top), new(area.Right, y), new(x, area.Bottom), new(area.Left, y)]);
                break;
            case HComposeFrame.Triangle or HComposeFrame.RoundedTriangle or HComposeFrame.ThinRoundedTriangle:
                path.AddPoly([new(x, area.Top), new(area.Right, area.Bottom), new(area.Left, area.Bottom)]);
                break;
            default:
                path.AddRect(area);
                break;
        }
        using var rounded = compose.Frame is HComposeFrame.RoundedTriangle or HComposeFrame.ThinRoundedTriangle ? SKPathEffect.CreateCorner(em * 0.2f) : null;
        using var paint = new SKPaint
        {
            Color = color,
            IsAntialias = true,
            Style = compose.Reversed ? SKPaintStyle.StrokeAndFill : SKPaintStyle.Stroke,
            StrokeWidth = line,
            StrokeJoin = SKStrokeJoin.Miter,
            PathEffect = rounded,
        };
        canvas.DrawPath(path, paint);
    }

    // ───────────────────────── On the line ─────────────────────────

    /// <summary>
    /// Puts a text object on its line at <paramref name="x"/>: its frame as an object under the text, its characters among
    /// the line's runs. False where it is drawn as an object instead (composed characters stand upright in vertical text).
    /// </summary>
    private bool PlaceText(HTextObject item, int position, float x, List<LineObject> objects, List<(int Start, PlacedRun Run)> runs,
        List<Decoration> fills, List<Decoration> strokes)
    {
        if (item is HCompose && UprightObjects)
            return false;
        var laid = Laid(item);
        if (laid.Frame is { } frame)
        {
            objects.Add(new LineObject(new SKRect(x, -laid.Ascent, x + laid.Width, laid.Descent),
                (page, area) => page.Draw(canvas => frame(canvas, new SKPoint(area.Left, area.Top + laid.Ascent)))));
        }
        foreach (var part in laid.Parts.Select(p => p.Moved(x, 0)))
        {
            runs.AddRange(part.Runs.Select(r => (position, r)));
            fills.AddRange(part.Decorations.Where(d => d.Kind == DecorationKind.Fill));
            strokes.AddRange(part.Decorations.Where(d => d.Kind != DecorationKind.Fill));
        }
        return true;
    }

    /// <summary>A text object drawn whole into its area.</summary>
    private Action<PageContent, SKRect> TextDrawing(HTextObject item)
    {
        var laid = Laid(item);
        return (page, area) =>
        {
            var origin = new SKPoint(area.Left + (area.Width - laid.Width) / 2, area.Top + laid.Ascent);
            if (laid.Frame is { } frame)
                page.Draw(canvas => frame(canvas, origin));
            foreach (var run in laid.Parts.SelectMany(p => p.Runs))
                page.DrawGlyphs(run.At(origin.X, origin.Y));
        };
    }
}
