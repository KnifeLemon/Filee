// The text art of documents bent into its shape (HTextArt.Warp): 한글's 글맵시 and Word's WordArt. What is drawn are the
// outlines of its letters; the letters themselves go with them one by one, each through the flat mapping that is closest
// to the bend there, for the caller to keep in the PDF unseen, so that the text can be searched and copied.
//
// - Word's shapes are DrawingML's text warps, drawn as slides draw them (Slides/SlideRenderer.Letters has the rules):
//   the text's ink fills the room between two edges, or its lines run along a curve.
// - 한글's fill their box by one formula (Hwp/Hwpx/TextArtShapes) or stand on circles (TextArtCircles).
//
// A text of more letters than TextWarp.MaxLetters isn't bent.

using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Metafiles;
using Filee.Engines.Rendering;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Typesetting;

/// <param name="Shapes">The outlines, those of one colour together as long as they follow each other.</param>
/// <param name="Letters">The letters where the outlines are.</param>
internal sealed record BentText(List<(SKPath Path, SKColor Color)> Shapes, List<GlyphRun> Letters)
{
    public void Add(SKPath path, SKColor color)
    {
        if (path.IsEmpty)
            return;
        if (Shapes.Count > 0 && Shapes[^1].Color == color)
            Shapes[^1].Path.AddPath(path);
        else
            Shapes.Add((new SKPath(path), color));
    }
}

internal static class TextArtBend
{
    /// <summary>
    /// The text laid out on <paramref name="text"/>, in <paramref name="rows"/>, bent into <paramref name="warp"/> over
    /// <paramref name="area"/>; null when it stays as it is.
    /// </summary>
    public static BentText? Bend(PageContent text, IReadOnlyList<TextRow> rows, HTextWarp warp, SKRect area)
    {
        if (text.Items.OfType<GlyphItem>().Sum(g => (long)g.Run.Glyphs.Length) is 0 or > TextWarp.MaxLetters)
            return null;
        var result = new BentText([], []);
        if (Map(warp) is { } unit)
        {
            Fill(result, text.Items, (u, v) =>
            {
                var (x, y) = unit(u, v);
                return new SKPoint((float)(area.Left + x * area.Width), (float)(area.Top + y * area.Height));
            }, spaces: false);
            return result;
        }
        if (TextArtCircles.Knows(warp.Name))
        {
            TextArtCircles.Stand(result, text, rows, warp.Name, area);
            return result;
        }
        if (TextWarps.EdgesOf(warp.Name, warp.Adjust, area) is not { } shape)
            return null;
        var edges = shape.Paths.Select(TextEdge.Of).OfType<TextEdge>().ToList();
        if (edges.Count < shape.Paths.Count)
            return null;
        if (shape.Follows)
        {
            // (An arch whose ends meet has no line to stand on.)
            edges.RemoveAll(e => !(e.Length > 0.01f));
            if (edges.Count == 0)
                return null;
            Follow(result, text, rows, edges, warp.Spread);
            return result;
        }
        foreach (var (band, start, end) in TextRow.Deal(rows, edges.Count / 2))
            Fill(result, [.. text.Items.Skip(start).Take(end - start)], TextEdge.Between(edges[2 * band], edges[2 * band + 1]), spaces: true);
        return result;
    }

    /// <summary>Where one of 한글's shapes takes the point u across and v down of the unit square; null for any other shape.</summary>
    public static Func<double, double, (double X, double Y)>? Map(HTextWarp warp)
    {
        const double Box = 1000;
        if (TextArtShape.Edges(warp.Name) is not { } definition)
            return null;
        var paths = ShapeGeometry.Evaluate(definition, Box, Box, warp.Adjust?.ToDictionary(a => a.Key, a => FormattableString.Invariant($"val {a.Value}")), 1 / Box).Paths;
        var edges = paths.Select(p => TextEdge.Of(p.Path)!).ToList();
        return (u, v) =>
        {
            (u, v) = (warp.FlipHorizontal ? 1 - u : u, warp.FlipVertical ? 1 - v : v);
            var (top, bottom) = (edges[0].Down(u), edges[1].Down(u));
            var (left, right) = edges.Count > 2 ? (edges[2].Right(v), edges[3].Right(v)) : (0, 1);
            var (x, y) = (left + (right - left) * u, top + (bottom - top) * v);
            return (warp.FlipHorizontal ? 1 - x : x, warp.FlipVertical ? 1 - y : y);
        };
    }

    private static SKPath Outline(IReadOnlyList<TextBar> bars, SKMatrix place)
    {
        var path = new SKPath();
        foreach (var bar in bars)
            path.AddRect(bar.Area);
        path.Transform(place);
        return path;
    }

    /// <summary>Adds the items bent as <paramref name="map"/> says, what they draw filling its unit square.</summary>
    private static void Fill(BentText result, IReadOnlyList<PageItem> items, Func<double, double, SKPoint> map, bool spaces)
    {
        List<SKPath?> outlines = [.. items.Select(i => i switch
        {
            GlyphItem { Run: var run } => MetafileWriter.Outlines(run),
            DrawingItem { Bars: { } bars } drawing => Outline(bars, drawing.Place),
            _ => null,
        })];
        if (TextWarp.Ink(items, outlines, spaces) is not { } ink)
            return;
        for (var i = 0; i < items.Count; i++)
        {
            if (outlines[i] is not { } outline)
                continue;
            using (outline)
            {
                using var bent = TextWarp.Bend(outline, ink, map);
                result.Add(bent, items[i] is GlyphItem glyphs ? glyphs.Run.Color : ((DrawingItem)items[i]).Bars is [var bar, ..] ? bar.Color : SKColors.Black);
            }
            if (items[i] is GlyphItem { Run: { Glyphs.Length: > 0 } run })
                result.Letters.AddRange(TextWarp.Letters(run).Select(l => TextWarp.Moved(l, TextWarp.Near(map, ink, TextWarp.Middle(l)))));
        }
    }

    /// <summary>
    /// Adds the lines along the edges, one on each, the rest beside the last. Letters keep their form and size, smaller only
    /// when the line is longer than its edge, unless it is spread over all of it.
    /// </summary>
    private static void Follow(BentText result, PageContent text, IReadOnlyList<TextRow> rows, List<TextEdge> edges, double? spread)
    {
        var start = 0;
        for (var i = 0; i < rows.Count; start = rows[i].End, i++)
        {
            var row = rows[i];
            if (row.End == start || !(row.Width > 0))
                continue;
            var on = Math.Min(i, edges.Count - 1);
            var edge = edges[on].Beside(row.Baseline - rows[on].Baseline);
            var items = text.Items.Skip(start).Take(row.End - start).ToList();
            var full = edge.Length / row.Width;
            var across = spread is null ? Math.Min(full, 1) : full;
            var up = spread is > 0 and var size && items.OfType<GlyphItem>().Select(g => g.Run.Size).DefaultIfEmpty().Max() is > 0 and var own ? (float)size / own : across;
            var begin = row.Share * (edge.Length - row.Width * across);
            SKMatrix At(float x) => edge.Stand(x, row.Baseline, begin + (x - row.Left) * across, across, up);
            foreach (var item in items)
            {
                if (item is GlyphItem { Run: { Glyphs.Length: > 0 } run })
                {
                    foreach (var letter in TextWarp.Letters(run))
                    {
                        var moved = TextWarp.Moved(letter, At(TextWarp.Middle(letter).X));
                        using var outline = MetafileWriter.Outlines(moved);
                        result.Add(outline, run.Color);
                        result.Letters.Add(moved);
                    }
                }
                else if (item is DrawingItem { Bars: [var first, ..] bars } drawing)
                {
                    // An underline in pieces short enough to turn with the line.
                    using var path = new SKPath();
                    foreach (var bar in bars)
                    {
                        var area = drawing.Place.MapRect(bar.Area);
                        var pieces = (int)Math.Clamp(area.Width / 2, 2, 200);
                        var corners = Enumerable.Range(0, pieces + 1).Select(k => area.Left + area.Width * k / pieces).ToList();
                        path.AddPoly([.. corners.Select(x => At(x).MapPoint(x, area.Top)), .. Enumerable.Reverse(corners).Select(x => At(x).MapPoint(x, area.Bottom))]);
                    }
                    result.Add(path, first.Color);
                }
            }
        }
    }
}
