// Draws the slide model (SlideModel.cs) onto the layout engine's page record (PageContent), one page per slide the
// size of the slide, which PdfPageWriter writes as a PDF and PageContent.Render draws into pictures.
//
// - Elements: each in its box, turned about the box's centre and mirrored, groups mapping their child space onto their
//   box. Shapes: their outlines filled (lighten / darken parts of presets as a white or black veil over the fill), then
//   stroked; lines with dashes, caps, joins, double lines and arrowheads (the line shortened under a pointed head).
// - Text: the frame's paragraphs laid out by the layout engine (ParagraphLayouter: shaping, font fallback, bidi, line
//   breaking, tabs, alignment) in the text rectangle less its insets, in columns, anchored at the top, middle or bottom,
//   unwrapped when the frame doesn't wrap, turned for vertical frames (East Asian vertical text with its CJK characters
//   upright, stacked text with all of them: VerticalText). Text turns with its shape but isn't mirrored
//   (PowerPoint turns it upside down for a vertically flipped shape).
// - Letters with a fill or outline of their own, and WordArt bent into a shape: SlideRenderer.Letters.cs.
// - Tables: rows as high as their content needs at least, cells' fills, text and borders, merged cells over their span.
// - Charts: drawn by ChartDrawer in the shape's box, turned with it.
// - Effects of shapes and text (shadows, glow, reflection, soft edges, blur, overlays): SlideRenderer.Effects.cs. 3D (a
//   turned front face, an extrusion, bevels, materials and lights): SlideRenderer.ThreeD.cs.

using Filee.Engines.Charts;
using Filee.Engines.Rendering;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Slides;

internal sealed partial class SlideRenderer : IDisposable
{
    /// <summary>The width unwrapped text is laid out in before it is placed.</summary>
    private const float Unbounded = 100_000;

    private readonly ParagraphLayouter _layouter;
    private readonly ChartFonts _charts;
    private readonly SlideImages _images = new();
    private readonly CancellationToken _cancellationToken;

    /// <summary>Shapes the vertical forms of upright characters in vertical text (VerticalText.Stand).</summary>
    private readonly Shaper _shaper;

    public SlideRenderer(FontResolver fonts, Shaper shaper, CancellationToken cancellationToken = default)
    {
        _shaper = shaper;
        // Slides' equations are PowerPoint's (Office Math): set as Word sets them, breaking across lines when inline.
        _layouter = new ParagraphLayouter(fonts, shaper, storedLines: false) { WordEquations = true, SlidePunctuation = true };
        _charts = new ChartFonts(fonts, shaper);
        _cancellationToken = cancellationToken;
    }

    /// <summary>Equations are drawn as their text in one line: what lies behind a text of an ODP, which has them so.</summary>
    public bool LinearEquations
    {
        init => _layouter.LinearEquations = value;
    }

    /// <summary>The pictures the pages draw; they live as long as the renderer.</summary>
    public SlideImages Images => _images;

    public void Dispose()
    {
        _images.Dispose();
        foreach (var bevel in _cellBevels.Values)
            bevel.Dispose();
    }

    /// <summary>One page per slide.</summary>
    public List<PageContent> Render(SlideDeck deck)
    {
        var pages = new List<PageContent>(deck.Slides.Count);
        foreach (var slide in deck.Slides)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            pages.Add(Render(deck, slide));
        }
        return pages;
    }

    /// <param name="withBackground">Draw the slide's background (white without one); false for a drawing over a page (SmartArt in a document).</param>
    public PageContent Render(SlideDeck deck, Slide slide, bool withBackground = true)
    {
        var page = new PageContent(deck.Width, deck.Height);
        var area = new SKRect(0, 0, deck.Width, deck.Height);
        if (withBackground)
        {
            page.Draw(canvas =>
            {
                using var white = new SKPaint { Color = SKColors.White };
                canvas.DrawRect(area, white);
                Background(canvas, slide, area);
            });
        }
        foreach (var element in slide.Elements)
            Element(page, element, SKMatrix.Identity);
        return page;
    }

    /// <summary>The slide's background: a shape as large as the slide, with its effects.</summary>
    private void Background(SKCanvas canvas, Slide slide, SKRect area)
    {
        if (slide.Background is not { } background)
            return;
        void Draw(SKCanvas target)
        {
            using var path = new SKPath();
            path.AddRect(area);
            SlidePaint.Fill(target, path, background, area, _images);
        }
        if (slide.BackgroundEffects is not { IsNone: false } effects)
        {
            Draw(canvas);
            return;
        }
        var subject = new Subject((target, _) => Draw(target), null, false, area, SKMatrix.Identity, area);
        canvas.Save();
        canvas.ClipRect(area);
        Reflections(canvas, effects, subject);
        Behind(canvas, effects, subject);
        Finished(canvas, effects, subject);
        canvas.Restore();
    }

    /// <summary>The element's own coordinates (its box from 0, 0) → its parent's.</summary>
    internal static SKMatrix Local(SlideElement element, bool mirror = true)
    {
        var box = element.Bounds;
        var (cx, cy) = (box.Width / 2, box.Height / 2);
        var matrix = SKMatrix.CreateTranslation(box.Left + cx, box.Top + cy);
        if (element.Rotation != 0)
            matrix = matrix.PreConcat(SKMatrix.CreateRotationDegrees(element.Rotation));
        if (mirror && (element.FlipHorizontal || element.FlipVertical))
            matrix = matrix.PreConcat(SKMatrix.CreateScale(element.FlipHorizontal ? -1 : 1, element.FlipVertical ? -1 : 1));
        return matrix.PreConcat(SKMatrix.CreateTranslation(-cx, -cy));
    }

    private void Element(PageContent page, SlideElement element, SKMatrix parent)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (!(element.Bounds.Width >= 0 && element.Bounds.Height >= 0) || !float.IsFinite(element.Bounds.Left) || !float.IsFinite(element.Bounds.Top))
            return;
        var matrix = parent.PreConcat(Local(element));
        switch (element)
        {
            case SlideGroup group:
                if (group.Effects is { IsNone: false } effects && _effectGroups < MaxEffectGroups)
                {
                    var together = new PageContent(page.Width, page.Height);
                    _effectGroups++;
                    Children(together, group, matrix);
                    _effectGroups--;
                    GroupEffects(page, together, effects, parent.PreConcat(Local(group, mirror: false)), group.Bounds.Size);
                    break;
                }
                Children(page, group, matrix);
                break;
            case SlideShape { Chart: { } chart } shape:
                ChartDrawer.Draw(page, chart, new SKRect(0, 0, shape.Bounds.Width, shape.Bounds.Height), _charts, 1, matrix);
                break;
            case SlideShape shape:
                Shape(page, shape, parent);
                break;
            case SlideTable { Effects: { IsNone: false } shared } table when _effectGroups < MaxEffectGroups:
                {
                    var whole = new PageContent(page.Width, page.Height);
                    var size = Table(whole, table, matrix);
                    GroupEffects(page, whole, shared, parent.PreConcat(Local(table, mirror: false)), size);
                    break;
                }
            case SlideTable table:
                Table(page, table, matrix);
                break;
        }
    }

    /// <summary>Draws what is in a group; <paramref name="matrix"/> maps the group's box to the page.</summary>
    private void Children(PageContent page, SlideGroup group, SKMatrix matrix)
    {
        var child = group.ChildBounds;
        var scaleX = child.Width > 0 ? group.Bounds.Width / child.Width : 1;
        var scaleY = child.Height > 0 ? group.Bounds.Height / child.Height : 1;
        var inner = matrix.PreConcat(SKMatrix.CreateScale(scaleX, scaleY)).PreConcat(SKMatrix.CreateTranslation(-child.Left, -child.Top));
        foreach (var item in group.Children)
            Element(page, item, inner);
    }

    // ───────────────────────── Shapes ─────────────────────────

    /// <summary>The lighter or darker parts of 3D-looking presets: a white or black veil over the fill.</summary>
    internal static void Veil(SKCanvas canvas, SlidePath path)
    {
        var veil = path.Fill switch
        {
            PathFill.Lighten => SKColors.White.WithAlpha(102),
            PathFill.LightenLess => SKColors.White.WithAlpha(51),
            PathFill.Darken => SKColors.Black.WithAlpha(102),
            PathFill.DarkenLess => SKColors.Black.WithAlpha(51),
            _ => SKColors.Empty,
        };
        if (veil == SKColors.Empty)
            return;
        using var paint = new SKPaint { Color = veil, IsAntialias = true, Style = SKPaintStyle.Fill };
        canvas.DrawPath(path.Path, paint);
    }

    /// <summary>Strokes <paramref name="paths"/> with <paramref name="line"/>, its arrowheads at the first path's start and the last's end.</summary>
    internal static void Stroke(SKCanvas canvas, IReadOnlyList<SKPath> paths, SlideLine line, SKRect box)
    {
        if (paths.Count == 0)
            return;
        var width = line.Width > 0 ? line.Width : SlideLine.Hairline;
        using var paint = SlidePaint.StrokePaint(line.Fill, box);
        paint.StrokeWidth = width;
        paint.StrokeCap = line.Cap;
        paint.StrokeJoin = line.Join;
        paint.StrokeMiter = 8;
        // Round and square caps reach half the width past each dash's ends: the dashes are drawn that much shorter.
        var capped = line.Cap == SKStrokeCap.Butt ? 0 : width;
        using var dash = line.Dash is { Length: >= 2 } pattern
            ? SKPathEffect.CreateDash([.. (pattern.Length % 2 == 0 ? pattern : [.. pattern, .. pattern])
                .Select((d, i) => Math.Max(0.01f, d * width + (i % 2 == 0 ? -capped : capped)))], 0)
            : null;
        paint.PathEffect = dash;
        var (head, tail) = (line.Head, line.Tail);
        for (var i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            var first = i == 0 && head.Kind != LineEndKind.None;
            var last = i == paths.Count - 1 && tail.Kind != LineEndKind.None;
            using var shortened = first || last ? Shorten(path, first ? Setback(head, width) : 0, last ? Setback(tail, width) : 0) : null;
            var drawn = shortened ?? path;
            if (line.Compound == LineCompound.Single)
            {
                canvas.DrawPath(drawn, paint);
            }
            else
            {
                // Double lines: the stroke's outline less a middle third.
                using var outer = paint.GetFillPath(drawn);
                paint.StrokeWidth = width / 3;
                using var middle = paint.GetFillPath(drawn);
                paint.StrokeWidth = width;
                using var both = outer.Op(middle, SKPathOp.Difference);
                using var fill = SlidePaint.StrokePaint(line.Fill, box);
                fill.Style = SKPaintStyle.Fill;
                if (both is not null)
                    canvas.DrawPath(both, fill);
            }
        }
        if (head.Kind != LineEndKind.None)
            End(canvas, paths[0], head, width, line, atStart: true);
        if (tail.Kind != LineEndKind.None)
            End(canvas, paths[^1], tail, width, line, atStart: false);
    }

    /// <summary>How far a line stops short of its end under an arrowhead (pointed heads cover the line's end).</summary>
    internal static float Setback(LineEnd end, float width) => end.Kind switch
    {
        LineEndKind.Triangle => HeadLength(end, width) * 0.9f,
        LineEndKind.Stealth => HeadLength(end, width) * 0.6f,
        _ => 0,
    };

    private static float HeadLength(LineEnd end, float width) => end.Length * Math.Max(width, 1);

    private static float HeadWidth(LineEnd end, float width) => end.Width * Math.Max(width, 1);

    /// <summary>An open path without its first <paramref name="start"/> and last <paramref name="end"/> points of length.</summary>
    internal static SKPath? Shorten(SKPath path, float start, float end)
    {
        using var measure = new SKPathMeasure(path, false);
        var length = measure.Length;
        if (length <= start + end + 0.01f || measure.NextContour())
            return null;
        using var again = new SKPathMeasure(path, false);
        var result = new SKPath();
        return again.GetSegment(start, length - end, result, true) ? result : null;
    }

    /// <summary>Draws an arrowhead or other mark at a path's start or end, pointing away from the path.</summary>
    private static void End(SKCanvas canvas, SKPath path, LineEnd end, float width, SlideLine line, bool atStart)
    {
        if (EndMark(path, end, width, atStart) is not var (mark, stroked))
            return;
        using (mark)
        using (var paint = new SKPaint { Color = SlidePaint.Representative(line.Fill), IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            if (stroked)
            {
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = width;
                paint.StrokeCap = SKStrokeCap.Round;
                paint.StrokeJoin = SKStrokeJoin.Round;
            }
            canvas.DrawPath(mark, paint);
        }
    }

    /// <summary>
    /// The mark at a path's start or end, pointing away from the path: an outline filled in the line's colour, or (an
    /// open arrow, <c>Stroked</c>) a line stroked at the line's width with round caps and joins. Null when the path has
    /// no length there. The metafile writer draws the same marks (Drawings/DrawingMetafile).
    /// </summary>
    internal static (SKPath Mark, bool Stroked)? EndMark(SKPath path, LineEnd end, float width, bool atStart)
    {
        // The last contour holds the path's end. (A measure whose NextContour found none has no contour left, so the
        // contours are counted on a second one first.)
        var contours = 1;
        if (!atStart)
        {
            using var probe = new SKPathMeasure(path, false);
            while (probe.NextContour())
                contours++;
        }
        using var measure = new SKPathMeasure(path, false);
        for (var i = 1; i < contours; i++)
            measure.NextContour();
        var length = measure.Length;
        if (length <= 0)
            return null;
        if (!measure.GetPositionAndTangent(atStart ? 0 : Math.Max(0, length - 0.001f), out var point, out var tangent))
            return null;
        var direction = atStart ? new SKPoint(-tangent.X, -tangent.Y) : tangent;
        var normal = new SKPoint(-direction.Y, direction.X);
        var headLength = HeadLength(end, width);
        var halfWidth = HeadWidth(end, width) / 2;
        SKPoint At(float along, float across) =>
            new(point.X + direction.X * along + normal.X * across, point.Y + direction.Y * along + normal.Y * across);
        var mark = new SKPath();
        switch (end.Kind)
        {
            case LineEndKind.Triangle:
                mark.AddPoly([At(0, 0), At(-headLength, halfWidth), At(-headLength, -halfWidth)]);
                break;
            case LineEndKind.Stealth:
                mark.AddPoly([At(0, 0), At(-headLength, halfWidth), At(-headLength * 0.6f, 0), At(-headLength, -halfWidth)]);
                break;
            case LineEndKind.Diamond:
                mark.AddPoly([At(headLength / 2, 0), At(0, halfWidth), At(-headLength / 2, 0), At(0, -halfWidth)]);
                break;
            case LineEndKind.Oval:
                var angle = MathF.Atan2(direction.Y, direction.X) * 180 / MathF.PI;
                mark.AddOval(new SKRect(-headLength / 2, -halfWidth, headLength / 2, halfWidth));
                mark.Transform(SKMatrix.CreateTranslation(point.X, point.Y).PreConcat(SKMatrix.CreateRotationDegrees(angle)));
                break;
            case LineEndKind.Arrow:
                mark.MoveTo(At(-headLength, halfWidth));
                mark.LineTo(At(0, 0));
                mark.LineTo(At(-headLength, -halfWidth));
                return (mark, true);
        }
        return (mark, false);
    }

    // ───────────────────────── Text ─────────────────────────

    /// <summary>Lays out and draws a text frame of a box <paramref name="size"/> through <paramref name="matrix"/>.</summary>
    private void Text(PageContent page, SlideTextFrame frame, SKSize size, SKMatrix matrix) =>
        AddText(page, Text(new SKSize(page.Width, page.Height), frame, size, matrix), null);

    /// <summary>The text of a frame of a box <paramref name="size"/>, laid out and put on a page through <paramref name="matrix"/>.</summary>
    private PageContent Text(SKSize page, SlideTextFrame frame, SKSize size, SKMatrix matrix)
    {
        var area = frame.Area ?? new SKRect(0, 0, size.Width, size.Height);
        var content = TextWarps.Room(frame, size);
        if (frame.Rotation != 0)
            matrix = matrix.PreConcat(SKMatrix.CreateRotationDegrees(frame.Rotation, area.MidX, area.MidY));

        // A vertical frame is laid out across its height and turned into place. (Letters along a line take its direction.)
        var edges = TextWarps.EdgesOf(frame, size);
        var direction = edges is { Follows: true } ? TextDirection.Horizontal : frame.Direction;
        var (width, height) = direction == TextDirection.Horizontal ? (content.Width, content.Height) : (content.Height, content.Width);
        var layer = new PageContent(Math.Max(1, width), Math.Max(1, height));
        var rows = edges is not null ? new List<TextRow>() : null;
        Lay(layer, frame, width, height, rows);
        // East Asian vertical text stands its CJK characters (stacked text all of them) upright again.
        if (direction == TextDirection.Down)
            layer = VerticalText.Stand(layer, frame.Upright);
        var place = direction switch
        {
            TextDirection.Down => SKMatrix.CreateTranslation(content.Right, content.Top).PreConcat(SKMatrix.CreateRotationDegrees(90)),
            TextDirection.Up => SKMatrix.CreateTranslation(content.Left, content.Bottom).PreConcat(SKMatrix.CreateRotationDegrees(-90)),
            _ => SKMatrix.CreateTranslation(content.Left, content.Top),
        };
        var placed = new PageContent(page.Width, page.Height);
        if (edges is null && !layer.Items.Any(i => PaintOf(i) is not null))
        {
            placed.Add(layer, matrix.PreConcat(place));
            return placed;
        }
        // Letters as outlines, in the coordinates of the frame's box.
        var boxed = new PageContent(layer.Width, layer.Height);
        boxed.Add(layer, place);
        if (edges is not null && Warped(boxed, edges, direction == TextDirection.Horizontal
                ? [.. rows!.Select(r => r with { Left = r.Left + content.Left, Baseline = r.Baseline + content.Top })] : null) is { } bent)
            boxed = bent;
        placed.Add(Painted(boxed), matrix);
        return placed;
    }

    /// <summary>A laid-out line with where it goes in its frame.</summary>
    private readonly record struct PlacedLine(LineBox Line, float X, float Top, float Share);

    /// <summary>Lays out the frame's paragraphs in a <paramref name="width"/> × <paramref name="height"/> area and draws them.</summary>
    /// <param name="rows">Takes the lines of a text that will be bent: its paragraphs aren't wrapped or set in columns.</param>
    private void Lay(PageContent layer, SlideTextFrame frame, float width, float height, List<TextRow>? rows = null)
    {
        var wraps = frame.Wrap && rows is null;
        var columns = rows is null ? Math.Max(1, frame.Columns) : 1;
        var gap = columns > 1 ? Math.Max(0, frame.ColumnGap) : 0;
        var columnWidth = Math.Max(1, (width - gap * (columns - 1)) / columns);

        // Unwrapped text: each paragraph one line, placed by its alignment in the frame however wide it gets.
        var layoutWidth = columnWidth;
        var shift = 0f;
        if (!wraps)
        {
            var natural = 0f;
            foreach (var paragraph in frame.Paragraphs)
                foreach (var line in _layouter.Layout(paragraph, Unbounded).Lines)
                    natural = Math.Max(natural, line.Left + line.Width);
            if (natural > columnWidth)
            {
                layoutWidth = natural + 0.5f;
                var align = frame.Paragraphs.FirstOrDefault()?.Format.Align ?? Hwp.Hwpx.HAlign.Left;
                shift = align switch
                {
                    Hwp.Hwpx.HAlign.Center => (columnWidth - layoutWidth) / 2,
                    Hwp.Hwpx.HAlign.Right => columnWidth - layoutWidth,
                    _ => 0,
                };
            }
        }

        var lines = new List<PlacedLine>();
        var column = 0;
        var y = 0f;
        var first = true;
        foreach (var paragraph in frame.Paragraphs)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var box = _layouter.Layout(paragraph, layoutWidth);
            var share = (paragraph.Format.Align, paragraph.Format.RightToLeft == true) switch
            {
                (Hwp.Hwpx.HAlign.Center, _) => 0.5f,
                (Hwp.Hwpx.HAlign.Right, false) or (not Hwp.Hwpx.HAlign.Right, true) => 1,
                _ => 0,
            };
            if (!first)
                y += box.SpaceBefore;
            first = false;
            foreach (var line in box.Lines)
            {
                // Columns: a line that would leave the frame goes to the top of the next column.
                if (columns > 1 && column < columns - 1 && y > 0 && y + line.Height > height)
                {
                    column++;
                    y = 0;
                }
                // Line spacing is taken above the text, as PowerPoint does: more than single moves the text down
                // within its line, less than single lets it reach up into the line before.
                lines.Add(new PlacedLine(line, column * (columnWidth + gap) + shift, y + line.Height - line.TextHeight, share));
                y += line.Height;
            }
            y += box.SpaceAfter;
        }
        if (lines.Count == 0)
            return;

        // The text's height: to the last line's bottom (its spacing is above it).
        var used = columns > 1 ? height : lines.Max(l => l.Top + l.Line.TextHeight);
        var top = frame.Anchor switch
        {
            TextAnchor.Middle => (height - used) / 2,
            TextAnchor.Bottom => height - used,
            _ => 0,
        };
        var left = 0f;
        if (frame.AnchorCenter && columns == 1)
        {
            var from = lines.Min(l => l.X + l.Line.Left);
            var to = lines.Max(l => l.X + l.Line.Left + l.Line.Width);
            left = (width - (to - from)) / 2 - from;
        }
        foreach (var (line, x, lineTop, share) in lines)
        {
            line.Draw(layer, x + left, top + lineTop);
            rows?.Add(new TextRow(layer.Items.Count, share, x + left + line.Left, line.Width, top + lineTop + line.Baseline));
        }
    }

    // ───────────────────────── Tables ─────────────────────────

    /// <summary>Draws a table; the size it has with its rows grown to their text.</summary>
    private SKSize Table(PageContent page, SlideTable table, SKMatrix matrix)
    {
        var columns = table.Columns;
        var xs = new float[columns.Length + 1];
        for (var i = 0; i < columns.Length; i++)
            xs[i + 1] = xs[i] + columns[i];
        var rows = table.Rows;
        var heights = rows.Select(r => r.Height).ToArray();

        // Rows grow to their cells' text: single-row cells first, then cells spanning rows stretch their last row.
        var cells = new List<(SlideTableCell Cell, int Row, int Column)>();
        for (var r = 0; r < rows.Count; r++)
        {
            var c = 0;
            foreach (var cell in rows[r].Cells)
            {
                if (c >= columns.Length)
                    break;
                cells.Add((cell, r, c));
                c++;
            }
        }
        foreach (var span in new[] { false, true })
        {
            foreach (var (cell, r, c) in cells.Where(x => !x.Cell.Covered && x.Cell.RowSpan > 1 == span))
            {
                var width = xs[Math.Min(columns.Length, c + cell.ColumnSpan)] - xs[c];
                var needed = TextHeight(cell.Text, width);
                var last = Math.Min(rows.Count, r + cell.RowSpan) - 1;
                var have = heights.Skip(r).Take(last - r + 1).Sum();
                if (needed > have)
                    heights[last] += needed - have;
            }
        }
        var ys = new float[rows.Count + 1];
        for (var i = 0; i < rows.Count; i++)
            ys[i + 1] = ys[i] + heights[i];

        SKRect Area(SlideTableCell cell, int r, int c) =>
            new(xs[c], ys[r], xs[Math.Min(columns.Length, c + cell.ColumnSpan)], ys[Math.Min(rows.Count, r + cell.RowSpan)]);
        var visible = cells.Where(x => !x.Cell.Covered).ToList();
        var size = new SKSize(xs[^1], ys[^1]);
        page.Draw(canvas =>
        {
            canvas.Concat(in matrix);
            if (table.Fill is { } behind)
            {
                using var path = new SKPath();
                path.AddRect(SKRect.Create(size));
                SlidePaint.Fill(canvas, path, behind, SKRect.Create(size), _images);
            }
            foreach (var (cell, r, c) in visible)
            {
                if (cell.Fill is not { } fill)
                    continue;
                var area = Area(cell, r, c);
                using var path = new SKPath();
                path.AddRect(area);
                SlidePaint.Fill(canvas, path, fill, area, _images);
            }
        });
        if (visible.Any(x => x.Cell is { ThreeD: not null, Fill: not null }))
        {
            page.Draw(canvas =>
            {
                canvas.Concat(in matrix);
                foreach (var (cell, r, c) in visible)
                    Bevel(canvas, cell, Area(cell, r, c));
            });
        }
        foreach (var (cell, r, c) in visible)
        {
            if (cell.Text.IsEmpty)
                continue;
            var area = Area(cell, r, c);
            var frame = cell.Text;
            frame.Area = new SKRect(0, 0, area.Width, area.Height);
            Text(page, frame, area.Size, matrix.PreConcat(SKMatrix.CreateTranslation(area.Left, area.Top)));
        }
        page.Draw(canvas =>
        {
            canvas.Concat(in matrix);
            foreach (var (cell, r, c) in visible)
            {
                var area = Area(cell, r, c);
                Border(canvas, cell.Top, area.Left, area.Top, area.Right, area.Top);
                Border(canvas, cell.Bottom, area.Left, area.Bottom, area.Right, area.Bottom);
                Border(canvas, cell.Left, area.Left, area.Top, area.Left, area.Bottom);
                Border(canvas, cell.Right, area.Right, area.Top, area.Right, area.Bottom);
                Border(canvas, cell.DiagonalDown, area.Left, area.Top, area.Right, area.Bottom);
                Border(canvas, cell.DiagonalUp, area.Left, area.Bottom, area.Right, area.Top);
            }
        });
        return size;
    }

    /// <summary>The light and shade of cells already made, by their bevel, size and pixels per point.</summary>
    private readonly Dictionary<(SlideThreeD, SKSize, float), SKImage> _cellBevels = [];

    /// <summary>
    /// Lights the bevelled edge of a cell at <paramref name="area"/>. Cells of the same look and size share one picture: a
    /// table has many, and effects around it draw each several times.
    /// </summary>
    private void Bevel(SKCanvas canvas, SlideTableCell cell, SKRect area)
    {
        if (Bevelled(cell, area.Size, SKMatrix.Identity) is not { } solid || !canvas.LocalClipBounds.IntersectsWith(area))
            return;
        _cancellationToken.ThrowIfCancellationRequested();
        var matrix = canvas.TotalMatrix;
        var fine = Math.Max(matrix.MapVector(1, 0).Length, matrix.MapVector(0, 1).Length);
        var scale = SharpScale;
        while (scale < fine && scale < 64)
            scale *= 2;
        scale = Math.Min(scale, MathF.Sqrt((_effectPixels > MaxTotalPixels ? MaxLatePixels : MaxBakePixels) / (area.Width * area.Height)));
        var key = (cell.ThreeD!, area.Size, scale);
        if (!_cellBevels.TryGetValue(key, out var image))
        {
            var (width, height) = ((int)Math.Clamp(area.Width * scale, 1, 16384), (int)Math.Clamp(area.Height * scale, 1, 16384));
            _effectPixels += (long)width * height;
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var target = new SKCanvas(bitmap))
            {
                target.Clear(SKColors.Transparent);
                target.Scale(width / area.Width, height / area.Height);
                solid.Over(target);
            }
            bitmap.SetImmutable();
            image = SKImage.FromBitmap(bitmap);
            _cellPixels += (long)width * height;
            if (_cellPixels > MaxCellPixels)
            {
                foreach (var old in _cellBevels.Values)
                    old.Dispose();
                _cellBevels.Clear();
                _cellPixels = (long)width * height;
            }
            _cellBevels[key] = image;
        }
        canvas.DrawImage(image, area, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    /// <summary>Pixels of bevels kept; a table with more looks than fit has them made again.</summary>
    private const long MaxCellPixels = 32_000_000;

    private long _cellPixels;

    /// <summary>The solid of a filled cell with a bevelled edge; null for any other cell.</summary>
    private Solid3D? Bevelled(SlideTableCell cell, SKSize size, SKMatrix matrix)
    {
        if (cell.ThreeD is not { HasSurface: true } three || cell.Fill is null || !(size.Width > 0 && size.Height > 0))
            return null;
        var box = SKRect.Create(size);
        return new Solid3D(this, three, size, matrix, [[new(0, 0), new(box.Right, 0), new(box.Right, box.Bottom), new(0, box.Bottom)]], canvas =>
        {
            using var paint = new SKPaint { Color = SKColors.Black };
            canvas.DrawRect(box, paint);
        }, _ => SKColors.Gray, 0);
    }

    private static void Border(SKCanvas canvas, SlideLine? line, float x1, float y1, float x2, float y2)
    {
        if (line is null)
            return;
        using var path = new SKPath();
        path.MoveTo(x1, y1);
        path.LineTo(x2, y2);
        Stroke(canvas, [path], line with { Head = LineEnd.None, Tail = LineEnd.None, Cap = SKStrokeCap.Square }, path.Bounds);
    }

    /// <summary>How high a cell's text is with its insets, laid out at <paramref name="width"/>.</summary>
    internal float TextHeight(SlideTextFrame frame, float width)
    {
        if (frame.IsEmpty)
            return 0;
        var inner = Math.Max(1, width - frame.InsetLeft - frame.InsetRight);
        if (frame.Direction != TextDirection.Horizontal)
            return 0;
        var height = 0f;
        var first = true;
        foreach (var paragraph in frame.Paragraphs)
        {
            var box = _layouter.Layout(paragraph, inner);
            height += (first ? 0 : box.SpaceBefore) + box.Lines.Sum(l => l.Height) + box.SpaceAfter;
            first = false;
        }
        return height + frame.InsetTop + frame.InsetBottom;
    }
}
