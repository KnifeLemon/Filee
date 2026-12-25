// Objects inside runs: pictures (inline or floating), text boxes, footnotes/endnotes, hyperlinks, page numbers.
// Child order follows files saved by 한글: object-specific children first, then sz / pos / outMargin.

using System.Text;
using Filee.Engines.Metafiles;
using ImageMagick;

namespace Filee.Engines.Hwp.Hwpx;

internal sealed partial class HwpxWriter
{
    /// <summary>The fieldid 한글 gives every hyperlink field (control id "%hlk").</summary>
    private const string HyperlinkFieldId = "627600491";

    private const string IdentityRendering =
        "<hp:renderingInfo><hc:transMatrix e1=\"1\" e2=\"0\" e3=\"0\" e4=\"0\" e5=\"1\" e6=\"0\"/><hc:scaMatrix e1=\"1\" e2=\"0\" e3=\"0\" e4=\"0\" e5=\"1\" e6=\"0\"/><hc:rotMatrix e1=\"1\" e2=\"0\" e3=\"0\" e4=\"0\" e5=\"1\" e6=\"0\"/></hp:renderingInfo>";

    private int _footnotes;
    private int _endnotes;
    private int _zOrder;

    // ───────────────────────── Pictures ─────────────────────────

    /// <summary>The size in points of an EMF / WMF picture, or null for other pictures and damaged headers.</summary>
    private static (float Width, float Height)? MetafileSize(string path)
    {
        // A WMF without a placeable header finds its size in its records: read whole, up to a size worth reading.
        if (!Metafile.IsMetafile(path) || new FileInfo(path).Length > 16 * 1024 * 1024)
            return null;
        return Metafile.Size(File.ReadAllBytes(path));
    }

    private string? Picture(HImage image)
    {
        if (!File.Exists(image.Path))
            return null; // missing image: skip rather than produce a broken reference

        var (width, height) = (image.Width, image.Height);
        if ((width is null || height is null) && MetafileSize(image.Path) is var (ptW, ptH) && ptW > 0 && ptH > 0)
        {
            // EMF / WMF: the size their header gives, in points (ImageMagick knows it only through GDI+ on Windows).
            if (width is null && height is null)
                (width, height) = ((int)(ptW * 100), (int)(ptH * 100));
            else if (width is not null)
                height = (int)(width.Value * ptH / ptW);
            else
                width = (int)(height!.Value * ptW / ptH);
        }
        if (width is null || height is null)
        {
            try
            {
                var info = new MagickImageInfo(image.Path);
                // Pixels at 96 dpi, like Word and browsers show images without a physical size.
                double pxW = info.Width, pxH = info.Height;
                if (pxW > 0 && pxH > 0)
                {
                    if (width is null && height is null)
                        (width, height) = ((int)(pxW * HwpxUnits.PerPixel), (int)(pxH * HwpxUnits.PerPixel));
                    else if (width is not null)
                        height = (int)(width.Value * pxH / pxW);
                    else
                        width = (int)(height!.Value * pxW / pxH);
                }
            }
            catch (MagickException)
            {
                // Unknown format: fall through to a square placeholder size.
            }
        }
        var w = Math.Max(1, width ?? 8504);
        var h = Math.Max(1, height ?? w);
        if (image.Anchor is null && w > _width)
        {
            // Inline pictures never overflow the text width.
            h = (int)((long)h * _width / w);
            w = _width;
        }

        var extension = Path.GetExtension(image.Path).TrimStart('.').ToLowerInvariant() switch
        {
            "jpeg" or "jpe" => "jpg",
            var e => e,
        };
        var existing = _images.FindIndex(i => i.SourcePath == image.Path);
        var binaryId = existing >= 0 ? _images[existing].Id : $"image{_images.Count + 1}";
        if (existing < 0)
            _images.Add((binaryId, image.Path, extension));

        var id = NextId();
        var wrap = image.Anchor?.Wrap ?? "TOP_AND_BOTTOM";
        return $"<hp:pic id=\"{id}\" zOrder=\"{_zOrder++}\" numberingType=\"{(image.Anchor is null ? "NONE" : "PICTURE")}\" textWrap=\"{wrap}\" textFlow=\"BOTH_SIDES\" lock=\"0\" dropcapstyle=\"None\" href=\"\" groupLevel=\"0\" instid=\"{id}\" reverse=\"0\">" +
               "<hp:offset x=\"0\" y=\"0\"/>" +
               $"<hp:orgSz width=\"{w}\" height=\"{h}\"/><hp:curSz width=\"{w}\" height=\"{h}\"/>" +
               "<hp:flip horizontal=\"0\" vertical=\"0\"/>" +
               $"<hp:rotationInfo angle=\"0\" centerX=\"{w / 2}\" centerY=\"{h / 2}\" rotateimage=\"1\"/>" +
               IdentityRendering +
               $"<hc:img binaryItemIDRef=\"{binaryId}\" bright=\"0\" contrast=\"0\" effect=\"REAL_PIC\" alpha=\"0\"/>" +
               $"<hp:imgRect><hc:pt0 x=\"0\" y=\"0\"/><hc:pt1 x=\"{w}\" y=\"0\"/><hc:pt2 x=\"{w}\" y=\"{h}\"/><hc:pt3 x=\"0\" y=\"{h}\"/></hp:imgRect>" +
               "<hp:imgClip left=\"0\" right=\"0\" top=\"0\" bottom=\"0\"/><hp:inMargin left=\"0\" right=\"0\" top=\"0\" bottom=\"0\"/>" +
               "<hp:imgDim dimwidth=\"0\" dimheight=\"0\"/><hp:effects/>" +
               $"<hp:sz width=\"{w}\" widthRelTo=\"ABSOLUTE\" height=\"{h}\" heightRelTo=\"ABSOLUTE\" protect=\"0\"/>" +
               Position(image.Anchor) +
               "<hp:outMargin left=\"0\" right=\"0\" top=\"0\" bottom=\"0\"/><hp:shapeComment/>" +
               "</hp:pic>";
    }

    // ───────────────────────── Equations ─────────────────────────

    /// <summary>Space left and right of an equation (as 한글 inserts them).</summary>
    private const int EquationMargin = 56;

    /// <summary>
    /// A 한글 equation laid out like a character. The box is the size EquationScript estimates for
    /// the script, near enough that a reader that fits the equation to it doesn't distort it; baseLine is where the text line runs, in percent of the
    /// height from the top.
    /// </summary>
    private string Equation(HEquation equation, string charPrBase)
    {
        var size = Math.Max(100, equation.Format.Size ?? BaseSize(charPrBase));
        var box = EquationScript.Measure(equation.Math, size);
        var width = Math.Max(1, (int)Math.Ceiling(box.Width));
        var height = Math.Max(1, (int)Math.Ceiling(box.Height));
        var baseline = box.Height > 0 ? Math.Clamp((int)Math.Round(box.Baseline * 100 / box.Height), 0, 100) : 85;
        var id = NextId();
        return $"<hp:equation id=\"{id}\" zOrder=\"{_zOrder++}\" numberingType=\"EQUATION\" textWrap=\"TOP_AND_BOTTOM\" textFlow=\"BOTH_SIDES\" lock=\"0\" dropcapstyle=\"None\" " +
               $"version=\"Equation Version 60\" baseLine=\"{baseline}\" textColor=\"{equation.Format.Color ?? "#000000"}\" baseUnit=\"{size}\" lineMode=\"CHAR\" font=\"HYhwpEQ\">" +
               $"<hp:sz width=\"{width}\" widthRelTo=\"ABSOLUTE\" height=\"{height}\" heightRelTo=\"ABSOLUTE\" protect=\"0\"/>" +
               Position(null) +
               // The comment (alternative text) is the linear form. Never an empty element: a reader that takes
               // an empty <hp:shapeComment/> up to the next closing tag loses the rest of the section.
               $"<hp:outMargin left=\"{EquationMargin}\" right=\"{EquationMargin}\" top=\"0\" bottom=\"0\"/><hp:shapeComment>{Escape(equation.Text)}</hp:shapeComment>" +
               $"<hp:script>{Escape(EquationScript.Script(equation.Math))}</hp:script></hp:equation>";
    }

    /// <summary>hp:pos: inline objects are laid out like a character; floating ones use the anchor.</summary>
    private string Position(HAnchor? anchor)
    {
        if (anchor is null)
            return "<hp:pos treatAsChar=\"1\" affectLSpacing=\"0\" flowWithText=\"1\" allowOverlap=\"1\" holdAnchorAndSO=\"0\" vertRelTo=\"PARA\" horzRelTo=\"COLUMN\" vertAlign=\"TOP\" horzAlign=\"LEFT\" vertOffset=\"0\" horzOffset=\"0\"/>";
        anchor = NonNegative(anchor);
        var flowWithText = anchor.VerticalRelativeTo == "PARA" ? 1 : 0;
        return $"<hp:pos treatAsChar=\"0\" affectLSpacing=\"0\" flowWithText=\"{flowWithText}\" allowOverlap=\"{(anchor.AllowOverlap ? 1 : 0)}\" holdAnchorAndSO=\"0\" " +
               $"vertRelTo=\"{anchor.VerticalRelativeTo}\" horzRelTo=\"{anchor.HorizontalRelativeTo}\" vertAlign=\"{anchor.VerticalAlign}\" horzAlign=\"{anchor.HorizontalAlign}\" " +
               $"vertOffset=\"{anchor.VerticalOffset}\" horzOffset=\"{anchor.HorizontalOffset}\"/>";
    }

    /// <summary>
    /// Object offsets are unsigned in the 한글 format (HWPUNIT), and readers fail on negative values. An object
    /// reaching into the margin is re-anchored to the paper edge, which keeps it in place; one above its paragraph
    /// (which has no paper-relative equivalent) moves down to the paragraph.
    /// </summary>
    private HAnchor NonNegative(HAnchor anchor)
    {
        if (anchor.HorizontalOffset < 0)
        {
            anchor = anchor.HorizontalRelativeTo is "PAGE" or "COLUMN" && anchor.HorizontalAlign == "LEFT"
                ? anchor with { HorizontalRelativeTo = "PAPER", HorizontalOffset = Math.Max(0, _pageLeft + anchor.HorizontalOffset) }
                : anchor with { HorizontalOffset = 0 };
        }
        if (anchor.VerticalOffset < 0)
        {
            anchor = anchor.VerticalRelativeTo == "PAGE" && anchor.VerticalAlign == "TOP"
                ? anchor with { VerticalRelativeTo = "PAPER", VerticalOffset = Math.Max(0, _pageTop + anchor.VerticalOffset) }
                : anchor with { VerticalOffset = 0 };
        }
        return anchor;
    }

    // ───────────────────────── Text boxes ─────────────────────────

    private string TextBox(HTextBox box)
    {
        var id = NextId();
        var (w, h) = (box.Width, box.Height);
        var verticalAlign = box.VerticalAlign switch
        {
            HVerticalAlign.Center => "CENTER",
            HVerticalAlign.Bottom => "BOTTOM",
            _ => "TOP",
        };

        // Readers lay out (and align) the text within textWidth, so it is the box minus its margins.
        var outerWidth = _width;
        _width = Math.Max(1000, w - box.Padding.Left - box.Padding.Right);
        var content = SubList(box.Blocks, verticalAlign, _width, Math.Max(0, h - box.Padding.Top - box.Padding.Bottom));
        _width = outerWidth;
        var text = $"<hp:drawText lastWidth=\"{w}\" name=\"\" editable=\"0\">{content}" +
                   $"<hp:textMargin left=\"{box.Padding.Left}\" right=\"{box.Padding.Right}\" top=\"{box.Padding.Top}\" bottom=\"{box.Padding.Bottom}\"/></hp:drawText>";

        // A free-form shape with text: a polygon, an open one a curve (a connector has no text); several outlines a group.
        var path = box is { Shape: HShapeKind.Path, Geometry.Path: { } drawn } ? OpenPaths.EvenOdd(drawn) : null;
        var geometry = path is null ? null : box.Geometry! with { Path = path };
        if (path?.More is not null && (box.Line.Style != HBorderStyle.None || !path.Filled))
            return Group(geometry!, w, h, box.Anchor, (box.Fill, box.Gradient), (box.Line, box.Head, box.Tail), text);
        var open = path is { Filled: false };
        var ellipse = box.Shape == HShapeKind.Ellipse;
        var (element, extra) = path is not null ? (open ? "curve" : "polygon", "")
            : ellipse ? ("ellipse", " intervalDirty=\"0\" hasArcPr=\"0\" arcType=\"NORMAL\"")
            : ("rect", $" ratio=\"{box.CornerRatio}\"");
        var sb = new StringBuilder();
        sb.Append($"<hp:{element} id=\"{id}\" zOrder=\"{_zOrder++}\" numberingType=\"NONE\" textWrap=\"{box.Anchor?.Wrap ?? "TOP_AND_BOTTOM"}\" textFlow=\"BOTH_SIDES\" lock=\"0\" dropcapstyle=\"None\" href=\"\" groupLevel=\"0\" instid=\"{id}\"{extra}>");
        sb.Append("<hp:offset x=\"0\" y=\"0\"/>");
        sb.Append($"<hp:orgSz width=\"{w}\" height=\"{h}\"/><hp:curSz width=\"0\" height=\"0\"/>");
        sb.Append("<hp:flip horizontal=\"0\" vertical=\"0\"/>");
        sb.Append($"<hp:rotationInfo angle=\"0\" centerX=\"{w / 2}\" centerY=\"{h / 2}\" rotateimage=\"1\"/>");
        sb.Append(IdentityRendering);
        sb.Append(open ? LineShape(box.Line, box.Head, box.Tail) : LineShape(box.Line));
        if (!open)
            sb.Append(FillBrush(box.Fill, box.Gradient));
        sb.Append("<hp:shadow type=\"NONE\" color=\"#B2B2B2\" offsetX=\"0\" offsetY=\"0\" alpha=\"0\"/>");
        sb.Append(text);
        sb.Append(open ? Segments(Scaled(OpenPaths.Flattened(path!), geometry!, w, h))
            : path is not null ? PolygonGeometry(geometry!, w, h)
            : ellipse ? EllipseGeometry(w, h) : RectangleGeometry(w, h));
        sb.Append($"<hp:sz width=\"{w}\" widthRelTo=\"ABSOLUTE\" height=\"{h}\" heightRelTo=\"ABSOLUTE\" protect=\"0\"/>");
        sb.Append(Position(box.Anchor));
        sb.Append("<hp:outMargin left=\"0\" right=\"0\" top=\"0\" bottom=\"0\"/>");
        sb.Append($"</hp:{element}>");
        return sb.ToString();
    }

    private static string RectangleGeometry(int w, int h) =>
        $"<hc:pt0 x=\"0\" y=\"0\"/><hc:pt1 x=\"{w}\" y=\"0\"/><hc:pt2 x=\"{w}\" y=\"{h}\"/><hc:pt3 x=\"0\" y=\"{h}\"/>";

    private static string EllipseGeometry(int w, int h) =>
        $"<hc:center x=\"{w / 2}\" y=\"{h / 2}\"/><hc:ax1 x=\"{w}\" y=\"{h / 2}\"/><hc:ax2 x=\"{w / 2}\" y=\"0\"/>" +
        "<hc:start1 x=\"0\" y=\"0\"/><hc:end1 x=\"0\" y=\"0\"/><hc:start2 x=\"0\" y=\"0\"/><hc:end2 x=\"0\" y=\"0\"/>";

    // ───────────────────────── Shapes ─────────────────────────

    private string Shape(HShape shape)
    {
        if (shape.Kind == HShapeKind.Path && shape.Geometry?.Path is null)
            return "";
        var w = Math.Max(1, shape.Width);
        var h = Math.Max(1, shape.Height);
        // Several contours: 한글's polygon is one ring, so its outlines are drawn on their own, in a group; without an
        // outline the ring alone says it.
        if (shape is { Kind: HShapeKind.Path, Geometry: { Path: { More: not null } contours } geometry })
        {
            contours = OpenPaths.EvenOdd(contours);
            if (!contours.Filled && shape.Line.Style == HBorderStyle.None)
                return ""; // lines without a line
            if (contours.More is not null && (shape.Line.Style != HBorderStyle.None || !contours.Filled))
                return Group(geometry with { Path = contours }, w, h, shape.Anchor, (shape.Fill, shape.Gradient), (shape.Line, shape.Head, shape.Tail));
        }
        var id = NextId();
        var closed = shape is { Kind: HShapeKind.Path, Geometry.Path.Filled: true };
        var open = shape.Kind is HShapeKind.Line || shape.Kind == HShapeKind.Path && !closed;
        var (element, extra) = shape.Kind switch
        {
            HShapeKind.Ellipse => ("ellipse", " intervalDirty=\"0\" hasArcPr=\"0\" arcType=\"NORMAL\""),
            HShapeKind.Line => ("line", " isReverseHV=\"0\""),
            HShapeKind.Path when closed => ("polygon", ""),
            HShapeKind.Path => ("connectLine", $" type=\"{ConnectorType(shape)}\""),
            _ => ("rect", $" ratio=\"{shape.CornerRatio}\""),
        };

        var sb = new StringBuilder();
        sb.Append($"<hp:{element} id=\"{id}\" zOrder=\"{_zOrder++}\" numberingType=\"NONE\" textWrap=\"{shape.Anchor?.Wrap ?? "TOP_AND_BOTTOM"}\" textFlow=\"BOTH_SIDES\" lock=\"0\" dropcapstyle=\"None\" href=\"\" groupLevel=\"0\" instid=\"{id}\"{extra}>");
        sb.Append("<hp:offset x=\"0\" y=\"0\"/>");
        sb.Append($"<hp:orgSz width=\"{w}\" height=\"{h}\"/><hp:curSz width=\"0\" height=\"0\"/>");
        sb.Append("<hp:flip horizontal=\"0\" vertical=\"0\"/>");
        sb.Append($"<hp:rotationInfo angle=\"0\" centerX=\"{w / 2}\" centerY=\"{h / 2}\" rotateimage=\"1\"/>");
        sb.Append(IdentityRendering);
        sb.Append(open ? LineShape(shape.Line, shape.Head, shape.Tail) : LineShape(shape.Line));
        if (!open)
            sb.Append(FillBrush(shape.Fill, shape.Gradient));
        sb.Append("<hp:shadow type=\"NONE\" color=\"#B2B2B2\" offsetX=\"0\" offsetY=\"0\" alpha=\"0\"/>");
        switch (shape.Kind)
        {
            case HShapeKind.Line:
                {
                    // A line runs corner to corner of its box; flips choose which corners.
                    var (x1, x2) = shape.FlipHorizontal ? (shape.Width, 0) : (0, shape.Width);
                    var (y1, y2) = shape.FlipVertical ? (shape.Height, 0) : (0, shape.Height);
                    sb.Append($"<hc:startPt x=\"{x1}\" y=\"{y1}\"/><hc:endPt x=\"{x2}\" y=\"{y2}\"/>");
                    break;
                }
            case HShapeKind.Path when closed:
                sb.Append(PolygonGeometry(shape.Geometry!, w, h));
                break;
            case HShapeKind.Path:
                sb.Append(ConnectorGeometry(shape.Geometry!, w, h));
                break;
            case HShapeKind.Ellipse:
                sb.Append(EllipseGeometry(w, h));
                break;
            default:
                sb.Append(RectangleGeometry(w, h));
                break;
        }
        sb.Append($"<hp:sz width=\"{w}\" widthRelTo=\"ABSOLUTE\" height=\"{h}\" heightRelTo=\"ABSOLUTE\" protect=\"0\"/>");
        sb.Append(Position(shape.Anchor));
        sb.Append("<hp:outMargin left=\"0\" right=\"0\" top=\"0\" bottom=\"0\"/>");
        sb.Append($"</hp:{element}>");
        return sb.ToString();
    }

    /// <summary>
    /// A path of several contours with an outline as a group (묶음 개체, hp:container): the filled inside as one polygon
    /// without an outline (OpenPaths.OneRing), then each contour's outline, a closed one as a polygon without a fill, an
    /// open one as a curve of straight pieces with the arrowheads. The first of them has the <paramref name="text"/>
    /// (hp:drawText) and, for its margins, the whole box.
    /// </summary>
    private string Group(HGeometry geometry, int w, int h, HAnchor? anchor, (string? Color, HGradient? Gradient) inside, (HBorder Border, HArrow? Head, HArrow? Tail) line, string text = "")
    {
        var path = geometry.Path!;
        void Add(StringBuilder to, string element, List<HPoint> corners, string outline, string fill)
        {
            to.Append(Member(element, Scaled(corners, geometry, w, h), outline, fill, text, text.Length > 0 ? (0, 0, w, h) : null));
            text = "";
        }
        var id = NextId();
        var sb = new StringBuilder();
        sb.Append($"<hp:container id=\"{id}\" zOrder=\"{_zOrder++}\" numberingType=\"NONE\" textWrap=\"{anchor?.Wrap ?? "TOP_AND_BOTTOM"}\" textFlow=\"BOTH_SIDES\" lock=\"0\" dropcapstyle=\"None\" href=\"\" groupLevel=\"0\" instid=\"{id}\">");
        sb.Append("<hp:offset x=\"0\" y=\"0\"/>");
        sb.Append($"<hp:orgSz width=\"{w}\" height=\"{h}\"/><hp:curSz width=\"0\" height=\"0\"/>");
        sb.Append("<hp:flip horizontal=\"0\" vertical=\"0\"/>");
        sb.Append($"<hp:rotationInfo angle=\"0\" centerX=\"{w / 2}\" centerY=\"{h / 2}\" rotateimage=\"1\"/>");
        sb.Append(IdentityRendering);
        var brush = FillBrush(inside.Color, inside.Gradient);
        if (path.Filled && (brush.Length > 0 || text.Length > 0))
            Add(sb, "polygon", OpenPaths.OneRing(path), LineShape(HBorder.None), brush);
        foreach (var contour in line.Border.Style != HBorderStyle.None || text.Length > 0 ? path.Contours : [])
        {
            var corners = OpenPaths.Flattened(contour);
            if (contour.Closed && corners[^1] != corners[0])
                corners.Add(corners[0]);
            Add(sb, contour.Closed ? "polygon" : "curve", corners, path.Filled ? LineShape(line.Border) : LineShape(line.Border, line.Head, line.Tail), "");
        }
        sb.Append($"<hp:sz width=\"{w}\" widthRelTo=\"ABSOLUTE\" height=\"{h}\" heightRelTo=\"ABSOLUTE\" protect=\"0\"/>");
        sb.Append(Position(anchor));
        sb.Append("<hp:outMargin left=\"0\" right=\"0\" top=\"0\" bottom=\"0\"/>");
        return sb.Append("</hp:container>").ToString();
    }

    /// <summary>Points of a path in its box as it is written.</summary>
    private static List<HPoint> Scaled(List<HPoint> points, HGeometry geometry, int w, int h)
    {
        var (sx, sy) = (geometry.Width > 0 ? w / (double)geometry.Width : 1, geometry.Height > 0 ? h / (double)geometry.Height : 1);
        return [.. points.Select(p => new HPoint(OpenPaths.Round(p.X * sx), OpenPaths.Round(p.Y * sy)))];
    }

    /// <summary>hp:seg of a curve made of straight pieces through <paramref name="corners"/>.</summary>
    private static string Segments(List<HPoint> corners) => string.Concat(corners.Zip(corners.Skip(1),
        (a, b) => $"<hp:seg type=\"LINE\" x1=\"{a.X}\" y1=\"{a.Y}\" x2=\"{b.X}\" y2=\"{b.Y}\"/>"));

    /// <summary>
    /// A polygon (hc:pt corners) or a curve of straight pieces (hp:seg) in a group, in <paramref name="area"/> or the box of
    /// its corners: the offset in the group is in hp:offset and in the translation, and the rendering has the group's scale
    /// and rotation, then its own.
    /// </summary>
    private string Member(string element, List<HPoint> corners, string line, string fill, string text, (int Left, int Top, int Width, int Height)? area)
    {
        var (left, top) = area is { } given ? (given.Left, given.Top) : (corners.Min(p => p.X), corners.Min(p => p.Y));
        var (w, h) = area is { } box ? (box.Width, box.Height) : (Math.Max(1, corners.Max(p => p.X) - left), Math.Max(1, corners.Max(p => p.Y) - top));
        const string Scale = "<hc:scaMatrix e1=\"1\" e2=\"0\" e3=\"0\" e4=\"0\" e5=\"1\" e6=\"0\"/><hc:rotMatrix e1=\"1\" e2=\"0\" e3=\"0\" e4=\"0\" e5=\"1\" e6=\"0\"/>";
        var id = NextId();
        var sb = new StringBuilder();
        sb.Append($"<hp:{element} id=\"{id}\" zOrder=\"{_zOrder++}\" numberingType=\"NONE\" textWrap=\"TOP_AND_BOTTOM\" textFlow=\"BOTH_SIDES\" lock=\"0\" dropcapstyle=\"None\" href=\"\" groupLevel=\"1\" instid=\"{id}\">");
        sb.Append($"<hp:offset x=\"{left}\" y=\"{top}\"/>");
        sb.Append($"<hp:orgSz width=\"{w}\" height=\"{h}\"/><hp:curSz width=\"0\" height=\"0\"/>");
        sb.Append("<hp:flip horizontal=\"0\" vertical=\"0\"/>");
        sb.Append($"<hp:rotationInfo angle=\"0\" centerX=\"{w / 2}\" centerY=\"{h / 2}\" rotateimage=\"1\"/>");
        sb.Append($"<hp:renderingInfo><hc:transMatrix e1=\"1\" e2=\"0\" e3=\"{left}\" e4=\"0\" e5=\"1\" e6=\"{top}\"/>{Scale}{Scale}</hp:renderingInfo>");
        sb.Append(line).Append(fill);
        sb.Append("<hp:shadow type=\"NONE\" color=\"#B2B2B2\" offsetX=\"0\" offsetY=\"0\" alpha=\"0\"/>");
        sb.Append(text);
        List<HPoint> own = [.. corners.Select(p => new HPoint(p.X - left, p.Y - top))];
        sb.Append(element == "polygon" ? string.Concat(own.Select(p => $"<hc:pt x=\"{p.X}\" y=\"{p.Y}\"/>")) : Segments(own));
        return sb.Append($"</hp:{element}>").ToString();
    }

    /// <summary>
    /// An open path as a 한글 connector: curved (ARC_*) when it is cubics alone joined halfway between their controls
    /// (DrawingML's curved connectors are), which its controls then say; else bent (STROKE_*) through its corners, a
    /// curve in it flattened into straight pieces. ONEWAY / BOTH follow the arrowheads.
    /// </summary>
    private static string ConnectorType(HShape shape)
    {
        var curved = shape.Geometry?.Path is { } path && OpenPaths.Smooth(path);
        var arrows = shape.Head is not null && shape.Tail is not null ? "BOTH" : shape.Head is not null || shape.Tail is not null ? "ONEWAY" : "NOARROW";
        return (curved ? "ARC_" : "STROKE_") + arrows;
    }

    /// <summary>
    /// hp:startPt, hp:endPt and hp:controlPoints of a connector in its box: the start (type 3), the points between
    /// (type 2: corners, or a curved connector's Bézier controls) and the end (type 26). Not attached to any object.
    /// </summary>
    private static string ConnectorGeometry(HGeometry geometry, int w, int h)
    {
        var path = geometry.Path!;
        var (sx, sy) = (geometry.Width > 0 ? w / (double)geometry.Width : 1, geometry.Height > 0 ? h / (double)geometry.Height : 1);
        string Point(string element, HPoint p, string more) =>
            $"<hp:{element} x=\"{OpenPaths.Round(p.X * sx)}\" y=\"{OpenPaths.Round(p.Y * sy)}\"{more}/>";
        var between = OpenPaths.Smooth(path)
            ? path.Segments.SelectMany(s => new[] { s.Control1!.Value, s.Control2!.Value }).ToList()
            : OpenPaths.Flattened(path)[1..^1];
        var sb = new StringBuilder();
        sb.Append(Point("startPt", path.Start, " subjectIDRef=\"0\" subjectIdx=\"0\""));
        sb.Append(Point("endPt", path.End, " subjectIDRef=\"0\" subjectIdx=\"0\""));
        sb.Append("<hp:controlPoints>").Append(Point("point", path.Start, " type=\"3\""));
        foreach (var point in between)
            sb.Append(Point("point", point, " type=\"2\""));
        return sb.Append(Point("point", path.End, " type=\"26\"")).Append("</hp:controlPoints>").ToString();
    }

    /// <summary>
    /// The corners (hc:pt) of a closed path as a 한글 polygon in its box, its curves flattened into straight pieces and
    /// the first corner again at the end, as 한글 writes a polygon that closes; several contours in one ring.
    /// </summary>
    private static string PolygonGeometry(HGeometry geometry, int w, int h)
    {
        var corners = Scaled(OpenPaths.OneRing(OpenPaths.EvenOdd(geometry.Path!)), geometry, w, h);
        return string.Concat(corners.Select(p => $"<hc:pt x=\"{p.X}\" y=\"{p.Y}\"/>"));
    }

    /// <summary>
    /// Outline of a drawing object with a line's arrowheads; the width is in HWPUNIT here (33 ≈ 0.12 mm), not a named
    /// width. An open arrowhead (two strokes), which 한글 has none of, is written as an arrow.
    /// </summary>
    private static string LineShape(HBorder line, HArrow? head = null, HArrow? tail = null)
    {
        var none = line.Style == HBorderStyle.None;
        var width = none ? 0 : Math.Max(1, (int)Math.Round(line.WidthMm * HwpxUnits.PerMm));
        static string Style(HArrow? arrow) => arrow switch
        {
            null => "NORMAL",
            { Kind: HArrowKind.Spear } => "SPEAR",
            { Kind: HArrowKind.Stealth } => "CONCAVE_ARROW",
            { Kind: HArrowKind.Diamond } => arrow.Hollow ? "EMPTY_DIAMOND" : "FILLED_DIAMOND",
            { Kind: HArrowKind.Oval } => arrow.Hollow ? "EMPTY_CIRCLE" : "FILLED_CIRCLE",
            { Kind: HArrowKind.Square } => arrow.Hollow ? "EMPTY_BOX" : "FILLED_BOX",
            _ => "ARROW",
        };
        static string Size(HArrow? arrow) => arrow is null ? "MEDIUM_MEDIUM" : $"{Name(arrow.Width)}_{Name(arrow.Length)}";
        static string Name(HArrowSize size) => size switch
        {
            HArrowSize.Small => "SMALL",
            HArrowSize.Large => "LARGE",
            _ => "MEDIUM",
        };
        static string Fill(HArrow? arrow) => arrow is { Hollow: true } ? "0" : "1";
        return $"<hp:lineShape color=\"{line.Color}\" width=\"{width}\" style=\"{(none ? "NONE" : LineType(line.Style))}\" endCap=\"FLAT\" " +
               $"headStyle=\"{Style(head)}\" tailStyle=\"{Style(tail)}\" headfill=\"{Fill(head)}\" tailfill=\"{Fill(tail)}\" " +
               $"headSz=\"{Size(head)}\" tailSz=\"{Size(tail)}\" outlineStyle=\"NORMAL\" alpha=\"0\"/>";
    }

    /// <summary>hc:fillBrush holds exactly one of winBrush (solid) or gradation; no brush = transparent.</summary>
    private static string FillBrush(string? fill, HGradient? gradient)
    {
        if (gradient is { Colors.Count: >= 2 })
        {
            var colors = string.Concat(gradient.Colors.Select(c => $"<hc:color value=\"{c}\"/>"));
            return $"<hc:fillBrush><hc:gradation type=\"LINEAR\" angle=\"{gradient.Angle}\" centerX=\"50\" centerY=\"50\" step=\"255\" colorNum=\"{gradient.Colors.Count}\" stepCenter=\"50\" alpha=\"0\">{colors}</hc:gradation></hc:fillBrush>";
        }
        return fill is null ? "" : $"<hc:fillBrush><hc:winBrush faceColor=\"{fill}\" hatchColor=\"#000000\" alpha=\"0\"/></hc:fillBrush>";
    }

    // ───────────────────────── Notes ─────────────────────────

    private string Note(HNote note)
    {
        var kind = note.Endnote ? "endNote" : "footNote";
        var number = note.Endnote ? ++_endnotes : ++_footnotes;
        var previousBase = _base;
        _base = _footnoteStyle ?? _base;

        // The number is an autoNum control at the start of the note's first paragraph (as 한글 writes it).
        var numberRun = $"<hp:run charPrIDRef=\"{_base.CharPrId}\">" +
                        AutoNumber(note.Endnote ? "ENDNOTE" : "FOOTNOTE", number, ")") +
                        "<hp:t> </hp:t></hp:run>";
        var content = WithoutMemos(() => SubList(note.Blocks, "TOP", leadingRun: numberRun));
        _base = previousBase;
        return $"<hp:ctrl><hp:{kind} number=\"{number}\" suffixChar=\"41\" instId=\"{NextId()}\">{content}</hp:{kind}></hp:ctrl>";
    }

    /// <summary>Automatic number: PAGE, TOTAL_PAGE, FOOTNOTE or ENDNOTE (<paramref name="number"/> is a display cache).</summary>
    private static string AutoNumber(string type, int number, string suffix) =>
        $"<hp:ctrl><hp:autoNum num=\"{number}\" numType=\"{type}\">" +
        $"<hp:autoNumFormat type=\"DIGIT\" userChar=\"\" prefixChar=\"\" suffixChar=\"{Escape(suffix)}\" supscript=\"0\"/>" +
        "</hp:autoNum></hp:ctrl>";

    // ───────────────────────── Hyperlinks ─────────────────────────

    /// <summary>
    /// A HYPERLINK field as 한글 stores it: the target in "Command" with ':', '?', ';' and '#' escaped, followed by
    /// a kind tail (";1;0;0;" web, ";2;0;0" mail, "?name;0;0;0;" bookmark in this document).
    /// </summary>
    private static string FieldBegin(int id, string target)
    {
        static string Escaped(string text) =>
            string.Concat(text.Select(c => c is ':' or '?' or ';' or '#' ? "\\" + c : c.ToString()));

        string command, category;
        string? path = null;
        if (target.StartsWith('#'))
        {
            command = "?" + Escaped(target[1..]) + ";0;0;0;";
            category = "HWPHYPERLINK_TYPE_HWP";
        }
        else if (target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            (command, path, category) = (target + ";2;0;0", target, "HWPHYPERLINK_TYPE_EMAIL");
        }
        else
        {
            (command, path, category) = (Escaped(target) + ";1;0;0;", target, "HWPHYPERLINK_TYPE_URL");
        }

        var parameters = new StringBuilder();
        parameters.Append("<hp:integerParam name=\"Prop\">0</hp:integerParam>");
        parameters.Append($"<hp:stringParam name=\"Command\">{Escape(command)}</hp:stringParam>");
        if (path is not null)
            parameters.Append($"<hp:stringParam name=\"Path\">{Escape(path)}</hp:stringParam>");
        parameters.Append($"<hp:stringParam name=\"Category\">{category}</hp:stringParam>");
        parameters.Append("<hp:stringParam name=\"TargetType\">HWPHYPERLINK_TARGET_BOOKMARK</hp:stringParam>");
        parameters.Append("<hp:stringParam name=\"DocOpenType\">HWPHYPERLINK_JUMP_CURRENTTAB</hp:stringParam>");

        return $"<hp:ctrl><hp:fieldBegin id=\"{id}\" type=\"HYPERLINK\" name=\"\" editable=\"0\" dirty=\"1\" zorder=\"-1\" fieldid=\"{HyperlinkFieldId}\">" +
               $"<hp:parameters cnt=\"{(path is null ? 5 : 6)}\" name=\"\">{parameters}</hp:parameters></hp:fieldBegin></hp:ctrl>";
    }
}
