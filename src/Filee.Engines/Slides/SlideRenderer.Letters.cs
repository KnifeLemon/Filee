// Letters the slide renderer draws as outlines: those with a fill or an outline of their own (SlideTextPaint), and
// WordArt bent into a shape (SlideTextFrame.Warp, TextWarps).
//
// - Painted: letters outlined over their own colour stay glyphs with the outline over them; those in a gradient,
//   pattern, picture or see-through colour, or hollow, are outlines. A gradient or picture spans all the frame's text
//   with the same paint. Underlines take the paint of their text.
// - Bent (ECMA-376 Part 1, 20.1.9.19): the text's ink box is taken to the room between two edges. A point goes to the
//   line between the points at its share across of each edge's length, at its share down. Each paragraph is one line and
//   all the lines fill the band together; where the shape has several bands the lines are dealt out to them, the first
//   ones getting one more. The room is the text rectangle less its insets.
// - Along a line (textArchUp, textArchDown, textCircle, textButton): the letters keep their form and size and stand on
//   the path, each turned with it, starting, centred or ending on it as the paragraph is aligned; smaller only when
//   the line is longer than the path. More lines run beside the first at their distance from it. The standard gives these
//   shapes one path and doesn't say how it is used.
//
// Text drawn as outlines keeps its glyphs over them, all but transparent, so it can be searched and copied; bent text
// has them letter by letter, each through the flat mapping that is closest to the bend there.
//
// Hostile input: a deck's outlines have at most MaxDeckLetterPoints points; text after that is drawn unbent and in one
// colour. A text of more than MaxTurnedLetters letters isn't bent.

using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Rendering;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Slides;

internal sealed partial class SlideRenderer
{
    /// <summary>Points of the letters of a deck kept as outlines at most.</summary>
    internal const long MaxDeckLetterPoints = 2_000_000;

    /// <summary>Letters of one bent text at most (so many outlines squeezed into one shape take minutes to fill).</summary>
    private const int MaxTurnedLetters = 1000;

    /// <summary>Straight pieces an edge of a warp is measured as.</summary>
    private const int EdgePieces = 1024;

    private long _letterPoints;

    /// <summary>A line of a text about to be bent: where its items end on the layer, how it is aligned (0 left, 1 right), its left end, width and baseline there.</summary>
    private readonly record struct TextRow(int End, float Share, float Left, float Width, float Baseline);

    private static SlideTextPaint? PaintOf(PageItem item) => item switch
    {
        GlyphItem glyphs => glyphs.Run.Paint,
        DrawingItem drawing => drawing.Paint,
        _ => null,
    };

    /// <summary>A run that is only there to be searched and copied; what is seen is drawn beside it.</summary>
    private static bool IsUnseen(GlyphRun run) => run.Color.Alpha <= 1;

    private static GlyphRun Unseen(GlyphRun run) => run with { Color = run.Color.WithAlpha(1), Paint = null, Effects = null };

    /// <summary>Whether so many more points of outlines may be kept; once they may not, none are.</summary>
    private bool Keeps(long points)
    {
        _letterPoints = Math.Min(_letterPoints + points, MaxDeckLetterPoints + 1);
        return _letterPoints <= MaxDeckLetterPoints;
    }

    // ───────────────────────── Drawing ─────────────────────────

    private DrawingItem Inked(SlideLetters letters, SlideEffects? effects) =>
        new(canvas => Ink(canvas, letters, null)) { Effects = effects, Letters = letters };

    /// <summary>Draws letters in their paint, or all of them in one <paramref name="color"/>.</summary>
    private void Ink(SKCanvas canvas, SlideLetters letters, SKColor? color)
    {
        if (letters.Fill is { } fill)
            SlidePaint.Fill(canvas, letters.Path, color is { } tint ? new SolidFill(tint) : fill, letters.Box, _images);
        if (letters.Line is { } line)
        {
            // (Two lines side by side in a letter's outline would only be a smear, and cost far more.)
            Stroke(canvas, [letters.Path], line with { Fill = color is { } ink ? new SolidFill(ink) : line.Fill, Compound = LineCompound.Single, Head = LineEnd.None, Tail = LineEnd.None },
                letters.Box);
        }
    }

    /// <summary>Draws the outlines of an item of text in one colour.</summary>
    private void Ink(SKCanvas canvas, PageItem item, SKColor color)
    {
        if (item is GlyphItem { Run: var run })
        {
            SlideOutput.DrawOutlines(canvas, run, color);
            return;
        }
        if (item is not DrawingItem drawing)
            return;
        canvas.Save();
        var place = drawing.Place;
        canvas.Concat(in place);
        if (drawing.Letters is { } letters)
            Ink(canvas, letters, color);
        using var paint = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };
        foreach (var bar in drawing.Bars ?? [])
            canvas.DrawRect(bar.Area, paint);
        canvas.Restore();
    }

    /// <summary>Whether an item's outlines are known (<see cref="Ink(SKCanvas, PageItem, SKColor)"/>), not only its drawing.</summary>
    private static bool HasOutline(PageItem item) => item is GlyphItem or DrawingItem { Bars: not null }
        || item is DrawingItem { Letters: { } letters } && letters.Fill is not PictureFill && letters.Line?.Fill is not PictureFill;

    private static bool IsOpaque(PageItem item)
    {
        static bool Opaque(SlideFill? fill) => fill switch
        {
            null => true,
            SolidFill solid => solid.Color.Alpha == 255,
            GradientFill gradient => gradient.Stops.All(s => s.Color.Alpha == 255),
            PatternFill pattern => pattern.Foreground.Alpha == 255 && pattern.Background.Alpha == 255,
            _ => false,
        };
        return item switch
        {
            GlyphItem glyphs => glyphs.Run.Color.Alpha == 255,
            DrawingItem { Letters: { } letters } => Opaque(letters.Fill) && Opaque(letters.Line?.Fill),
            DrawingItem { Bars: { } bars } => bars.All(b => b.Color.Alpha == 255),
            _ => false,
        };
    }

    // ───────────────────────── Paint ─────────────────────────

    /// <summary>The text with what has a paint of its own as outlines, in the coordinates it is laid out in.</summary>
    private PageContent Painted(PageContent text)
    {
        if (!text.Items.Any(i => PaintOf(i) is not null))
            return text;
        // As wide as the letters, as high as their lines.
        var boxes = new Dictionary<SlideTextPaint, SKRect>();
        var outlines = new Dictionary<PageItem, SKPath>(ReferenceEqualityComparer.Instance);
        foreach (var item in text.Items)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (PaintOf(item) is not { } paint || item is not GlyphItem { Run: { Glyphs.Length: > 0 } run })
                continue;
            var outline = outlines[item] = SlideOutput.Outline(run);
            var line = (run.Transform ?? SKMatrix.Identity).MapRect(LineOf(run));
            if (run.Transform is null && outline.Bounds is { Width: > 0 } ink)
                (line.Left, line.Right) = (ink.Left, ink.Right);
            boxes[paint] = Union(boxes.GetValueOrDefault(paint), line);
        }
        var result = new PageContent(text.Width, text.Height);
        foreach (var item in text.Items)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (PaintOf(item) is not { } paint)
            {
                result.Add(item);
                continue;
            }
            var run = (item as GlyphItem)?.Run;
            var outline = item is DrawingItem { Bars: { } bars } drawn ? Path(bars, drawn.Place) : run is null ? null : outlines.GetValueOrDefault(item) ?? SlideOutput.Outline(run);
            if (outline is null || !Keeps(outline.PointCount) || outline.IsEmpty && !string.IsNullOrWhiteSpace(run?.Text))
            {
                // A drawing that isn't known, more than a deck's worth, or a font of pictures.
                var seen = paint.Fill is { } fill ? SlidePaint.Representative(fill) : (SKColor?)null;
                result.Add(run is null ? item : new GlyphItem(run with { Paint = null, Color = seen?.WithAlpha(255) ?? run.Color }));
                continue;
            }
            var own = run?.Color ?? ((DrawingItem)item).Bars![0].Color;
            var box = boxes.TryGetValue(paint, out var known) ? known : outline.Bounds;
            var glyphs = run is not null && paint is { Fill: null, Hollow: false };
            var letters = new SlideLetters(outline, paint.Hollow || glyphs ? null : paint.Fill ?? new SolidFill(own), paint.Line, box);
            if (glyphs)
                result.Add(new GlyphItem(run! with { Paint = null }));
            if (!outline.IsEmpty)
                result.Add(Inked(letters, EffectsOf(item)));
            if (run is not null && !glyphs)
                result.Add(new GlyphItem(Unseen(run)));
        }
        return result;
    }

    /// <summary>A run's line, from the ascenders to below the baseline, in the coordinates of its positions.</summary>
    private static SKRect LineOf(GlyphRun run) => new(run.Positions.Min(p => p.X), run.Positions.Min(p => p.Y) - run.Size * 0.8f,
        run.Positions.Max(p => p.X) + run.Size * Math.Max(run.ScaleX, 0.5f), run.Positions.Max(p => p.Y) + run.Size * 0.22f);

    private static SKPath Path(IReadOnlyList<TextBar> bars, SKMatrix place)
    {
        var path = new SKPath();
        foreach (var bar in bars)
            path.AddRect(bar.Area);
        path.Transform(place);
        return path;
    }

    // ───────────────────────── Warps ─────────────────────────

    /// <summary>
    /// Text laid out in a box (<paramref name="rows"/> its lines; null for vertical text) bent into <paramref name="shape"/>;
    /// null when it stays as it is.
    /// </summary>
    private PageContent? Warped(PageContent text, SlideTextEdges shape, List<TextRow>? rows)
    {
        if (text.Items.Count == 0 || !Keeps(0) || text.Items.OfType<GlyphItem>().Sum(g => (long)g.Run.Glyphs.Length) > MaxTurnedLetters)
            return null;
        var edges = new List<Edge>();
        foreach (var path in shape.Paths)
        {
            if (Edge.Of(path) is not { } edge)
                return null;
            edges.Add(edge);
        }
        if (shape.Follows)
        {
            // (An arch whose ends meet has no line to stand on.)
            edges.RemoveAll(e => !(e.Length > 0.01f));
            return rows is null || edges.Count == 0 ? null : Along(text, edges, rows);
        }

        var bands = edges.Count / 2;
        if (bands == 0)
            return null;
        var result = new PageContent(text.Width, text.Height);
        if (rows is null || bands == 1)
            return Bent(result, [.. text.Items], edges[0], edges[2 * bands - 1]) ? Boxed(result) : null;
        var start = 0;
        for (int band = 0, line = 0; band < bands && line < rows.Count; band++)
        {
            line += rows.Count / bands + (band < rows.Count % bands ? 1 : 0);
            var end = rows[line - 1].End;
            if (!Bent(result, [.. text.Items.Skip(start).Take(end - start)], edges[2 * band], edges[2 * band + 1]))
                return null;
            start = end;
        }
        return Boxed(result);
    }

    /// <summary>Letters of one paint share the box it spans: that of all of them where they are now.</summary>
    private PageContent Boxed(PageContent bent)
    {
        var boxes = new Dictionary<(SlideFill?, SlideFill?), SKRect>();
        static (SlideFill?, SlideFill?) Key(SlideLetters letters) => (letters.Fill, letters.Line?.Fill);
        foreach (var letters in bent.Items.OfType<DrawingItem>().Select(d => d.Letters).OfType<SlideLetters>())
            boxes[Key(letters)] = Union(boxes.GetValueOrDefault(Key(letters)), letters.Path.TightBounds);
        var result = new PageContent(bent.Width, bent.Height);
        foreach (var item in bent.Items)
            result.Add(item is DrawingItem { Letters: { } letters } drawing ? Inked(letters with { Box = boxes[Key(letters)] }, drawing.Effects) : item);
        return result;
    }

    /// <summary>Adds <paramref name="items"/> bent into the room between two edges; false when they have more points than the deck may keep.</summary>
    private bool Bent(PageContent page, List<PageItem> items, Edge top, Edge bottom)
    {
        var outlines = items.Select(i => i switch
        {
            GlyphItem { Run: var run } => SlideOutput.Outline(run),
            DrawingItem { Bars: { } bars } drawing => Path(bars, drawing.Place),
            _ => null,
        }).ToList();
        var ink = SKRect.Empty;
        var size = 0f;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is GlyphItem { Run: { Glyphs.Length: > 0 } run })
            {
                size = Math.Max(size, run.Size);
                ink = Union(ink, outlines[i]!.TightBounds);
            }
        }
        // A letter has room; a line of spaces has none to fill. A dash isn't blown up to the shape's height.
        if (!(ink.Width > 0.01f) || !float.IsFinite(ink.Width * ink.Height))
            return true;
        if (ink.Height < size / 4)
            ink = new SKRect(ink.Left, ink.MidY - size / 2, ink.Right, ink.MidY + size / 2);
        ink = Spaced(ink, items);

        SKPoint Map(double u, double v)
        {
            var (a, b) = (top.At(u), bottom.At(u));
            return new SKPoint((float)(a.X + (b.X - a.X) * v), (float)(a.Y + (b.Y - a.Y) * v));
        }
        // The flat mapping closest to the bend at a point.
        SKMatrix Near(SKPoint at)
        {
            const double Step = 1e-3;
            var (u, v) = (Math.Clamp((at.X - ink.Left) / ink.Width, 0, 1), Math.Clamp((at.Y - ink.Top) / ink.Height, 0, 1));
            var (left, right, over, under, to) = (Map(u - Step, v), Map(u + Step, v), Map(u, v - Step), Map(u, v + Step), Map(u, v));
            var (a, b) = ((float)((right.X - left.X) / (2 * Step * ink.Width)), (float)((under.X - over.X) / (2 * Step * ink.Height)));
            var (c, d) = ((float)((right.Y - left.Y) / (2 * Step * ink.Width)), (float)((under.Y - over.Y) / (2 * Step * ink.Height)));
            // At a point where the shape closes there is no room left: as large as the text was.
            if (!(Math.Abs(a * d - b * c) > 1e-4f))
                (a, b, c, d) = (1, 0, 0, 1);
            return new SKMatrix(a, b, to.X - a * at.X - b * at.Y, c, d, to.Y - c * at.X - d * at.Y, 0, 0, 1);
        }

        for (var i = 0; i < items.Count; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var item = items[i];
            var paint = PaintOf(item);
            // (A font of pictures has no outlines: its glyphs are put where they belong, seen.)
            var seen = item is GlyphItem { Run.Text: var says } && outlines[i]!.IsEmpty && !string.IsNullOrWhiteSpace(says);
            if (outlines[i] is { } outline)
            {
                using (outline)
                {
                    if (!outline.IsEmpty)
                    {
                        var bent = TextWarp.Bend(outline, ink, Map);
                        if (!Keeps(bent.PointCount))
                            return false;
                        var color = item is GlyphItem { Run: var colored } ? colored.Color : ((DrawingItem)item).Bars![0].Color;
                        page.Add(Inked(new SlideLetters(bent, paint is { Hollow: true } ? null : paint?.Fill ?? new SolidFill(color), paint?.Line, ink), EffectsOf(item)));
                    }
                }
            }
            switch (item)
            {
                case GlyphItem { Run: { Glyphs.Length: > 0 } run }:
                    foreach (var part in Letters(run))
                        page.Add(new GlyphItem(Moved(seen ? part with { Paint = null } : Unseen(part), Near(Middle(part)))));
                    break;
                case DrawingItem { Bars: null }:
                    Put(page, item, Near(new SKPoint(ink.MidX, ink.MidY)));
                    break;
                case not (GlyphItem or DrawingItem):
                    Put(page, item, Near(item switch
                    {
                        UrlLinkItem link => new SKPoint(link.Area.MidX, link.Area.MidY),
                        DestinationLinkItem link => new SKPoint(link.Area.MidX, link.Area.MidY),
                        _ => new SKPoint(ink.MidX, ink.MidY),
                    }));
                    break;
            }
        }
        return true;
    }

    /// <summary>The ink box with the spaces a line begins or ends with, which count as text.</summary>
    private static SKRect Spaced(SKRect ink, List<PageItem> items)
    {
        foreach (var run in items.OfType<GlyphItem>().Select(g => g.Run).Where(r => r.Glyphs.Length > 0 && r.Text.Length > 0 && (char.IsWhiteSpace(r.Text[0]) || char.IsWhiteSpace(r.Text[^1]))))
        {
            var place = run.Transform ?? SKMatrix.Identity;
            var (from, to) = (place.MapPoint(run.Positions.MinBy(p => p.X)), place.MapPoint(run.Positions.MaxBy(p => p.X)));
            ink = new SKRect(Math.Min(ink.Left, Math.Min(from.X, to.X)), ink.Top, Math.Max(ink.Right, Math.Max(from.X, to.X)), ink.Bottom);
        }
        return ink;
    }

    private static GlyphRun Moved(GlyphRun run, SKMatrix matrix) => run with { Transform = run.Transform is { } own ? matrix.PreConcat(own) : matrix };

    private static void Put(PageContent page, PageItem item, SKMatrix matrix)
    {
        var layer = new PageContent(page.Width, page.Height);
        layer.Add(item);
        page.Add(layer, matrix);
    }

    /// <summary>About the middle of a letter, where its run puts it.</summary>
    private static SKPoint Middle(GlyphRun letter) => (letter.Transform ?? SKMatrix.Identity)
        .MapPoint(new SKPoint((letter.Positions[0].X + letter.Positions[^1].X) / 2 + letter.Size * 0.25f, letter.Positions[0].Y - letter.Size * 0.3f));

    /// <summary>A run letter by letter (what the shaper made one cluster stays together), whichever way it runs.</summary>
    private static IEnumerable<GlyphRun> Letters(GlyphRun run)
    {
        int[] starts = [.. run.Clusters.Distinct().Order(), run.Text.Length];
        for (int start = 0, end; start < run.Glyphs.Length; start = end)
        {
            end = start + 1;
            while (end < run.Glyphs.Length && run.Clusters[end] == run.Clusters[start])
                end++;
            var from = run.Clusters[start];
            var next = Array.BinarySearch(starts, 0, starts.Length - 1, from) + 1;
            yield return run with
            {
                Glyphs = run.Glyphs[start..end],
                Positions = run.Positions[start..end],
                Text = run.Text[from..starts[next]],
                Clusters = new int[end - start],
            };
        }
    }

    // ───────────────────────── Along a line ─────────────────────────

    /// <summary>The text's lines along the edges, one on each, the rest beside the last; null when the deck keeps no more points.</summary>
    private PageContent? Along(PageContent text, List<Edge> edges, List<TextRow> rows)
    {
        var result = new PageContent(text.Width, text.Height);
        var start = 0;
        for (var i = 0; i < rows.Count; start = rows[i].End, i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var row = rows[i];
            if (row.End == start)
                continue;
            var on = Math.Min(i, edges.Count - 1);
            var edge = edges[on].Beside(row.Baseline - rows[on].Baseline);
            var scale = row.Width > edge.Length && row.Width > 0 ? edge.Length / row.Width : 1;
            var begin = row.Share * (edge.Length - row.Width * scale);
            // What stands at x on the line, put on the edge and turned with it.
            SKMatrix At(float x)
            {
                var (point, along) = edge.On(begin + (x - row.Left) * scale);
                return SKMatrix.CreateTranslation(point.X, point.Y)
                    .PreConcat(new SKMatrix(along.X * scale, -along.Y * scale, 0, along.Y * scale, along.X * scale, 0, 0, 0, 1))
                    .PreConcat(SKMatrix.CreateTranslation(-x, -row.Baseline));
            }
            SKPoint To(float x, float y) => At(x).MapPoint(x, y);
            foreach (var item in text.Items.Skip(start).Take(row.End - start))
            {
                switch (item)
                {
                    case GlyphItem { Run: { Glyphs.Length: > 0 } run }:
                        foreach (var letter in Letters(run))
                            result.Add(new GlyphItem(Moved(letter, At(Middle(letter).X))));
                        break;
                    case DrawingItem { Bars: { } bars } drawing:
                        var path = new SKPath();
                        foreach (var bar in bars)
                        {
                            var area = drawing.Place.MapRect(bar.Area);
                            var pieces = (int)Math.Clamp(area.Width / 2, 2, 200);
                            var corners = Enumerable.Range(0, pieces + 1).Select(k => area.Left + area.Width * k / pieces).ToList();
                            path.AddPoly([.. corners.Select(x => To(x, area.Top)), .. Enumerable.Reverse(corners).Select(x => To(x, area.Bottom))]);
                        }
                        if (!Keeps(path.PointCount) || bars.Count == 0)
                            return null;
                        var paint = drawing.Paint;
                        result.Add(Inked(new SlideLetters(path, paint is { Hollow: true } ? null : paint?.Fill ?? new SolidFill(bars[0].Color), paint?.Line, path.Bounds), drawing.Effects));
                        break;
                    default:
                        var middle = item switch { UrlLinkItem link => link.Area.MidX, DestinationLinkItem link => link.Area.MidX, _ => row.Left + row.Width / 2 };
                        Put(result, item, At(middle));
                        break;
                }
            }
        }
        return result;
    }

    // ───────────────────────── Edges ─────────────────────────

    /// <summary>A line cut into short straight pieces, measured by its length.</summary>
    private sealed class Edge
    {
        private readonly SKPoint[] _points;
        private readonly double[] _lengths;

        private Edge(SKPoint[] points)
        {
            _points = points;
            _lengths = new double[points.Length];
            for (var i = 1; i < points.Length; i++)
                _lengths[i] = _lengths[i - 1] + SKPoint.Distance(points[i - 1], points[i]);
        }

        public float Length => (float)_lengths[^1];

        /// <summary>A path's first contour; null for one without numbers a canvas can take.</summary>
        public static Edge? Of(SKPath path)
        {
            using var measure = new SKPathMeasure(path, false, 4);
            var length = measure.Length;
            if (!float.IsFinite(length) || path.PointCount == 0)
                return null;
            var points = new SKPoint[EdgePieces + 1];
            for (var i = 0; i < points.Length; i++)
                points[i] = length > 0 ? measure.GetPosition(length * i / EdgePieces) : path.Points[0];
            return points.All(p => float.IsFinite(p.X) && float.IsFinite(p.Y)) ? new Edge(points) : null;
        }

        /// <summary>The point at a share of the length; past the ends straight on.</summary>
        public SKPoint At(double share)
        {
            var (from, part) = Find(share * _lengths[^1]);
            var (a, b) = (_points[from], _points[from + 1]);
            return new SKPoint((float)(a.X + (b.X - a.X) * part), (float)(a.Y + (b.Y - a.Y) * part));
        }

        /// <summary>The point so far along, and the direction there.</summary>
        public (SKPoint Point, SKPoint Along) On(double length)
        {
            var (from, part) = Find(length);
            var (a, b) = (_points[from], _points[from + 1]);
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            var piece = MathF.Sqrt(dx * dx + dy * dy);
            var along = piece > 0 ? new SKPoint(dx / piece, dy / piece) : new SKPoint(1, 0);
            return (new SKPoint((float)(a.X + dx * part), (float)(a.Y + dy * part)), along);
        }

        /// <summary>The piece a length falls in, and where in it.</summary>
        private (int From, double Part) Find(double length)
        {
            if (!double.IsFinite(length))
                length = 0;
            var at = Array.BinarySearch(_lengths, length);
            at = Math.Clamp(at < 0 ? ~at - 1 : at, 0, _lengths.Length - 2);
            var piece = _lengths[at + 1] - _lengths[at];
            return (at, piece > 0 ? (length - _lengths[at]) / piece : 0);
        }

        /// <summary>The line <paramref name="down"/> points beside it, on the side a text on it has its next line.</summary>
        public Edge Beside(float down)
        {
            if (down == 0 || !float.IsFinite(down))
                return this;
            var points = new SKPoint[_points.Length];
            for (var i = 0; i < points.Length; i++)
            {
                var (a, b) = (_points[Math.Max(0, i - 1)], _points[Math.Min(points.Length - 1, i + 1)]);
                var (dx, dy) = (b.X - a.X, b.Y - a.Y);
                var length = MathF.Sqrt(dx * dx + dy * dy);
                points[i] = length > 0 ? new SKPoint(_points[i].X - dy / length * down, _points[i].Y + dx / length * down) : _points[i];
            }
            return new Edge(points);
        }
    }
}
