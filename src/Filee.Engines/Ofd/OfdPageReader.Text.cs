// Text objects (GB/T 33190-2016 §11) as glyph runs: every character at the place TextCode gives it (X, Y and the
// DeltaX / DeltaY steps, "g n d" standing for n steps of d), turned by CharDirection and widened by HScale.
//
// Glyphs come from the embedded font: by the glyph numbers of CGTransform, else by the font's own cmap. Characters
// it has no glyph for, fonts that aren't embedded and embedded ones that are damaged are drawn with installed fonts
// (FontResolver: the font's name, else one of its script and style); glyph numbers mean nothing there, so those are
// left out. The runs keep the characters they stand for, so the text of a PDF can be searched and copied.
//
// Weight 600 and up and Italic are simulated when the font drawn with has no such face.

using System.Text;
using System.Xml.Linq;
using Filee.Engines.Rendering;
using Filee.Engines.Typesetting;
using Filee.Engines.Xps;
using SkiaSharp;

namespace Filee.Engines.Ofd;

internal sealed partial class OfdPageReader
{
    /// <summary>Font size (mm) of a text object that names none.</summary>
    private const float DefaultSize = 3.5f;

    /// <summary>A glyph to draw: its font, its place in the object's coordinates and the character it starts at.</summary>
    private readonly record struct Placed(PageFont Font, bool Bold, bool Italic, ushort Glyph, SKPoint At, int Character);

    private XpsNode? Text(XElement element, Style style, Scope scope, SKMatrix matrix, float alpha)
    {
        var size = Size(element);
        var area = SKRect.Create(size, size);
        XpsBrush? fill = null, stroke = null;
        if (Bool(OfdReader.Attr(element, "Fill"), true))
            fill = style.Color("FillColor") is { } inside ? Brush(inside, scope.ToPage, area) : new XpsSolidBrush(SKColors.Black);
        // The outline is clear without a colour; text that is outline only is then black, as writers mean it.
        if (Bool(OfdReader.Attr(element, "Stroke"), false))
            stroke = style.Color("StrokeColor") is { } line ? Brush(line, scope.ToPage, area) : fill is null ? new XpsSolidBrush(SKColors.Black) : null;
        var visible = alpha > 0 && (Shows(fill) || Shows(stroke));
        var runs = Runs(element, style, visible ? fill : new XpsSolidBrush(SKColors.White));
        if (runs.Count == 0)
            return null;
        if (!visible)
        {
            // Under everything, on the white page: only a search finds it.
            var hidden = new XpsCanvas { Transform = scope.ToPage };
            hidden.Children.AddRange(runs);
            Hidden.Add(hidden);
            return null;
        }
        var canvas = new XpsCanvas { Transform = matrix };
        foreach (var run in runs)
        {
            run.Opacity = alpha;
            if (fill is not null)
                canvas.Children.Add(run);
            if (stroke is null)
                continue;
            using var font = run.SkiaFont(run.Font.Typeface);
            var outlines = document.Track(XpsPainter.Outlines(run, font));
            outlines.Transform(run.Transform);
            Budget.Points(outlines.PointCount);
            canvas.Children.Add(new XpsPath
            {
                Data = document.Track(new XpsGeometry(outlines, outlines)),
                Stroke = stroke,
                StrokeStyle = style.Stroke(Budget.Limits.MaxDashes),
                Opacity = alpha,
            });
        }
        return canvas;
    }

    private static bool Shows(XpsBrush? brush) => brush is not (null or XpsSolidBrush { Color.Alpha: 0 });

    private static float Size(XElement element) =>
        OfdReader.Number(OfdReader.Attr(element, "Size")) is { } size and > 0 and < 10_000 ? (float)size : DefaultSize;

    /// <summary>The text object's glyph runs, in its coordinates.</summary>
    private List<XpsGlyphs> Runs(XElement element, Style style, XpsBrush? fill)
    {
        var size = Size(element);
        var resource = OfdReader.Attr(element, "Font") is { } id ? style.Resources.Font(id) : null;
        var embedded = resource is { Font: not null, Damaged: false } ? resource : null;
        if (resource is { Part: { } part } && embedded is null)
            document.Session.FontsReplaced.Add(part);
        var bold = OfdReader.Number(OfdReader.Attr(element, "Weight")) >= 600;
        var italic = Bool(OfdReader.Attr(element, "Italic"), false);
        var hscale = OfdReader.Number(OfdReader.Attr(element, "HScale")) is { } h and > 0.01 and < 100 ? (float)h : 1;
        var turn = (int)(OfdReader.Number(OfdReader.Attr(element, "CharDirection")) ?? 0);
        var reading = (int)(OfdReader.Number(OfdReader.Attr(element, "ReadDirection")) ?? 0);
        // Glyphs are drawn upright in the run's own frame, which the turn and the horizontal scale map to the object's.
        var frame = SKMatrix.CreateRotationDegrees(turn % 360).PreConcat(SKMatrix.CreateScale(hscale, 1));
        frame.TryInvert(out var toFrame);

        var runs = new List<XpsGlyphs>();
        var pen = new SKPoint();
        var transforms = new List<XElement>();
        var texts = OfdReader.Children(element, "TextCode").Take(2).Count();
        var before = 0;
        foreach (var child in element.Elements())
        {
            if (child.Name.LocalName == "CGTransform")
                transforms.Add(child);
            if (child.Name.LocalName != "TextCode")
                continue;
            var text = string.Concat(child.Value.Select(c => char.IsControl(c) ? ' ' : c));
            if (text.Length == 0)
                continue;
            // As many glyphs as characters, and the ones CGTransform adds.
            Budget.Points(text.Length);
            var glyphs = Place(child, text, transforms, before, size, resource, embedded, bold, italic, hscale, reading, ref pen);
            runs.AddRange(Build(glyphs, text, size, frame, toFrame, fill));
            if (embedded is not null)
                Note(embedded, glyphs);
            // Glyph maps written before each TextCode are its own; ones written before all count through them.
            if (texts > 1 && child.ElementsAfterSelf().Any(e => e.Name.LocalName == "CGTransform"))
                transforms.Clear();
            else
                before += text.Length;
        }
        return runs;
    }

    private void Note(OfdFont embedded, List<Placed> glyphs)
    {
        if (!EmbeddedGlyphs.TryGetValue(embedded, out var used))
            EmbeddedGlyphs[embedded] = used = [];
        foreach (var glyph in glyphs)
        {
            if (ReferenceEquals(glyph.Font, embedded.Font))
                used.Add(glyph.Glyph);
        }
    }

    private List<Placed> Place(XElement code, string text, List<XElement> transforms, int before, float size, OfdFont? resource, OfdFont? embedded,
        bool bold, bool italic, float hscale, int reading, ref SKPoint pen)
    {
        // Which glyphs each character draws: null = by the font's cmap, empty = none (part of a ligature).
        var mapped = embedded is null ? null : Mapped(text, transforms, before, embedded.Font!.Sfnt.GlyphCount);
        var chosen = new (PageFont Font, bool Bold, bool Italic, ushort[] Glyphs)?[text.Length];
        var missing = false;
        var face = embedded?.Face ?? default;
        for (var i = 0; i < text.Length && embedded is not null; i += Step(text, i))
        {
            var glyphs = mapped![i] ?? (embedded.Glyph(CodePoint(text, i)) is > 0 and var glyph ? [glyph] : null);
            if (glyphs is not null)
                chosen[i] = (embedded.Font!, bold && !face.Bold && !embedded.Bold, italic && !face.Italic && !embedded.Italic, glyphs);
            else if (!char.IsWhiteSpace(text[i]))
                missing = true;
        }
        if (missing || embedded is null)
            Installed(text, resource, bold, italic, chosen);

        var xs = Deltas(OfdReader.Attr(code, "DeltaX"), text.Length);
        var ys = Deltas(OfdReader.Attr(code, "DeltaY"), text.Length);
        var column = ys is not null && ys.Any(d => d != 0) && (xs is null || xs.All(d => d == 0));
        var at = new SKPoint(Coordinate(code, "X") ?? pen.X, Coordinate(code, "Y") ?? pen.Y);
        var placed = new List<Placed>(text.Length);
        var step = 0;
        for (var i = 0; i < text.Length; i += Step(text, i), step++)
        {
            float natural = 0;
            if (chosen[i] is { } use)
            {
                using var font = new SKFont(use.Font.Typeface, size) { Subpixel = true, Hinting = SKFontHinting.None, LinearMetrics = true };
                foreach (var (glyph, width) in use.Glyphs.Zip(font.GetGlyphWidths(use.Glyphs)))
                {
                    placed.Add(new Placed(use.Font, use.Bold, use.Italic, glyph, at + Along(reading, natural), i));
                    natural += width * hscale;
                }
            }
            else
            {
                natural = OfdReader.IsWide(text[i]) ? size : size / 2;
            }
            // A list shorter than the text goes on with its last step while the characters are as wide as the last it covers.
            float? dx = xs is null ? null
                : step < xs.Length ? xs[step]
                : xs[^1] > 0 && OfdReader.IsWide(text[i]) == OfdReader.IsWide(text[Math.Min(xs.Length - 1, text.Length - 1)]) ? xs[^1]
                : natural;
            at += column ? new SKPoint(0, step < ys!.Length ? ys[step] : size)
                : dx is { } x ? new SKPoint(x, ys is not null && step < ys.Length ? ys[step] : 0)
                : Along(reading, natural);
        }
        pen = at;
        return placed;
    }

    /// <summary>A step of <paramref name="length"/> in the reading direction (degrees clockwise from left to right).</summary>
    private static SKPoint Along(int direction, float length) => direction switch
    {
        90 => new SKPoint(0, length),
        180 => new SKPoint(-length, 0),
        270 => new SKPoint(0, -length),
        _ => new SKPoint(length, 0),
    };

    private static int Step(string text, int at) => char.IsSurrogatePair(text, at) ? 2 : 1;

    private static int CodePoint(string text, int at) => char.IsSurrogatePair(text, at) ? char.ConvertToUtf32(text, at) : text[at];

    private static float? Coordinate(XElement code, string name) => OfdReader.Number(OfdReader.Attr(code, name)) is { } value ? (float)value : null;

    /// <summary>Installed fonts for the characters of <paramref name="text"/> that have no glyphs yet.</summary>
    private void Installed(string text, OfdFont? resource, bool bold, bool italic, (PageFont Font, bool Bold, bool Italic, ushort[] Glyphs)?[] chosen)
    {
        var fonts = document.Session.Fonts;
        var style = FontStyle.From(bold || resource?.Bold == true, italic || resource?.Italic == true);
        if (fonts.Resolve(OfdReader.FontFamily(resource?.Name), style, FontSubstitution.Language(text)) is not { } primary)
            return;
        foreach (var run in fonts.Fallback(text, 0, text.Length, primary, style))
        {
            PageFont font;
            try
            {
                font = run.Font.Font;
            }
            catch (InvalidDataException)
            {
                continue; // an installed font Skia finds but Filee can't read
            }
            for (var i = run.Start; i < run.End; i += Step(text, i))
            {
                if (chosen[i] is null && font.Typeface.GetGlyph(CodePoint(text, i)) is var glyph && (glyph != 0 || !char.IsWhiteSpace(text[i])))
                    chosen[i] = (font, run.Font.SyntheticBold, run.Font.SyntheticItalic, [glyph]);
            }
        }
    }

    /// <summary>
    /// The glyphs CGTransform gives the characters of a TextCode that starts at character <paramref name="before"/> of the
    /// object. A group's glyphs belong to its characters one by one when there are as many of both; else the first
    /// character has the first of them, the last has what is left, and characters without a glyph draw nothing.
    /// </summary>
    private ushort[]?[] Mapped(string text, List<XElement> transforms, int before, int glyphCount)
    {
        var mapped = new ushort[]?[text.Length];
        foreach (var transform in transforms)
        {
            var first = Count(transform, "CodePosition", 0) - before;
            var codes = Math.Max(1, Count(transform, "CodeCount", 1));
            var count = Math.Max(1, Count(transform, "GlyphCount", 1));
            var glyphs = (OfdReader.Child(transform, "Glyphs")?.Value ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Take(count).Select(g => int.TryParse(g, out var number) && number > 0 && number < glyphCount ? (ushort)number : (ushort)0).ToArray();
            Budget.Points(glyphs.Length);
            if (glyphs.Length == 0)
                continue;
            // Glyph 0 is the missing glyph: the character is looked up instead.
            for (var i = Math.Max(0, -first); i < codes && first + i < text.Length; i++)
            {
                if (i < glyphs.Length && i < codes - 1 || glyphs.Length <= codes)
                    mapped[first + i] = i < glyphs.Length ? glyphs[i] == 0 ? null : [glyphs[i]] : [];
                else
                    mapped[first + i] = [.. glyphs[Math.Min(i, glyphs.Length)..].Where(g => g != 0)];
            }
        }
        return mapped;
    }

    private static int Count(XElement element, string name, int other) =>
        OfdReader.Number(OfdReader.Attr(element, name)) is { } value and >= 0 and <= 1_000_000 ? (int)value : other;

    /// <summary>DeltaX / DeltaY, at most <paramref name="count"/> steps (a huge repeat count allocates no more than the text needs).</summary>
    private static float[]? Deltas(string? value, int count) => OfdReader.Deltas(value, count) is { } deltas ? [.. deltas.Select(d => (float)d)] : null;

    /// <summary>Runs of glyphs that share a font, as glyph runs in <paramref name="frame"/>.</summary>
    private static IEnumerable<XpsGlyphs> Build(List<Placed> glyphs, string text, float size, SKMatrix frame, SKMatrix toFrame, XpsBrush? fill)
    {
        for (var start = 0; start < glyphs.Count;)
        {
            var first = glyphs[start];
            var end = start + 1;
            while (end < glyphs.Count && ReferenceEquals(glyphs[end].Font, first.Font) && glyphs[end].Bold == first.Bold && glyphs[end].Italic == first.Italic)
                end++;
            var run = glyphs.GetRange(start, end - start);
            // The run's text goes from its first character to the next run's, so characters without a glyph stay in it.
            var from = start == 0 ? 0 : first.Character;
            var to = end < glyphs.Count ? glyphs[end].Character : text.Length;
            yield return new XpsGlyphs
            {
                Font = first.Font,
                Size = size,
                Glyphs = [.. run.Select(g => g.Glyph)],
                Positions = [.. run.Select(g => toFrame.MapPoint(g.At))],
                Text = text[from..Math.Max(from, to)],
                Clusters = [.. run.Select(g => g.Character - from)],
                Fill = fill,
                Bold = first.Bold,
                Italic = first.Italic,
                ItalicSkew = GlyphRun.SyntheticSlant,
                Transform = frame,
            };
            start = end;
        }
    }
}
