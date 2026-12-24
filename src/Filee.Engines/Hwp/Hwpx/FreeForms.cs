// DrawingML's custom geometry (a:custGeom of Word's wps:wsp and PowerPoint's p:sp) as paths of the document model.
//
// Each a:path is filled and stroked on its own (even-odd within it, a contour in another being a hole) with the shape's
// fill, lighter or darker as the path says, or none, and the shape's outline or none. The model's path has one fill and one
// outline, so a geometry becomes as few paths as say the same:
// - a filled path followed by the same outline, stroked only (how LibreOffice and converters write one shape), is one;
// - neighbours drawn alike that don't touch are one with several contours;
// - an open path that is filled is its inside (closed, without an outline) and its line.
// The rest stay layers over each other. A shape that can't have layers (it sits in the text, or text flows around it) gets
// all its contours in one path.

using System.Xml.Linq;
using Filee.Engines.Slides;

namespace Filee.Engines.Hwp.Hwpx;

/// <summary>A path of a free-form shape, whether the shape's fill and outline draw it, and how its fill is shaded.</summary>
internal sealed record FreeFormLayer(HPath Path, bool Filled, bool Stroked, PathFill Shade)
{
    /// <summary>The shape's fill colour as this path has it: mixed with white or black, null when the path isn't filled.</summary>
    public string? Fill(string? color) => Filled && color is not null ? Shaded(color) : null;

    /// <summary>The shape's gradient as this path has it.</summary>
    public HGradient? Fill(HGradient? gradient) =>
        !Filled || gradient is null ? null : Shade == PathFill.Normal ? gradient : gradient with { Colors = [.. gradient.Colors.Select(Shaded)] };

    private string Shaded(string color)
    {
        var (to, part) = Shade switch
        {
            PathFill.Lighten => (255, 0.4),
            PathFill.LightenLess => (255, 0.2),
            PathFill.Darken => (0, 0.4),
            PathFill.DarkenLess => (0, 0.2),
            _ => (0, 0.0),
        };
        if (part == 0 || Typesetting.ParagraphText.Color(color) is not { } c)
            return color;
        byte Mix(byte value) => (byte)Math.Round(value + (to - value) * part);
        return $"#{Mix(c.Red):X2}{Mix(c.Green):X2}{Mix(c.Blue):X2}";
    }
}

internal static class FreeForms
{
    /// <summary>Layers of one shape at most; more become one path.</summary>
    private const int MaxLayers = 64;

    /// <summary>EMU in a model unit.</summary>
    private const double Emu = 127;

    /// <summary>
    /// The paths of <paramref name="custom"/> in a box <paramref name="width"/> × <paramref name="height"/> (model units),
    /// not mirrored yet, bottom first, and the room between the box and the text rectangle (a:rect); no paths when it draws
    /// nothing or has more than <see cref="OpenPaths.MaxSegments"/> pieces.
    /// </summary>
    /// <param name="filled">The shape has a fill.</param>
    /// <param name="stroked">The shape has an outline.</param>
    /// <param name="layered">Several paths may be drawn over each other; else all come as one.</param>
    public static (List<FreeFormLayer> Layers, HInsets Text) Read(XElement custom, int width, int height, bool filled, bool stroked, bool layered)
    {
        if (CustomGeometry.Read(custom, OpenPaths.MaxSegments * 2) is not { } definition)
            return ([], default);
        var (w, h) = (Math.Max(0, width), Math.Max(0, height));
        var result = ShapeGeometry.Evaluate(definition, w * Emu, h * Emu, null, 1 / Emu);
        var layers = new List<FreeFormLayer>();
        var pieces = 0;
        try
        {
            foreach (var drawn in result.Paths)
            {
                if (OpenPaths.FromSkia(drawn.Path, shape: true) is not { } path)
                    continue;
                if ((pieces += path.Contours.Sum(c => c.Segments.Count)) > OpenPaths.MaxSegments)
                    return ([], default);
                Add(layers, path, drawn.Fill, drawn.Stroke, filled, stroked);
            }
        }
        finally
        {
            foreach (var path in result.Paths)
                path.Path.Dispose();
        }
        if (layers.Count > 1 && (!layered || layers.Count > MaxLayers))
            layers = [One(layers)];
        var text = result.TextRect is { } rect && rect.Width > 0 && rect.Height > 0
            ? new HInsets(Inset(rect.Left, w), Inset(w - rect.Right, w), Inset(rect.Top, h), Inset(h - rect.Bottom, h))
            : default;
        return (layers, text);
        static int Inset(double value, int size) => (int)Math.Round(Math.Clamp(value, 0, size));
    }

    /// <summary>The room round the text (see Read) in the shape mirrored, on top of the shape's own padding.</summary>
    public static HInsets Padding(HInsets padding, HInsets text, bool flipHorizontal, bool flipVertical)
    {
        var (left, right) = flipHorizontal ? (text.Right, text.Left) : (text.Left, text.Right);
        var (top, bottom) = flipVertical ? (text.Bottom, text.Top) : (text.Top, text.Bottom);
        return new HInsets(padding.Left + left, padding.Right + right, padding.Top + top, padding.Bottom + bottom);
    }

    private static void Add(List<FreeFormLayer> layers, HPath path, PathFill fill, bool stroke, bool filled, bool stroked)
    {
        var inside = fill != PathFill.None;
        if (inside && path.Contours.Any(c => !c.Closed) && (filled || !stroke))
        {
            // An open contour is filled as if closed; its outline stays open.
            if (OpenPaths.Shut(path) is { } shut)
            {
                if (!stroke || !stroked)
                    path = shut;
                else
                {
                    Append(new FreeFormLayer(shut, true, false, fill));
                    inside = false;
                }
            }
        }
        inside &= path.Filled;
        if (inside || stroke)
            Append(new FreeFormLayer(path, inside, stroke, inside ? fill : PathFill.None));

        void Append(FreeFormLayer layer)
        {
            if (layers.Count == 0)
            {
                layers.Add(layer);
                return;
            }
            var below = layers[^1];
            if (below is { Filled: true, Stroked: false } && layer is { Filled: false, Stroked: true } && Same(below.Path, layer.Path))
                layers[^1] = below with { Stroked = true };
            else if ((below.Filled, below.Stroked, below.Shade) == (layer.Filled, layer.Stroked, layer.Shade) && layers.Count <= MaxLayers && Apart(below.Path, layer.Path))
                layers[^1] = below with { Path = OpenPaths.Joined([.. below.Path.Contours, .. layer.Path.Contours])! };
            else
                layers.Add(layer);
        }
    }

    /// <summary>The same closed contours.</summary>
    private static bool Same(HPath a, HPath b) =>
        a.Contours.Select(c => c.Closed).SequenceEqual(b.Contours.Select(c => c.Closed))
        && a.Contours.SelectMany(OpenPaths.Points).SequenceEqual(b.Contours.SelectMany(OpenPaths.Points));

    /// <summary>The paths' boxes don't touch.</summary>
    private static bool Apart(HPath a, HPath b)
    {
        var (x, y) = (OpenPaths.Bounds(a), OpenPaths.Bounds(b));
        return x.Right < y.Left || y.Right < x.Left || x.Bottom < y.Top || y.Bottom < x.Top;
    }

    /// <summary>
    /// All the layers in one path, each contour once: their fills joined (non-zero) when none has holes of its own.
    /// </summary>
    private static FreeFormLayer One(List<FreeFormLayer> layers)
    {
        var contours = new List<HPath>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var contour in layers.SelectMany(l => l.Path.Contours))
        {
            if (seen.Add(string.Join(';', OpenPaths.Points(contour).Select(p => $"{p.X},{p.Y}"))))
                contours.Add(contour);
        }
        var path = OpenPaths.Joined(contours, nonZero: layers.All(l => l.Path.More is null))!;
        var inside = layers.FirstOrDefault(l => l.Filled);
        return new FreeFormLayer(path, inside is not null && path.Filled, layers.Any(l => l.Stroked), inside?.Shade ?? PathFill.None);
    }
}
