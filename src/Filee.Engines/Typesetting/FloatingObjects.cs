// Floating objects for the layout engine (built-in engines board item "Layout engine: floating objects"): pictures, shapes
// and text boxes that have an anchor (HAnchor) instead of a place on a line. The page composer finds them in the
// paragraph that holds them (Of), places them where the paragraph starts (Place) and draws them when the page is done,
// behind the text or in front of it (Draw).
//
// Placement, as 한글 places them (measured on 한글's own PDFs of written test files):
// - Horizontally against the paper (PAPER), the text area between the margins (PAGE), the column (COLUMN) or the
//   paragraph within its indents (PARA): LEFT puts the object's left edge the offset right of the reference's left
//   edge, RIGHT its right edge the offset left of the reference's right edge, CENTER its centre the offset right of the
//   reference's centre. INSIDE and OUTSIDE are the binding side and the other one (odd pages bind on the left).
// - Vertically against the paper (PAPER), the body between the header and footer areas (PAGE), the same way down from
//   the top, up from the bottom or from the centre; or against the paragraph (PARA): the offset down from the top of
//   its first line, whatever the alignment, never above it.
//
// Drawing: pictures with their crop inside their inner margin, under their outline (EMF / WMF as vector drawing); rectangles (rounded by their corner ratio), ellipses, lines, open paths (bent and curved
// connectors), polygons, curves and arcs with their fill (a colour or a linear gradient) and outline (solid, dashed, dotted, dash-dot or double, at its
// width; lines, open paths, curves and arcs with their arrowheads, LineArrows), rotated and mirrored about their centre; text boxes as their shape with their paragraphs and tables inside
// their padding, at the top, middle or bottom, turned with the box (not mirrored); vertical text in a box is turned
// into it (VerticalText). SmartArt (HImage.Drawing) is drawn by the slide renderer, scaled into its box. Curves go smoothly through their
// points; arcs run counterclockwise from their first axis point to the second. WordArt (Word's watermarks) is a text
// box whose text is stretched over the box and see-through (HTextArt). Pictures take their colour changes (washout,
// grey scale, black and white, transparency); their other effects (shadow, glow, soft edge, reflection) are left out.
// A caption goes its gap below, above or beside the object (as wide as the object, or its own width beside it).
//
// Text wrap: lines on 한글's stored layout already leave the room 한글 left for the objects beside or above them. Lines
// laid out anew go around them (Room): below an object text goes above and below (TOP_AND_BOTTOM), and
// beside one it goes around (SQUARE; Word's tight and through wraps too) on both sides, its left or right side only or
// its wider side (TextFlow), a row of text taking a part in each stretch. Each keeps its distance from the text (its
// outer margin: 한글 outMargin, Word distT / distB / distL / distR); a tight or through wrap's polygon narrows a line
// to the outline's width at the line's height. Objects behind or in front of the text leave it as it is.
//
// Pictures are decoded only when their codec reports at most DocumentLimits.MaxPicturePixels (Image), also those whose
// header PictureSize can't read (an ICO or other container holding a larger picture).

using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Metafiles;
using Filee.Engines.Rendering;
using SkiaSharp;

namespace Filee.Engines.Typesetting;

/// <summary>
/// Stacks a paragraph list's blocks in a column <paramref name="width"/> wide (TableLayout.Stack), its text running as
/// <paramref name="flow"/> says (a text box's own direction), or as the text around it when null.
/// </summary>
internal delegate List<Piece> BlockStack(IReadOnlyList<HBlock> blocks, float width, HTextFlow? flow = null);

/// <summary>The areas an anchor can be relative to, in points on the page.</summary>
/// <param name="Paper">The whole sheet.</param>
/// <param name="Page">The text area: between the margins across, the body down.</param>
/// <param name="Column">The column the anchoring paragraph is in, as high as the body.</param>
/// <param name="Paragraph">The anchoring paragraph within its indents, from the top of its first line.</param>
/// <param name="Odd">An odd page (bound on its left side).</param>
internal readonly record struct AnchorFrame(SKRect Paper, SKRect Page, SKRect Column, SKRect Paragraph, bool Odd);

/// <summary>A floating object placed on its page.</summary>
/// <param name="Wrap">How text goes around it (HAnchor.Wrap).</param>
/// <param name="Order">Its z-order (higher in front).</param>
/// <param name="Sequence">Its place in the document, for objects of one z-order.</param>
internal sealed record PlacedObject(HInline Object, SKRect Area, string Wrap, int Order, int Sequence)
{
    private const float Epsilon = 0.01f;

    public bool Behind => Wrap == "BEHIND_TEXT";

    /// <summary>The sides of it text goes on (HAnchor.TextFlow).</summary>
    public string Flow { get; init; } = "BOTH_SIDES";

    /// <summary>The distance it keeps from the text around it on each side, in points.</summary>
    public SKRect Distance { get; init; }

    /// <summary>Its wrap polygon on the page (HAnchor.WrapPolygon), or null.</summary>
    public SKPoint[]? Outline { get; init; }

    private SKRect? _bounds;

    /// <summary>The room it keeps text out of: its outline's box (else its area) with its distance around it.</summary>
    public SKRect Bounds => _bounds ??= Room();

    private SKRect Room()
    {
        var box = Area;
        if (Outline is { Length: > 0 } outline)
            box = new SKRect(outline.Min(p => p.X), outline.Min(p => p.Y), outline.Max(p => p.X), outline.Max(p => p.Y));
        return new SKRect(box.Left - Distance.Left, box.Top - Distance.Top, box.Right + Distance.Right, box.Bottom + Distance.Bottom);
    }

    /// <summary>
    /// How far across the object keeps text out of the band from <paramref name="top"/> to <paramref name="bottom"/>:
    /// its bounds' sides, or with an outline the outline's widest part in the band (its distance added); null when the
    /// band passes above or below it.
    /// </summary>
    public (float Left, float Right)? Across(float top, float bottom)
    {
        var bounds = Bounds;
        if (bounds.Top >= bottom - Epsilon || bounds.Bottom <= top + Epsilon)
            return null;
        if (Outline is not { Length: >= 3 } outline)
            return (bounds.Left, bounds.Right);
        // The outline's edges clipped to the band, widened by the distance above and below the object.
        var (from, to) = (top - Distance.Bottom, bottom + Distance.Top);
        var (left, right) = (float.PositiveInfinity, float.NegativeInfinity);
        for (var i = 0; i < outline.Length; i++)
        {
            var (a, b) = (outline[i], outline[(i + 1) % outline.Length]);
            if (Math.Max(a.Y, b.Y) < from || Math.Min(a.Y, b.Y) > to)
                continue;
            float x0 = a.X, x1 = b.X;
            if (Math.Abs(b.Y - a.Y) > Epsilon)
            {
                var t0 = Math.Clamp((from - a.Y) / (b.Y - a.Y), 0, 1);
                var t1 = Math.Clamp((to - a.Y) / (b.Y - a.Y), 0, 1);
                (x0, x1) = (a.X + (b.X - a.X) * t0, a.X + (b.X - a.X) * t1);
            }
            (left, right) = (Math.Min(left, Math.Min(x0, x1)), Math.Max(right, Math.Max(x0, x1)));
        }
        return left <= right ? (left - Distance.Left, right + Distance.Right) : null;
    }
}

/// <summary>The rows of a Word floating table (all, or its part on one page), placed as a floating object.</summary>
internal sealed class FloatingTable(IReadOnlyList<RowBox> rows) : HObject
{
    public IReadOnlyList<RowBox> Rows { get; } = rows;
}

internal static class FloatingObjects
{
    /// <summary>The objects of a paragraph that float (have an anchor), links' content included, in order.</summary>
    public static IEnumerable<(HInline Object, HAnchor Anchor)> Of(HParagraph paragraph) => Of(paragraph.Inlines);

    private static IEnumerable<(HInline, HAnchor)> Of(IEnumerable<HInline> inlines)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case HImage { Anchor: { } anchor }:
                    yield return (inline, anchor);
                    break;
                case HShape { Anchor: { } anchor }:
                    yield return (inline, anchor);
                    break;
                case HTextBox { Anchor: { } anchor }:
                    yield return (inline, anchor);
                    break;
                case HLink link:
                    foreach (var inner in Of(link.Content))
                        yield return inner;
                    break;
            }
        }
    }

    /// <summary>An object's size in points; null for a picture whose size can't be known.</summary>
    public static (float Width, float Height)? Size(HInline item) => item switch
    {
        HImage picture => ParagraphText.PictureSize(picture),
        HShape shape => (shape.Width / 100f, shape.Height / 100f),
        HTextBox box => (box.Width / 100f, box.Height / 100f),
        _ => null,
    };

    /// <summary>
    /// Pieces drawing the floating objects of a paragraph in a paragraph list (a table cell, a header or footer, a text
    /// box) whose first line starts at <paramref name="top"/>: placed against the list (its width as the column, the
    /// paragraph within its indents) or, given a <paramref name="frame"/>, against the paper or the page. Each comes
    /// with its z-order and whether it lies behind the text. In a list written vertically (<paramref name="flow"/>: a
    /// cell or a text box written so, or one on a page written so) an object stands upright, as on such a page: placed
    /// with its sides swapped in the list laid out across, and drawn at its own size turned back a quarter about that
    /// place's middle, so it is upright once the list is turned into place.
    /// </summary>
    public static IEnumerable<(int Order, Piece Piece, bool Behind)> Pieces(HParagraph paragraph, float top, float width, AnchorFrame? frame,
        BlockStack stack, HTextFlow flow = HTextFlow.Horizontal)
    {
        var upright = flow is HTextFlow.Vertical or HTextFlow.Stacked or HTextFlow.Up or HTextFlow.Down;
        var list = new SKRect(0, 0, width, 0);
        var local = new AnchorFrame(list, list, list,
            new SKRect((paragraph.Format.Left ?? 0) / 100f, 0, width - (paragraph.Format.Right ?? 0) / 100f, 0), frame?.Odd ?? true);
        foreach (var (item, anchor) in Of(paragraph))
        {
            if (Size(item) is not var (ownWidth, ownHeight))
                continue;
            var (w, h) = upright ? (ownHeight, ownWidth) : (ownWidth, ownHeight);
            var inList = Place(anchor, w, h, local);
            var onPage = frame is { } f ? Place(anchor, w, h, f) : inList;
            var pageX = frame is not null && anchor.HorizontalRelativeTo is "PAPER" or "PAGE";
            var pageY = frame is not null && anchor.VerticalRelativeTo is "PAPER" or "PAGE";
            // An object placed at its paragraph moves with the text and stays in the list: a cell grows to hold it and
            // a text box centres it with the text (as 한글 does, whatever the wrap).
            var room = pageY ? 0 : Math.Max(0, inList.Bottom);
            var piece = new Piece(top, room, (page, x, y) =>
            {
                var (left, upper) = (pageX ? onPage.Left : x + inList.Left, pageY ? onPage.Top : y + inList.Top);
                var area = new SKRect(left, upper, left + w, upper + h);
                if (!upright)
                {
                    Draw(page, item, area, stack);
                    return;
                }
                var layer = new PageContent(page.Width, page.Height);
                Draw(layer, item, SKRect.Create(area.MidX - h / 2, area.MidY - w / 2, h, w), stack);
                page.Add(layer, SKMatrix.CreateRotationDegrees(flow == HTextFlow.Up ? 90 : -90, area.MidX, area.MidY));
            });
            yield return (ZOrder(item), piece, anchor.Wrap == "BEHIND_TEXT");
        }
    }

    /// <summary>An object placed at <paramref name="area"/> on its page by its anchor, with what text wrap needs of it.</summary>
    public static PlacedObject Placed(HInline item, HAnchor anchor, SKRect area, int sequence)
    {
        var margin = item is HObject floating ? floating.OuterMargin : default;
        static float Points(int hwpunit) => Math.Max(0, hwpunit / 100f);
        SKPoint[]? outline = null;
        if (anchor is { Wrap: "SQUARE", WrapPolygon: { Count: >= 3 } polygon })
            outline = [.. polygon.Select(p => new SKPoint(area.Left + (float)p.X * area.Width, area.Top + (float)p.Y * area.Height))];
        return new PlacedObject(item, area, anchor.Wrap, ZOrder(item), sequence)
        {
            Flow = anchor.TextFlow,
            Distance = new SKRect(Points(margin.Left), Points(margin.Top), Points(margin.Right), Points(margin.Bottom)),
            Outline = outline,
        };
    }

    /// <summary>
    /// The stretches between <paramref name="left"/> and <paramref name="right"/>, left to right, that a line from
    /// <paramref name="top"/> down <paramref name="height"/> has beside the objects text goes around beside them
    /// (SQUARE), on the sides each lets text go: both, its left or right only, or its wider side within the edges.
    /// Null when none of them is beside the line.
    /// </summary>
    /// <param name="objects">Objects by the top of their bounds (others are passed over).</param>
    /// <param name="below">Where the first of the objects beside the line ends (its bounds' bottom).</param>
    public static List<(float Start, float End)>? Beside(IReadOnlyList<PlacedObject> objects, float left, float right, float top, float height,
        out float below)
    {
        below = float.PositiveInfinity;
        List<(float Start, float End)>? spans = null;
        foreach (var item in objects)
        {
            if (item.Bounds.Top >= top + height - Epsilon)
                break;
            if (item.Wrap != "SQUARE" || item.Across(top, top + height) is not var (start, end) || end <= left + Epsilon || start >= right - Epsilon)
                continue;
            spans ??= [(left, right)];
            below = Math.Min(below, item.Bounds.Bottom);
            var (cutFrom, cutTo) = item.Flow switch
            {
                "LEFT_ONLY" => (start, float.PositiveInfinity),
                "RIGHT_ONLY" => (float.NegativeInfinity, end),
                "LARGEST_ONLY" => start - left >= right - end ? (start, float.PositiveInfinity) : (float.NegativeInfinity, end),
                _ => (start, end),
            };
            for (var i = spans.Count - 1; i >= 0; i--)
            {
                var (from, to) = spans[i];
                if (cutTo <= from || cutFrom >= to)
                    continue;
                spans.RemoveAt(i);
                if (cutTo < to)
                    spans.Insert(i, (cutTo, to));
                if (cutFrom > from)
                    spans.Insert(i, (from, cutFrom));
            }
        }
        return spans;
    }

    /// <summary>The narrowest stretch beside an object a line's text goes in, in points; narrower ones stay empty.</summary>
    private const float NarrowestSpan = 18;

    /// <summary>
    /// Where a line laid out anew from <paramref name="top"/> goes and the stretches of the page across (left to right)
    /// its text goes in there, between the column's edges and beside the objects text goes around; null stretches
    /// for the whole column. The line goes below the objects text goes above and below, and further down past
    /// objects beside it until a stretch is at least <see cref="NarrowestSpan"/> wide, and wide enough for the
    /// picture or other object the line starts with: one too wide for every stretch goes below what is beside it
    /// instead of over it. (No document says what Word and 한글 do with it; text can break, an object can't.)
    /// </summary>
    /// <param name="objects">The objects that reach into the column, by the top of their bounds.</param>
    public static (float Top, List<(float Start, float End)>? Spans) Room(List<PlacedObject> objects, float left, float right, float top, float height,
        LineNeed? need, LayoutGuard? guard)
    {
        if (objects.Count == 0)
            return (top, null);
        // Each round moves the line below one more object at least.
        for (var round = 1; ; round++)
        {
            if (round % 64 == 0)
                guard?.Paragraph();
            top = AboveAndBelow(objects, top, height);
            var spans = Beside(objects, left, right, top, height, out var below);
            if (spans is null)
                return (top, null);
            spans.RemoveAll(s => s.End - s.Start < NarrowestSpan);
            var wide = spans.Count > 0 && (need is not { } room || spans.Any(s => room.Fits(s.Start - left, s.End - left, right - left)));
            if (wide || below <= top + Epsilon)
                return (top, spans.Count > 0 ? spans : null);
            top = below;
        }
    }

    /// <summary>Where a line from <paramref name="top"/> goes below the objects text goes above and below.</summary>
    private static float AboveAndBelow(List<PlacedObject> objects, float top, float height)
    {
        // From the top down, so one pass moves the line below all of them; the next only confirms it.
        var moved = true;
        while (moved)
        {
            moved = false;
            foreach (var item in objects)
            {
                if (item.Bounds.Top >= top + height - Epsilon)
                    break;
                if (item.Wrap == "TOP_AND_BOTTOM" && item.Bounds.Bottom > top + Epsilon)
                {
                    top = item.Bounds.Bottom;
                    moved = true;
                }
            }
        }
        return top;
    }

    private const float Epsilon = 0.01f;

    /// <summary>An object's z-order (higher in front); 0 when it has none.</summary>
    public static int ZOrder(HInline item) => item switch
    {
        HImage { ZOrder: { } z } => z,
        HShape { ZOrder: { } z } => z,
        HTextBox { ZOrder: { } z } => z,
        _ => 0,
    };

    /// <summary>Where an object <paramref name="width"/> × <paramref name="height"/> goes by its anchor.</summary>
    public static SKRect Place(HAnchor anchor, float width, float height, AnchorFrame frame)
    {
        var across = anchor.HorizontalRelativeTo switch
        {
            "PAPER" => frame.Paper,
            "PAGE" => frame.Page,
            "PARA" => frame.Paragraph,
            _ => frame.Column,
        };
        var x = Aligned(Side(anchor.HorizontalAlign, frame.Odd), across.Left, across.Right, width, anchor.HorizontalOffset / 100f);
        float y;
        if (anchor.VerticalRelativeTo is "PAPER" or "PAGE")
        {
            var down = anchor.VerticalRelativeTo == "PAPER" ? frame.Paper : frame.Page;
            y = Aligned(anchor.VerticalAlign switch
            {
                "BOTTOM" or "OUTSIDE" => "RIGHT",
                "CENTER" => "CENTER",
                _ => "LEFT",
            }, down.Top, down.Bottom, height, anchor.VerticalOffset / 100f);
        }
        else
        {
            y = frame.Paragraph.Top + Math.Max(0, anchor.VerticalOffset / 100f);
        }
        return new SKRect(x, y, x + width, y + height);
    }

    /// <summary>INSIDE and OUTSIDE as the side they are on a page: odd pages bind on the left.</summary>
    private static string Side(string align, bool odd) => align switch
    {
        "INSIDE" => odd ? "LEFT" : "RIGHT",
        "OUTSIDE" => odd ? "RIGHT" : "LEFT",
        _ => align,
    };

    private static float Aligned(string align, float start, float end, float size, float offset) => align switch
    {
        "RIGHT" => end - size - offset,
        "CENTER" => (start + end - size) / 2 + offset,
        _ => start + offset,
    };

    /// <summary>
    /// Draws an object into <paramref name="area"/>; a text box's blocks are stacked by <paramref name="stack"/> (the
    /// blocks and the width they take).
    /// </summary>
    public static void Draw(PageContent page, HInline item, SKRect area, BlockStack stack)
    {
        switch (item)
        {
            case HImage { Chart: { } chart } picture:
                {
                    // Drawn as vectors with its text as text; the picture beside it is for the writers.
                    var margin = picture.Margin;
                    using var fonts = new ChartFonts();
                    ChartDrawer.Draw(page, chart, new SKRect(area.Left + margin.Left / 100f, area.Top + margin.Top / 100f,
                        area.Right - margin.Right / 100f, area.Bottom - margin.Bottom / 100f), fonts);
                    break;
                }
            case HImage { Drawing: { Slides: [var slide] } deck } picture:
                {
                    // Vectors and text from the slide renderer, scaled into the object's box (turned with it). The
                    // renderer is not disposed: the pictures it decoded are drawn when the page is written.
                    using var shaper = new Shaper();
                    var renderer = new Slides.SlideRenderer(new FontResolver(), shaper);
                    var drawn = renderer.Render(deck, slide, withBackground: false);
                    var matrix = SKMatrix.CreateTranslation(area.Left, area.Top)
                        .PreConcat(SKMatrix.CreateScale(area.Width / Math.Max(1, deck.Width), area.Height / Math.Max(1, deck.Height)));
                    if (picture.Transform is { Rotation: not 0 } turned)
                        matrix = SKMatrix.CreateRotationDegrees((float)turned.Rotation, area.MidX, area.MidY).PreConcat(matrix);
                    page.Add(drawn, matrix);
                    break;
                }
            case HImage picture:
                page.Draw(canvas => Transformed(canvas, picture.Transform, area, () =>
                {
                    var margin = picture.Margin;
                    Picture(canvas, picture, new SKRect(area.Left + margin.Left / 100f, area.Top + margin.Top / 100f,
                        area.Right - margin.Right / 100f, area.Bottom - margin.Bottom / 100f));
                    using var outline = new SKPath();
                    outline.AddRect(area);
                    Stroke(canvas, picture.Line, outline);
                }));
                break;
            case HShape shape:
                page.Draw(canvas => Transformed(canvas, shape.Transform, area, () => Shape(canvas, shape.Kind, shape.Geometry, shape.CornerRatio,
                    shape.Fill, shape.Gradient, shape.Line, area, shape.FlipHorizontal, shape.FlipVertical, shape.Head, shape.Tail)));
                break;
            case HTextBox box:
                page.Draw(canvas => Transformed(canvas, box.Transform, area, () => Shape(canvas, box.Shape, box.Geometry, box.CornerRatio,
                    box.Fill, box.Gradient, box.Line, area, false, false, box.Head, box.Tail)));
                TextBoxText(page, box, area, stack);
                break;
        }
        if (item is HObject { Caption: { } caption })
            Caption(page, caption, area, stack);
    }

    /// <summary>
    /// Draws a text box's paragraphs inside its padding, turned with the box about its centre. WordArt that fits its box
    /// is laid out with room for its lines whatever their length, then stretched so the lines' width and height fill the
    /// box; WordArt's text is as see-through as its fill.
    /// </summary>
    private static void TextBoxText(PageContent page, HTextBox box, SKRect area, BlockStack stack)
    {
        var padding = box.Padding;
        var inner = new SKRect(area.Left + padding.Left / 100f, area.Top + padding.Top / 100f,
            area.Right - padding.Right / 100f, area.Bottom - padding.Bottom / 100f);
        var art = box.TextArt;
        var fit = art is { Fit: true };
        if (box.TextFlow != HTextFlow.Horizontal && !fit)
        {
            // Vertical text: lines as long as the box is high, turned into it (turned with the box too).
            var length = Math.Max(1, inner.Height);
            var vertical = VerticalText.Turned(stack(box.Blocks, length, box.TextFlow), box.TextFlow, Math.Max(0, inner.Width), length, box.VerticalAlign);
            var layer = new PageContent(page.Width, page.Height);
            vertical.Draw(layer, inner.Left, inner.Top);
            if (art is { Opacity: < 1 } faded)
                layer = Faded(layer, faded.Opacity);
            page.Add(layer, box.Transform is { Rotation: not 0 } rotation
                ? SKMatrix.CreateRotationDegrees((float)rotation.Rotation, area.MidX, area.MidY)
                : SKMatrix.Identity);
            return;
        }
        var pieces = stack(box.Blocks, fit ? Math.Max(inner.Width, ArtWidth) : Math.Max(1, inner.Width));
        var height = pieces.Count == 0 ? 0 : pieces.Max(p => p.Top + p.Height - p.Below);
        var top = inner.Top + box.VerticalAlign switch
        {
            HVerticalAlign.Center => Math.Max(0, (inner.Height - height) / 2),
            HVerticalAlign.Bottom => Math.Max(0, inner.Height - height),
            _ => 0,
        };
        var text = new PageContent(page.Width, page.Height);
        var rows = new List<TextRow>();
        foreach (var piece in pieces)
        {
            var start = text.Items.Count;
            piece.Draw(text, inner.Left, top + piece.Top);
            if (art?.Warp is not null)
                rows.Add(Row(text, start, inner.Left, Math.Max(inner.Width, ArtWidth), top + piece.Top + piece.Height));
        }
        var matrix = SKMatrix.Identity;
        if (art is { Ink: true } && inner is { Width: > 0, Height: > 0 })
        {
            text = TextArt(text, rows, art, inner);
        }
        else if (fit && pieces.Count > 0 && Across(text) is var (left, right))
        {
            var (upper, lower) = (top + pieces.Min(p => p.Top), top + height);
            if (right - left > 0.01f && lower - upper > 0.01f)
            {
                matrix = SKMatrix.CreateTranslation(inner.Left, inner.Top)
                    .PreConcat(SKMatrix.CreateScale(inner.Width / (right - left), inner.Height / (lower - upper)))
                    .PreConcat(SKMatrix.CreateTranslation(-left, -upper));
            }
        }
        if (box.Transform is { Rotation: not 0 } turned)
            matrix = SKMatrix.CreateRotationDegrees((float)turned.Rotation, area.MidX, area.MidY).PreConcat(matrix);
        if (art is { Opacity: < 1 } seeThrough)
            text = Faded(text, seeThrough.Opacity);
        page.Add(text, matrix);
    }

    /// <summary>A line of text art to be bent: the items from <paramref name="start"/> on, laid out in <paramref name="width"/> from <paramref name="left"/>.</summary>
    /// <param name="bottom">Of the line, for one without letters.</param>
    private static TextRow Row(PageContent text, int start, float left, float width, float bottom)
    {
        var line = new PageContent(text.Width, text.Height);
        foreach (var item in text.Items.Skip(start))
            line.Add(item);
        if (Across(line) is not var (from, to))
            return new TextRow(text.Items.Count, 0, left, 0, bottom);
        var baseline = line.Items.OfType<GlyphItem>().First(i => i.Run.Glyphs.Length > 0).Run.Positions[0].Y;
        // How it is aligned shows in how the room it leaves is divided.
        var share = width - (to - from) is > 0.01f and var spare ? Math.Clamp((from - left) / spare, 0, 1) : 0;
        return new TextRow(text.Items.Count, share, from, to - from, baseline);
    }

    /// <summary>
    /// Text art (한글 글맵시, bent WordArt) in <paramref name="area"/>: the outlines of its glyphs stretched over it, bent
    /// into its shape and drawn with its colours, its line and, below, its shadow. The glyphs themselves stay in the page
    /// too, all but transparent, so that the PDF has the text; text art that is nothing but its text in one colour is drawn
    /// with them.
    /// </summary>
    private static PageContent TextArt(PageContent layer, IReadOnlyList<TextRow> rows, HTextArt art, SKRect area)
    {
        var result = new PageContent(layer.Width, layer.Height);
        var bent = art.Warp is { } warp ? TextArtBend.Bend(layer, rows, warp, area) : null;
        if (bent is null)
        {
            List<GlyphItem> glyphs = [.. layer.Items.OfType<GlyphItem>()];
            List<SKPath?> outlines = [.. glyphs.Select(i => MetafileWriter.Outlines(i.Run))];
            if (TextWarp.Ink(glyphs, outlines, spaces: false) is not { } ink)
                return result;
            var stretch = SKMatrix.CreateTranslation(area.Left, area.Top)
                .PreConcat(SKMatrix.CreateScale(area.Width / ink.Width, area.Height / ink.Height))
                .PreConcat(SKMatrix.CreateTranslation(-ink.Left, -ink.Top));
            if (art is { Gradient: null, Hollow: false, Shadow: null, Line.Style: HBorderStyle.None })
            {
                result.Add(layer, stretch);
                return result;
            }
            bent = new BentText([], []);
            for (var i = 0; i < glyphs.Count; i++)
            {
                using var outline = outlines[i]!;
                outline.Transform(stretch);
                bent.Add(outline, glyphs[i].Run.Color);
                bent.Letters.Add(TextWarp.Moved(glyphs[i].Run, stretch));
            }
        }
        var shapes = bent.Shapes;
        if (art.Shadow is { } shadow && ParagraphText.Color(shadow.Color) is { } dark)
        {
            var (x, y) = ((float)(shadow.X / 100 * area.Width), (float)(shadow.Y / 100 * area.Height));
            // Joined to the text: copies half a point apart, fewer of a long text.
            var most = Math.Clamp(200_000 / Math.Max(1, shapes.Sum(p => p.Path.PointCount)), 1, 40);
            var copies = shadow.Joined ? (int)Math.Clamp(Math.Max(Math.Abs(x), Math.Abs(y)) * 2, 1, most) : 1;
            result.Draw(canvas =>
            {
                for (var i = copies; i > 0; i--)
                {
                    canvas.Save();
                    canvas.Translate(x * i / copies, y * i / copies);
                    foreach (var (path, _) in shapes)
                    {
                        if (!art.Hollow)
                        {
                            using var paint = new SKPaint { Color = dark, IsAntialias = true };
                            canvas.DrawPath(path, paint);
                        }
                        Stroke(canvas, art.Line with { Color = shadow.Color }, path);
                    }
                    canvas.Restore();
                }
            });
        }
        foreach (var letter in bent.Letters)
            result.Add(new GlyphItem(letter with { Color = letter.Color.WithAlpha(1) }));
        result.Draw(canvas =>
        {
            foreach (var (path, color) in shapes)
            {
                if (!art.Hollow)
                {
                    using var shader = art.Gradient is null ? null : Gradient(art.Gradient, area);
                    using var paint = new SKPaint { Color = color, IsAntialias = true, Shader = shader };
                    canvas.DrawPath(path, paint);
                }
                Stroke(canvas, art.Line, path);
            }
        });
        return result;
    }

    /// <summary>The width WordArt that fits its box is laid out in, so that none of its lines wrap.</summary>
    private const float ArtWidth = 20000;

    /// <summary>How far the glyphs drawn on <paramref name="layer"/> reach across (with their advances); null for none.</summary>
    private static (float Left, float Right)? Across(PageContent layer)
    {
        var (left, right) = (float.MaxValue, float.MinValue);
        foreach (var item in layer.Items)
        {
            if (item is not GlyphItem { Run: { Glyphs.Length: > 0 } run })
                continue;
            using var font = new SKFont(run.Font.Typeface, run.Size) { ScaleX = run.ScaleX, LinearMetrics = true, Subpixel = true };
            var widths = font.GetGlyphWidths(run.Glyphs);
            for (var i = 0; i < run.Glyphs.Length; i++)
            {
                left = Math.Min(left, run.Positions[i].X);
                right = Math.Max(right, run.Positions[i].X + widths[i]);
            }
        }
        return left < right ? (left, right) : null;
    }

    /// <summary><paramref name="layer"/> drawn <paramref name="opacity"/> (0..1) opaque: its glyphs' colour and its other drawing.</summary>
    private static PageContent Faded(PageContent layer, double opacity)
    {
        var alpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);
        var faded = new PageContent(layer.Width, layer.Height);
        foreach (var item in layer.Items)
        {
            switch (item)
            {
                case GlyphItem { Run: var run }:
                    faded.DrawGlyphs(run with { Color = run.Color.WithAlpha((byte)Math.Max(run.Color.Alpha * alpha / 255, Math.Min(run.Color.Alpha, (byte)1))) });
                    break;
                case DrawingItem { Drawing: var drawing }:
                    faded.Draw(canvas =>
                    {
                        using var paint = new SKPaint { Color = SKColors.Black.WithAlpha(alpha) };
                        canvas.SaveLayer(paint);
                        drawing(canvas);
                        canvas.Restore();
                    });
                    break;
                case UrlLinkItem link:
                    faded.LinkToUrl(link.Area, link.Url);
                    break;
                case DestinationLinkItem link:
                    faded.LinkToDestination(link.Area, link.Name);
                    break;
                case DestinationItem destination:
                    faded.Destination(destination.Point, destination.Name);
                    break;
            }
        }
        return faded;
    }

    /// <summary>
    /// Draws an object's caption its gap away from the object: below or above it as wide as it, or beside it at its
    /// own width, level with the object's top.
    /// </summary>
    private static void Caption(PageContent page, HCaption caption, SKRect area, BlockStack stack)
    {
        var gap = caption.Gap / 100f;
        var beside = caption.Side is HCaptionSide.Left or HCaptionSide.Right;
        var width = beside ? Math.Max(1, caption.Width / 100f) : Math.Max(1, area.Width);
        var pieces = stack(caption.Blocks, width);
        var height = pieces.Count == 0 ? 0 : pieces.Max(p => p.Top + p.Height - p.Below);
        var (x, y) = caption.Side switch
        {
            HCaptionSide.Top => (area.Left, area.Top - gap - height),
            HCaptionSide.Left => (area.Left - gap - width, area.Top),
            HCaptionSide.Right => (area.Right + gap, area.Top),
            _ => (area.Left, area.Bottom + gap),
        };
        foreach (var piece in pieces)
            piece.Draw(page, x, y + piece.Top);
    }

    /// <summary>Runs <paramref name="draw"/> rotated and mirrored about the centre of <paramref name="area"/>.</summary>
    private static void Transformed(SKCanvas canvas, HTransform? transform, SKRect area, Action draw)
    {
        if (transform is null || transform.IsIdentity)
        {
            draw();
            return;
        }
        canvas.Save();
        canvas.Translate(area.MidX, area.MidY);
        if (transform.Rotation != 0)
            canvas.RotateDegrees((float)transform.Rotation);
        canvas.Scale(transform.FlipHorizontal ? -1 : 1, transform.FlipVertical ? -1 : 1);
        canvas.Translate(-area.MidX, -area.MidY);
        draw();
        canvas.Restore();
    }

    /// <summary>
    /// The picture in the file at <paramref name="path"/>, decoded when it is drawn; null when there is no such file, no
    /// codec reads it, or the codec reports more than <see cref="DocumentLimits.MaxPicturePixels"/> (read from the
    /// codec before anything is decoded, so a container whose header PictureSize can't read is held to it too).
    /// </summary>
    internal static SKImage? Image(string path)
    {
        if (!File.Exists(path))
            return null;
        using var data = SKData.Create(path);
        if (data is null)
            return null;
        using (var codec = SKCodec.Create(data))
        {
            if (codec is null || (long)codec.Info.Width * codec.Info.Height > DocumentLimits.Default.MaxPicturePixels)
                return null;
        }
        return SKImage.FromEncodedData(data);
    }

    private static void Picture(SKCanvas canvas, HImage picture, SKRect area)
    {
        if (!File.Exists(picture.Path))
            return;
        var crop = picture.Crop ?? default;
        if (Metafile.IsMetafile(picture.Path))
        {
            // EMF / WMF (clip art, OLE previews): replayed as vector drawing, so a PDF keeps its lines and text sharp.
            using var drawing = Metafile.TryLoad(picture.Path);
            using var effects = EffectsPaint(picture.Effects);
            if (effects is not null)
                canvas.SaveLayer(area, effects);
            drawing?.Draw(canvas, area, (crop.Left, crop.Top, crop.Right, crop.Bottom));
            if (effects is not null)
                canvas.Restore();
            return;
        }
        using var image = Image(picture.Path);
        if (image is null)
            return;
        var source = new SKRect(
            (float)(crop.Left * image.Width), (float)(crop.Top * image.Height),
            (float)((1 - crop.Right) * image.Width), (float)((1 - crop.Bottom) * image.Height));
        using var paint = EffectsPaint(picture.Effects);
        canvas.DrawImage(image, source, area, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
    }

    /// <summary>
    /// A paint that draws a picture with its colour changes: grey scale (Rec. 709 luminance, also before black and
    /// white), then contrast, brightness and the black and white threshold on each channel, and its opacity; null when
    /// there are none.
    /// </summary>
    internal static SKPaint? EffectsPaint(HPictureEffects? effects)
    {
        if (effects is null || effects.IsEmpty)
            return null;
        SKColorFilter? filter = null;
        if (effects.Grayscale || effects.BlackAndWhite is not null)
        {
            const float R = 0.2126f, G = 0.7152f, B = 0.0722f;
            filter = SKColorFilter.CreateColorMatrix([R, G, B, 0, 0, R, G, B, 0, 0, R, G, B, 0, 0, 0, 0, 0, 1, 0]);
        }
        if (effects.Contrast != 1 || effects.Brightness != 0 || effects.BlackAndWhite is not null)
        {
            var table = new byte[256];
            var same = new byte[256];
            for (var i = 0; i < 256; i++)
            {
                var value = Math.Clamp((i / 255.0 - 0.5) * effects.Contrast + 0.5 + effects.Brightness, 0, 1);
                if (effects.BlackAndWhite is { } threshold)
                    value = value >= threshold ? 1 : 0;
                table[i] = (byte)Math.Round(value * 255);
                same[i] = (byte)i;
            }
            var tone = SKColorFilter.CreateTable(same, table, table, table);
            filter = filter is null ? tone : SKColorFilter.CreateCompose(tone, filter);
        }
        return new SKPaint
        {
            Color = SKColors.Black.WithAlpha((byte)Math.Round(Math.Clamp(effects.Opacity, 0, 1) * 255)),
            ColorFilter = filter,
            IsAntialias = true,
        };
    }

    private static void Shape(SKCanvas canvas, HShapeKind kind, HGeometry? geometry, int cornerRatio, string? fill, HGradient? gradient,
        HBorder line, SKRect area, bool flipHorizontal, bool flipVertical, HArrow? head = null, HArrow? tail = null)
    {
        using var path = Outline(kind, geometry, cornerRatio, area, flipHorizontal, flipVertical);
        // Lines and open paths have no inside; a closed free-form (Word custGeom with a close, ODF polygon, 한글 polygon) is filled.
        var filled = kind != HShapeKind.Line && (kind != HShapeKind.Path || geometry?.Path is { Filled: true });
        if (filled && (gradient is not null || ParagraphText.Color(fill) is not null))
        {
            using var paint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
            using var shader = gradient is null ? null : Gradient(gradient, area);
            if (shader is not null)
                paint.Shader = shader;
            else
                paint.Color = ParagraphText.Color(fill)!.Value;
            canvas.DrawPath(path, paint);
        }
        if ((head ?? tail) is not null && line.Style != HBorderStyle.None && kind == HShapeKind.Path && geometry?.Path is { More: not null, Filled: false } lines)
        {
            // Several open lines: each has its ends.
            foreach (var contour in lines.Contours)
                Shape(canvas, kind, geometry with { Path = contour with { More = null } }, 0, null, null, line, area, flipHorizontal, flipVertical, head, tail);
        }
        else if ((head ?? tail) is not null && line.Style != HBorderStyle.None && LineArrows.Open(path))
        {
            // A line, open path, curve or arc with arrowheads (closed outlines have no ends to put them on).
            LineArrows.Draw(canvas, line, path, head, tail, part => Stroke(canvas, line, part));
        }
        else
        {
            Stroke(canvas, line, path);
        }
    }

    /// <summary>The outline of a shape in <paramref name="area"/>.</summary>
    private static SKPath Outline(HShapeKind kind, HGeometry? geometry, int cornerRatio, SKRect area, bool flipHorizontal, bool flipVertical)
    {
        var path = new SKPath();
        var (sx, sy) = geometry is { Width: > 0, Height: > 0 } ? (area.Width / geometry.Width, area.Height / geometry.Height) : (0.01f, 0.01f);
        SKPoint Point(HPoint p) => new(area.Left + p.X * sx, area.Top + p.Y * sy);
        switch (kind)
        {
            case HShapeKind.Ellipse:
                path.AddOval(area);
                break;
            case HShapeKind.Line:
                path.MoveTo(flipHorizontal ? area.Right : area.Left, flipVertical ? area.Bottom : area.Top);
                path.LineTo(flipHorizontal ? area.Left : area.Right, flipVertical ? area.Top : area.Bottom);
                break;
            case HShapeKind.Polygon when geometry?.Points is { Count: > 1 } points:
                path.AddPoly([.. points.Select(Point)], close: points[0] == points[^1] || points.Count > 2);
                break;
            case HShapeKind.Path when geometry?.Path is { } open:
                {
                    using var drawn = OpenPaths.ToSkia(open, Point);
                    path.FillType = drawn.FillType;
                    path.AddPath(drawn);
                    break;
                }
            case HShapeKind.Path:
                break;
            case HShapeKind.Curve when geometry?.Segments is { Count: > 0 } segments:
                CurveOutlines.Curve(path, [.. segments.Select(s => (s.Curve, Point(s.Start), Point(s.End)))]);
                break;
            case HShapeKind.Arc when geometry?.Arc is { } arc:
                CurveOutlines.Arc(path, arc.Kind, Point(arc.Center), Point(arc.Axis1), Point(arc.Axis2));
                break;
            default:
                var radius = Math.Min(area.Width, area.Height) * Math.Clamp(cornerRatio, 0, 50) / 100f;
                if (radius > 0)
                    path.AddRoundRect(area, radius, radius);
                else
                    path.AddRect(area);
                break;
        }
        return path;
    }

    private static SKShader Gradient(HGradient gradient, SKRect area)
    {
        // The angle turns the gradient clockwise from top to bottom (0°).
        var radians = gradient.Angle * Math.PI / 180;
        var (dx, dy) = ((float)Math.Sin(radians) * area.Width / 2, (float)Math.Cos(radians) * area.Height / 2);
        var colors = gradient.Colors.Select(c => ParagraphText.Color(c) ?? SKColors.White).ToArray();
        return SKShader.CreateLinearGradient(new SKPoint(area.MidX - dx, area.MidY - dy), new SKPoint(area.MidX + dx, area.MidY + dy),
            colors, SKShaderTileMode.Clamp);
    }

    /// <summary>Strokes a path with a border's style, width and colour (a double line as two thin strokes).</summary>
    internal static void Stroke(SKCanvas canvas, HBorder border, SKPath path)
    {
        if (border.Style == HBorderStyle.None)
            return;
        var width = Math.Max(0.25f, (float)(border.WidthMm * 72 / 25.4));
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            Color = ParagraphText.Color(border.Color) ?? SKColors.Black,
            IsAntialias = true,
            StrokeWidth = border.Style == HBorderStyle.Double ? Math.Max(0.25f, width / 3) : width,
        };
        float[]? dashes = border.Style switch
        {
            HBorderStyle.Dash => [width * 4, width * 2],
            HBorderStyle.Dot => [width, width * 2],
            HBorderStyle.DashDot => [width * 4, width * 2, width, width * 2],
            _ => null,
        };
        using var effect = dashes is null ? null : SKPathEffect.CreateDash(dashes, 0);
        paint.PathEffect = effect;
        if (border.Style == HBorderStyle.Double)
        {
            // Two strokes a third of the width each, a third apart: the outline drawn widened and its inside cut away.
            using var outer = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = width, IsAntialias = true };
            using var ring = outer.GetFillPath(path);
            using var innerPaint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = width / 3, IsAntialias = true };
            using var middle = innerPaint.GetFillPath(path);
            using var two = ring.Op(middle, SKPathOp.Difference);
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawPath(two ?? ring, paint);
            return;
        }
        canvas.DrawPath(path, paint);
    }
}
