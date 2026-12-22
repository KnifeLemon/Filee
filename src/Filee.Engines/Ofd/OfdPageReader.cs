// Reads a page's objects (GB/T 33190-2016 §8–§13) into the fixed-page model: layers and page blocks become canvases,
// path objects paths, pictures the unit square filled with their pixels, text objects glyph runs (OfdPageReader.Text)
// and vector graphics (composite objects) canvases of their own objects.
//
// An object's coordinates go through its CTM and then to the corner of its Boundary in the container's coordinates.
// Attributes an object doesn't give come from its drawing parameter (and the ones that is relative to), then from the
// layer's, then from the standard's defaults. What reaches out of a path's, picture's or vector graphic's Boundary is
// cut, as the standard says, with half the line width let through (many writers give the Boundary of the geometry
// without its stroke). Text is not cut: writers often give a Boundary a little too small, and a missing character
// costs more than one that sticks out.
//
// Objects with Visible="false" are not drawn. Text that is there but not to be seen (no fill and no stroke, or no
// opacity: the text layer of a scan) is set in white under everything else, so a PDF can still be searched.

using System.Xml.Linq;
using Filee.Engines.Rendering;
using Filee.Engines.Xps;
using SkiaSharp;

namespace Filee.Engines.Ofd;

internal sealed partial class OfdPageReader(OfdDocument document, CancellationToken cancellationToken)
{
    /// <summary>The standard's line width (mm) for objects that give none: one point.</summary>
    private const float DefaultLineWidth = 0.353f;

    /// <summary>What a line of width 0 is drawn with (mm): thin, but there.</summary>
    private const float HairLine = 0.05f;

    /// <summary>Vector graphics being drawn, so one inside itself isn't drawn again.</summary>
    private readonly HashSet<XElement> _graphics = [];

    private XpsBudget Budget => document.Budget;

    /// <summary>The page's invisible text, to go under everything else.</summary>
    public List<XpsNode> Hidden { get; } = [];

    /// <summary>The glyphs drawn with each embedded font.</summary>
    public Dictionary<OfdFont, HashSet<ushort>> EmbeddedGlyphs { get; private init; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Where an object is drawn.</summary>
    /// <param name="DrawParam">The layer's drawing parameter.</param>
    /// <param name="ToPage">The container's coordinates → the page's.</param>
    private readonly record struct Scope(OfdResources Resources, string? DrawParam, SKMatrix ToPage);

    /// <summary>
    /// Adds a layer, an object, or the objects of a container (an annotation's appearance) to <paramref name="into"/>,
    /// moved by <paramref name="place"/>.
    /// </summary>
    public void Read(XElement element, OfdResources resources, XpsCanvas into, SKMatrix place)
    {
        var scope = new Scope(resources, null, place);
        if (element.Name.LocalName != "Appearance")
        {
            if (Node(element, scope) is { } node)
                into.Children.Add(node);
            return;
        }
        var canvas = Group(element, scope);
        canvas.Transform = place;
        into.Children.Add(canvas);
    }

    /// <summary>A reader of a page of <paramref name="seal"/>, the OFD of a seal on this page; it notes the glyphs it draws here.</summary>
    public OfdPageReader For(OfdDocument seal) => new(seal, cancellationToken) { EmbeddedGlyphs = EmbeddedGlyphs };

    /// <summary>The objects of a layer, page block, vector graphic, pattern cell or appearance.</summary>
    private XpsCanvas Group(XElement container, Scope scope)
    {
        using var level = Budget.Document.Enter();
        var canvas = new XpsCanvas();
        foreach (var child in container.Elements())
        {
            if (Node(child, scope) is { } node)
                canvas.Children.Add(node);
        }
        return canvas;
    }

    private XpsNode? Node(XElement element, Scope scope)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Bool(OfdReader.Attr(element, "Visible"), true))
            return null;
        switch (element.Name.LocalName)
        {
            case "Layer":
                Budget.Document.Object();
                return Group(element, scope with { DrawParam = OfdReader.Attr(element, "DrawParam") ?? scope.DrawParam });
            case "PageBlock":
                Budget.Document.Object();
                return Group(element, scope);
            case "TextObject" or "PathObject" or "ImageObject" or "CompositeObject":
                break;
            default:
                return null;
        }

        Budget.Document.Object();
        var style = new Style(element, scope);
        var box = OfdReader.Box(OfdReader.Attr(element, "Boundary"));
        var corner = SKMatrix.CreateTranslation((float)(box?.X ?? 0), (float)(box?.Y ?? 0));
        if (Matrix(OfdReader.Attr(element, "CTM")) is not { } ctm)
            return null;
        var matrix = corner.PreConcat(ctm);
        var alpha = OfdReader.Number(OfdReader.Attr(element, "Alpha")) is { } a ? (float)Math.Clamp(a / 255, 0, 1) : 1;
        var bounds = box is { Width: > 0, Height: > 0 } b ? SKRect.Create((float)b.X, (float)b.Y, (float)b.Width, (float)b.Height) : (SKRect?)null;
        XpsNode? node = element.Name.LocalName switch
        {
            "TextObject" => Text(element, style, scope with { ToPage = scope.ToPage.PreConcat(matrix) }, matrix, alpha),
            "PathObject" => Path(element, style, scope, matrix, alpha, bounds),
            "ImageObject" => Image(element, scope, box, corner, ctm, alpha, bounds),
            _ => Composite(element, scope, matrix, alpha, bounds),
        };
        if (node is null)
            return null;
        node = Clipped(node, element, corner, matrix, scope);
        node.NavigateUri = Link(element);
        return node;
    }

    // ───────────────────────── Objects ─────────────────────────

    private XpsNode? Path(XElement element, Style style, Scope scope, SKMatrix matrix, float alpha, SKRect? bounds)
    {
        if (OfdReader.Child(element, "AbbreviatedData")?.Value is not { Length: > 0 } data)
            return null;
        var path = OfdGeometry.Parse(data, Budget, OfdReader.Attr(element, "Rule")?.Trim() is "Even-Odd" or "EvenOdd");
        var toPage = scope.ToPage.PreConcat(matrix);
        // A path without a fill colour is filled with nothing; its line is black.
        var fill = Bool(OfdReader.Attr(element, "Fill"), false) && style.Color("FillColor") is { } inside ? Brush(inside, toPage, path.Bounds) : null;
        XpsBrush? stroke = null;
        if (Bool(OfdReader.Attr(element, "Stroke"), true))
            stroke = style.Color("StrokeColor") is { } line ? Brush(line, toPage, path.Bounds) : new XpsSolidBrush(SKColors.Black);
        if (path.IsEmpty || (fill is null && stroke is null))
        {
            path.Dispose();
            return null;
        }
        var lines = style.Stroke(Budget.Limits.MaxDashes);
        XpsNode node = new XpsPath
        {
            Data = document.Track(new XpsGeometry(path, path)),
            Fill = fill,
            Stroke = stroke,
            StrokeStyle = lines,
            Transform = matrix,
            Opacity = alpha,
        };
        if (bounds is not { } box)
            return node;
        // Half the line goes past the geometry; a miter goes further, so a path that is cut anyway loses its points.
        var reach = stroke is null ? 0 : lines.Thickness / 2 * Scale(matrix);
        box.Inflate(reach + 0.05f, reach + 0.05f);
        var drawn = matrix.MapRect(path.Bounds);
        drawn.Inflate(reach, reach);
        return box.Contains(drawn) ? node : Cut(node, box);
    }

    private XpsNode? Image(XElement element, Scope scope, (double X, double Y, double Width, double Height)? box, SKMatrix corner, SKMatrix ctm, float alpha, SKRect? bounds)
    {
        var picture = document.Picture(scope.Resources, OfdReader.Attr(element, "ResourceID"), OfdReader.Attr(element, "ImageMask"))
                      ?? document.Picture(scope.Resources, OfdReader.Attr(element, "Substitution"), OfdReader.Attr(element, "ImageMask"));
        // The picture fills the unit square; without a CTM, as some writers leave it, its Boundary.
        if (OfdReader.Attr(element, "CTM") is null && box is { } full)
            ctm = SKMatrix.CreateScale((float)full.Width, (float)full.Height);
        var matrix = corner.PreConcat(ctm);
        var canvas = new XpsCanvas();
        if (picture is not null)
        {
            var node = Square(picture, matrix, alpha);
            var drawn = matrix.MapRect(SKRect.Create(1, 1));
            if (bounds is { } limit)
            {
                limit.Inflate(0.05f, 0.05f);
                canvas.Children.Add(limit.Contains(drawn) ? node : Cut(node, limit));
            }
            else
            {
                canvas.Children.Add(node);
            }
        }
        if (OfdReader.Child(element, "Border") is { } border)
            canvas.Children.Add(Border(border, scope, matrix.MapRect(SKRect.Create(1, 1))));
        return canvas.Children.Count switch
        {
            0 => null,
            1 => canvas.Children[0],
            _ => canvas,
        };
    }

    /// <summary>The unit square filled with <paramref name="picture"/>.</summary>
    internal XpsPath Square(SKImage picture, SKMatrix matrix, float opacity = 1)
    {
        var square = new SKPath();
        square.AddRect(SKRect.Create(1, 1));
        return new XpsPath
        {
            Data = document.Track(new XpsGeometry(square, square)),
            Fill = new XpsImageBrush
            {
                Image = new XpsImage(picture, picture.Width, picture.Height),
                Viewbox = SKRect.Create(picture.Width, picture.Height),
                Viewport = SKRect.Create(1, 1),
                Opacity = opacity,
            },
            Transform = matrix,
        };
    }

    /// <summary>The frame around a picture (Border), with rounded corners.</summary>
    private XpsPath Border(XElement border, Scope scope, SKRect box)
    {
        var path = new SKPath();
        path.AddRoundRect(box, Length(border, "HorizonalCornerRadius", 0), Length(border, "VerticalCornerRadius", 0));
        var color = OfdReader.Child(border, "BorderColor");
        return new XpsPath
        {
            Data = document.Track(new XpsGeometry(path, path)),
            Stroke = color is null ? new XpsSolidBrush(SKColors.Black) : Brush((color, scope.Resources), scope.ToPage, box),
            StrokeStyle = new XpsStrokeStyle(
                Math.Max(Length(border, "LineWidth", DefaultLineWidth), HairLine),
                DashCap: XpsLineCap.Flat,
                Dashes: Dashes(OfdReader.Attr(border, "DashPattern"), Budget.Limits.MaxDashes),
                DashOffset: Length(border, "DashOffset", 0)),
        };
    }

    private XpsNode? Composite(XElement element, Scope scope, SKMatrix matrix, float alpha, SKRect? bounds)
    {
        if (OfdReader.Attr(element, "ResourceID") is not { } id || scope.Resources.Graphic(id) is not { } graphic || !_graphics.Add(graphic.Element))
            return null;
        try
        {
            if (OfdReader.Child(graphic.Element, "Content") is not { } content)
                return null;
            var inner = new Scope(graphic.Resources, OfdReader.Attr(element, "DrawParam") ?? scope.DrawParam, scope.ToPage.PreConcat(matrix));
            var canvas = Group(content, inner);
            canvas.Transform = matrix;
            canvas.Opacity = alpha;
            return bounds is { } box ? Cut(canvas, box) : canvas;
        }
        finally
        {
            _graphics.Remove(graphic.Element);
        }
    }

    // ───────────────────────── Clips ─────────────────────────

    /// <summary><paramref name="node"/> cut to <paramref name="box"/>, both in the container's coordinates.</summary>
    internal XpsCanvas Cut(XpsNode node, SKRect box)
    {
        var rect = new SKPath();
        rect.AddRect(box);
        return new XpsCanvas { Clip = document.Track(new XpsGeometry(rect, rect)), Children = { node } };
    }

    /// <summary>
    /// The object's clips (Clips / Clip): each is the area its Areas cover together, in the object's coordinates, and
    /// what all of them share is drawn.
    /// </summary>
    private XpsNode Clipped(XpsNode node, XElement element, SKMatrix corner, SKMatrix matrix, Scope scope)
    {
        if (OfdReader.Child(element, "Clips") is not { } clips)
            return node;
        // TransFlag="false": the clip isn't transformed with the object.
        var frame = Bool(OfdReader.Attr(clips, "TransFlag"), true) ? matrix : corner;
        foreach (var clip in OfdReader.Children(clips, "Clip"))
        {
            using var level = Budget.Document.Enter();
            Budget.Document.Object();
            var area = new SKPath { FillType = SKPathFillType.Winding };
            foreach (var part in OfdReader.Children(clip, "Area"))
            {
                if (Matrix(OfdReader.Attr(part, "CTM")) is not { } own)
                    continue;
                foreach (var shape in part.Elements())
                {
                    using var outline = Outline(shape, scope);
                    if (outline is null)
                        continue;
                    outline.Transform(own);
                    if (area.IsEmpty)
                    {
                        area.Reset();
                        area.AddPath(outline);
                        area.FillType = outline.FillType;
                    }
                    else if (area.Op(outline, SKPathOp.Union) is { } joined)
                    {
                        area.Dispose();
                        area = joined;
                    }
                    else
                    {
                        area.AddPath(outline);
                    }
                }
            }
            area.Transform(frame);
            node = new XpsCanvas { Clip = document.Track(new XpsGeometry(area, area)), Children = { node } };
        }
        return node;
    }

    /// <summary>The outline of a clip's Path or Text, in the clip area's coordinates.</summary>
    private SKPath? Outline(XElement shape, Scope scope)
    {
        Budget.Document.Object();
        var box = OfdReader.Box(OfdReader.Attr(shape, "Boundary"));
        if (Matrix(OfdReader.Attr(shape, "CTM")) is not { } ctm)
            return null;
        var matrix = SKMatrix.CreateTranslation((float)(box?.X ?? 0), (float)(box?.Y ?? 0)).PreConcat(ctm);
        switch (shape.Name.LocalName)
        {
            case "Path" when OfdReader.Child(shape, "AbbreviatedData")?.Value is { Length: > 0 } data:
                var path = OfdGeometry.Parse(data, Budget, OfdReader.Attr(shape, "Rule")?.Trim() is "Even-Odd" or "EvenOdd");
                path.Transform(matrix);
                return path;
            case "Text":
                var outlines = new SKPath { FillType = SKPathFillType.Winding };
                foreach (var run in Runs(shape, new Style(shape, scope), new XpsSolidBrush(SKColors.Black)))
                {
                    using var font = run.SkiaFont(run.Font.Typeface);
                    using var glyphs = XpsPainter.Outlines(run, font);
                    glyphs.Transform(run.Transform);
                    outlines.AddPath(glyphs);
                }
                outlines.Transform(matrix);
                return outlines;
            default:
                return null;
        }
    }

    // ───────────────────────── Attributes ─────────────────────────

    /// <summary>An object's drawing attributes: its own, its drawing parameter's, the layer's.</summary>
    private readonly struct Style(XElement element, Scope scope)
    {
        public OfdResources Resources => scope.Resources;

        private IEnumerable<(XElement Element, OfdResources Resources)> Sources() =>
            scope.Resources.Parameters(OfdReader.Attr(element, "DrawParam")).Prepend((element, scope.Resources)).Concat(scope.Resources.Parameters(scope.DrawParam));

        public string? Value(string name)
        {
            foreach (var (source, _) in Sources())
            {
                if (OfdReader.Attr(source, name) is { } value)
                    return value;
            }
            return null;
        }

        /// <summary>
        /// The colour element <paramref name="name"/> (or an attribute of that name, as some writers have it) and the
        /// resources it refers to; null when nothing gives one.
        /// </summary>
        public (XElement Color, OfdResources Resources)? Color(string name)
        {
            foreach (var (source, resources) in Sources())
            {
                if (OfdReader.Child(source, name) is { } color)
                    return (color, resources);
                if (OfdReader.Attr(source, name) is { } value)
                    return (new XElement(name, new XAttribute("Value", value)), resources);
            }
            return null;
        }

        public XpsStrokeStyle Stroke(int maxDashes)
        {
            var cap = Value("Cap")?.Trim() switch
            {
                "Round" => XpsLineCap.Round,
                "Square" => XpsLineCap.Square,
                _ => XpsLineCap.Flat,
            };
            var join = Value("Join")?.Trim() switch
            {
                "Round" => SKStrokeJoin.Round,
                "Bevel" => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter,
            };
            var width = (float)Math.Abs(OfdReader.Number(Value("LineWidth")) ?? DefaultLineWidth);
            var miter = (float)(OfdReader.Number(Value("MiterLimit")) ?? 3.528);
            var offset = (float)(OfdReader.Number(Value("DashOffset")) ?? 0);
            return new XpsStrokeStyle(Math.Max(width, HairLine), cap, cap, cap, join, miter, Dashes(Value("DashPattern"), maxDashes), offset);
        }
    }

    /// <summary>A dash pattern in pairs; null for a solid line.</summary>
    private static float[]? Dashes(string? value, int max)
    {
        var parts = value?.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: > 0 } || parts.Length > max)
            return null;
        var dashes = parts.Select(p => (float)(OfdReader.Number(p) ?? -1)).ToArray();
        if (dashes.Any(d => d < 0) || dashes.Sum() <= 0.001f)
            return null;
        return dashes.Length % 2 == 0 ? dashes : [.. dashes, .. dashes];
    }

    private static float Length(XElement element, string name, float other) =>
        OfdReader.Number(OfdReader.Attr(element, name)) is { } value ? Math.Abs((float)value) : other;

    /// <summary>A CTM "a b c d e f"; identity when it is missing or no matrix, null when it flattens what it transforms.</summary>
    private static SKMatrix? Matrix(string? value)
    {
        if (OfdReader.Numbers(value) is not [var a, var b, var c, var d, var e, var f])
            return SKMatrix.Identity;
        if (Math.Abs(a * d - b * c) < 1e-12)
            return null;
        return new SKMatrix((float)a, (float)c, (float)e, (float)b, (float)d, (float)f, 0, 0, 1);
    }

    /// <summary>How much <paramref name="matrix"/> widens a line, at most.</summary>
    private static float Scale(SKMatrix matrix) =>
        MathF.Max(MathF.Sqrt(matrix.ScaleX * matrix.ScaleX + matrix.SkewY * matrix.SkewY), MathF.Sqrt(matrix.SkewX * matrix.SkewX + matrix.ScaleY * matrix.ScaleY));

    /// <summary>An xs:boolean.</summary>
    internal static bool Bool(string? value, bool other) => value?.Trim().ToLowerInvariant() switch
    {
        "true" or "1" => true,
        "false" or "0" => false,
        _ => other,
    };

    /// <summary>The web address a click on the object opens (Actions / Action / URI); null when there is none.</summary>
    private static string? Link(XElement element)
    {
        var uri = OfdReader.Child(element, "Actions")?.Descendants().FirstOrDefault(e => e.Name.LocalName == "URI");
        return OfdReader.Attr(uri, "URI") is { } address
            ? OfdReader.Attr(uri, "Base") is { } site && Uri.TryCreate(site, UriKind.Absolute, out var root) && Uri.TryCreate(root, address, out var full) ? full.AbsoluteUri : address
            : null;
    }
}
