// SVG renderer for draw.io diagrams (#1220).
//
// Draws a DrawIoPage to standalone, well-formed SVG with invariant numeric formatting: shapes (rectangles, rounded
// rectangles, ellipses, rhombuses, triangles, hexagons, cylinders, parallelograms, process, document, cloud, actor,
// note, swimlane, text, and embedded data: images), connectors (straight, waypoints, and orthogonal L/Z routing with
// shape boundary clipping, SVG <marker> arrowheads, and edge labels), wrapped/aligned text, rotation, and opacity.
// Output files are written via a sibling temp file so a failure never overwrites an existing file.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Cad;
using Filee.Engines.Vector.Canvas;

namespace Filee.Engines.Vector.DrawIo;

/// <summary>Renders a <see cref="DrawIoPage"/> to SVG.</summary>
internal static class DrawIoSvg
{
    /// <summary>Margin added around the bounding box of visible cells, in diagram pixels.</summary>
    public const double Margin = 16;

    /// <summary>Maximum rendered diagram width or height in pixels.</summary>
    public const double MaxExtent = 200_000;

    /// <summary>Maximum SVG character length written (96 MB, matching CanvasSvg).</summary>
    public const int MaxSvgLength = 96 * 1024 * 1024;

    /// <summary>Maximum wrapped lines emitted for one label.</summary>
    private const int MaxLinesPerLabel = 500;

    private const double LabelPadding = 4;
    private const double LineHeightFactor = 1.25;

    /// <summary>
    /// Renders the first page of <paramref name="file"/> that has something to draw as SVG text. An empty page is passed
    /// over, as the PDF does, so a diagram on the second page isn't refused.
    /// </summary>
    public static string RenderFirstPage(DrawIoFile file, CancellationToken ct = default)
    {
        foreach (var page in file.Pages)
        {
            try
            {
                return Render(page, ct);
            }
            catch (ConversionRefusedException ex) when (ex.ErrorKey == "error.drawio_empty")
            {
            }
        }
        throw new ConversionRefusedException("error.drawio_empty");
    }

    /// <summary>Renders the first drawn page of <paramref name="file"/> to <paramref name="outputPath"/> atomically.</summary>
    public static void WriteSvg(DrawIoFile file, string outputPath, CancellationToken ct = default)
    {
        var svg = RenderFirstPage(file, ct);
        WriteAtomically(outputPath, svg, ct);
    }

    /// <summary>Renders <paramref name="page"/> as standalone SVG text.</summary>
    public static string Render(DrawIoPage page, CancellationToken ct = default)
    {
        var routedEdges = new List<RoutedEdge>(page.Edges.Count);
        foreach (var edge in page.Edges)
        {
            ct.ThrowIfCancellationRequested();
            if (RouteEdge(edge, page.VerticesById) is { } routed)
                routedEdges.Add(routed);
        }

        var bounds = ComputeBounds(page.Vertices, routedEdges);
        if (bounds is null)
            throw new ConversionRefusedException("error.drawio_empty");

        var (minX, minY, maxX, maxY) = bounds.Value;
        var vbX = minX - Margin;
        var vbY = minY - Margin;
        var width = maxX - minX + 2 * Margin;
        var height = maxY - minY + 2 * Margin;

        if (!double.IsFinite(vbX) || !double.IsFinite(vbY)
            || !double.IsFinite(width) || !double.IsFinite(height)
            || width <= 0 || height <= 0)
            throw new ConversionRefusedException("error.drawio_not_drawio");

        if (width > MaxExtent || height > MaxExtent)
            throw new ConversionRefusedException("error.drawio_too_large", $"{Math.Ceiling(Math.Max(width, height)).ToString("0", CultureInfo.InvariantCulture)}");

        var markers = new MarkerRegistry();
        var body = new SvgBuffer();

        if (page.Background is not null)
        {
            body.Append($"""<rect x="{N(vbX)}" y="{N(vbY)}" width="{N(width)}" height="{N(height)}" fill="{page.Background}"/>""");
        }

        // Draw vertices in document z-order (containers/groups naturally precede their children).
        foreach (var vertex in page.Vertices)
        {
            ct.ThrowIfCancellationRequested();
            DrawVertex(body, vertex);
        }

        // Draw edges and their arrowheads, then edge labels on top.
        foreach (var edge in routedEdges)
        {
            ct.ThrowIfCancellationRequested();
            DrawEdge(body, edge, markers);
        }

        foreach (var edge in routedEdges)
        {
            ct.ThrowIfCancellationRequested();
            DrawEdgeLabels(body, edge);
        }

        var hasImages = page.Vertices.Any(v => v.Style.Shape == DrawIoShape.Image && v.Style.ImageDataUri is not null);
        var root = new SvgBuffer();
        root.Append("""<svg xmlns="http://www.w3.org/2000/svg" """);
        if (hasImages)
            root.Append("""xmlns:xlink="http://www.w3.org/1999/xlink" """);
        root.Append($"""width="{N(width)}" height="{N(height)}" viewBox="{N(vbX)} {N(vbY)} {N(width)} {N(height)}">""");

        if (markers.HasMarkers)
        {
            root.Append("<defs>");
            markers.WriteTo(root);
            root.Append("</defs>");
        }

        root.Append(body.ToString());
        root.Append("</svg>");
        return root.ToString();
    }

    // ───────────────────────── Vertices ─────────────────────────

    private static void DrawVertex(SvgBuffer svg, DrawIoVertex vertex)
    {
        var style = vertex.Style;
        var hasBox = vertex.Width > 0 && vertex.Height > 0;
        var hasLabel = vertex.Label.Length > 0;
        if (!hasBox && !hasLabel)
            return;

        var needsGroup = style.Rotation != 0 || style.Opacity < 0.999;
        if (needsGroup)
        {
            svg.Append("<g");
            if (style.Rotation != 0)
                svg.Append($""" transform="rotate({N(style.Rotation)} {N(vertex.CenterX)} {N(vertex.CenterY)})" """);
            if (style.Opacity < 0.999)
                svg.Append($""" opacity="{N(style.Opacity)}" """);
            svg.Append(">");
        }

        if (hasBox)
            DrawShape(svg, vertex);

        if (hasLabel)
            DrawVertexLabel(svg, vertex);

        if (needsGroup)
            svg.Append("</g>");
    }

    private static void DrawShape(SvgBuffer svg, DrawIoVertex v)
    {
        var s = v.Style;
        var x = v.X;
        var y = v.Y;
        var w = v.Width;
        var h = v.Height;

        switch (s.Shape)
        {
            case DrawIoShape.Group:
            case DrawIoShape.Text:
                if (s.FillColor is not null || s.StrokeColor is not null)
                    EmitRect(svg, x, y, w, h, s, ComputeCornerRadius(w, h, s));
                break;

            case DrawIoShape.Image:
                if (s.FillColor is not null || s.StrokeColor is not null)
                    EmitRect(svg, x, y, w, h, s, 0);
                if (s.ImageDataUri is { } uri)
                {
                    svg.Append($"""<image x="{N(x)}" y="{N(y)}" width="{N(w)}" height="{N(h)}" preserveAspectRatio="xMidYMid meet" href="{uri}" xlink:href="{uri}"/>""");
                }
                break;

            case DrawIoShape.Rectangle:
                EmitRect(svg, x, y, w, h, s, ComputeCornerRadius(w, h, s));
                break;

            case DrawIoShape.Ellipse:
                svg.Append($"""<ellipse cx="{N(x + w * 0.5)}" cy="{N(y + h * 0.5)}" rx="{N(w * 0.5)}" ry="{N(h * 0.5)}" """);
                AppendPaintAttributes(svg, s);
                svg.Append("/>");
                break;

            case DrawIoShape.Rhombus:
                {
                    var pts = $"{N(x + w * 0.5)},{N(y)} {N(x + w)},{N(y + h * 0.5)} {N(x + w * 0.5)},{N(y + h)} {N(x)},{N(y + h * 0.5)}";
                    svg.Append($"""<polygon points="{pts}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    break;
                }

            case DrawIoShape.Triangle:
                {
                    var pts = s.Direction switch
                    {
                        "north" => $"{N(x + w * 0.5)},{N(y)} {N(x + w)},{N(y + h)} {N(x)},{N(y + h)}",
                        "south" => $"{N(x)},{N(y)} {N(x + w)},{N(y)} {N(x + w * 0.5)},{N(y + h)}",
                        "west" => $"{N(x)},{N(y + h * 0.5)} {N(x + w)},{N(y)} {N(x + w)},{N(y + h)}",
                        _ => $"{N(x)},{N(y)} {N(x + w)},{N(y + h * 0.5)} {N(x)},{N(y + h)}",
                    };
                    svg.Append($"""<polygon points="{pts}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    break;
                }

            case DrawIoShape.Hexagon:
                {
                    var inset = Math.Min(w * 0.25, s.Size ?? w * 0.2);
                    var pts = $"{N(x + inset)},{N(y)} {N(x + w - inset)},{N(y)} {N(x + w)},{N(y + h * 0.5)} {N(x + w - inset)},{N(y + h)} {N(x + inset)},{N(y + h)} {N(x)},{N(y + h * 0.5)}";
                    svg.Append($"""<polygon points="{pts}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    break;
                }

            case DrawIoShape.Parallelogram:
                {
                    var shift = Math.Clamp(s.Size is > 0 and <= 0.5 ? w * s.Size.Value : s.Size ?? w * 0.2, 0, w * 0.45);
                    var pts = $"{N(x + shift)},{N(y)} {N(x + w)},{N(y)} {N(x + w - shift)},{N(y + h)} {N(x)},{N(y + h)}";
                    svg.Append($"""<polygon points="{pts}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    break;
                }

            case DrawIoShape.Process:
                {
                    EmitRect(svg, x, y, w, h, s, ComputeCornerRadius(w, h, s));
                    var bar = Math.Min(w * 0.12, 14);
                    if (s.StrokeColor is not null && s.StrokeWidth > 0 && w > 2 * bar)
                    {
                        EmitStrokePath(svg, $"M{N(x + bar)} {N(y)} L{N(x + bar)} {N(y + h)} M{N(x + w - bar)} {N(y)} L{N(x + w - bar)} {N(y + h)}", s);
                    }
                    break;
                }

            case DrawIoShape.Cylinder:
                {
                    var ry = Math.Min(h * 0.22, (s.Size ?? 15) * 0.5);
                    var rx = w * 0.5;
                    var bodyPath = $"M{N(x)} {N(y + ry)} A{N(rx)} {N(ry)} 0 0 1 {N(x + w)} {N(y + ry)} L{N(x + w)} {N(y + h - ry)} A{N(rx)} {N(ry)} 0 0 1 {N(x)} {N(y + h - ry)} Z";
                    svg.Append($"""<path d="{bodyPath}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    if (s.StrokeColor is not null && s.StrokeWidth > 0)
                    {
                        var rimPath = $"M{N(x)} {N(y + ry)} A{N(rx)} {N(ry)} 0 0 0 {N(x + w)} {N(y + ry)}";
                        EmitStrokePath(svg, rimPath, s);
                    }
                    break;
                }

            case DrawIoShape.Document:
                {
                    var wave = Math.Min(h * 0.18, 20);
                    var baseY = y + h - wave;
                    var d = $"M{N(x)} {N(y)} L{N(x + w)} {N(y)} L{N(x + w)} {N(baseY)} "
                          + $"Q{N(x + w * 0.75)} {N(baseY - wave)} {N(x + w * 0.5)} {N(baseY)} "
                          + $"Q{N(x + w * 0.25)} {N(baseY + wave)} {N(x)} {N(baseY)} Z";
                    svg.Append($"""<path d="{d}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    break;
                }

            case DrawIoShape.Cloud:
                {
                    // Normalized cloud outline scaled to (x, y, w, h).
                    double Px(double u) => x + u * w;
                    double Py(double u) => y + u * h;
                    var d = $"M{N(Px(0.25))} {N(Py(0.25))} "
                          + $"C{N(Px(0.05))} {N(Py(0.25))} {N(Px(0.00))} {N(Py(0.50))} {N(Px(0.16))} {N(Py(0.55))} "
                          + $"C{N(Px(0.00))} {N(Py(0.66))} {N(Px(0.18))} {N(Py(0.90))} {N(Px(0.31))} {N(Py(0.80))} "
                          + $"C{N(Px(0.40))} {N(Py(1.00))} {N(Px(0.70))} {N(Py(1.00))} {N(Px(0.80))} {N(Py(0.80))} "
                          + $"C{N(Px(1.00))} {N(Py(0.80))} {N(Px(1.00))} {N(Py(0.60))} {N(Px(0.875))} {N(Py(0.50))} "
                          + $"C{N(Px(1.00))} {N(Py(0.30))} {N(Px(0.80))} {N(Py(0.10))} {N(Px(0.625))} {N(Py(0.20))} "
                          + $"C{N(Px(0.50))} {N(Py(0.05))} {N(Px(0.30))} {N(Py(0.05))} {N(Px(0.25))} {N(Py(0.25))} Z";
                    svg.Append($"""<path d="{d}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    break;
                }

            case DrawIoShape.Actor:
                {
                    var headR = Math.Min(w * 0.25, h * 0.16);
                    var cx = x + w * 0.5;
                    var headCy = y + headR;
                    var bodyTop = y + headR * 2.15;
                    var d = $"M{N(x)} {N(y + h)} C{N(x)} {N(bodyTop)} {N(x + w)} {N(bodyTop)} {N(x + w)} {N(y + h)} Z";
                    svg.Append($"""<path d="{d}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    svg.Append($"""<circle cx="{N(cx)}" cy="{N(headCy)}" r="{N(headR)}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    break;
                }

            case DrawIoShape.Note:
                {
                    var fold = Math.Min(Math.Min(w, h) * 0.3, s.Size ?? 20);
                    var bodyPath = $"M{N(x)} {N(y)} L{N(x + w - fold)} {N(y)} L{N(x + w)} {N(y + fold)} L{N(x + w)} {N(y + h)} L{N(x)} {N(y + h)} Z";
                    svg.Append($"""<path d="{bodyPath}" """);
                    AppendPaintAttributes(svg, s);
                    svg.Append("/>");
                    if (s.StrokeColor is not null && s.StrokeWidth > 0)
                    {
                        var crease = $"M{N(x + w - fold)} {N(y)} L{N(x + w - fold)} {N(y + fold)} L{N(x + w)} {N(y + fold)}";
                        EmitStrokePath(svg, crease, s);
                    }
                    break;
                }

            case DrawIoShape.Swimlane:
                {
                    var headerH = Math.Min(h, Math.Max(0, s.StartSize));
                    var radius = ComputeCornerRadius(w, h, s);
                    // Outer container (unfilled body so nested child cells stay visible, or filled with white if set).
                    svg.Append($"""<rect x="{N(x)}" y="{N(y)}" width="{N(w)}" height="{N(h)}" """);
                    if (radius > 0)
                        svg.Append($"""rx="{N(radius)}" ry="{N(radius)}" """);
                    svg.Append("""fill="none" """);
                    AppendStrokeAttributes(svg, s);
                    svg.Append("/>");

                    if (headerH > 0)
                    {
                        // Header band with fill and bottom divider.
                        EmitRect(svg, x, y, w, headerH, s, radius > 0 ? Math.Min(radius, headerH * 0.5) : 0);
                    }
                    break;
                }
        }
    }

    private static double ComputeCornerRadius(double w, double h, DrawIoStyle s)
    {
        if (!s.Rounded)
            return 0;
        var minSide = Math.Min(w, h);
        if (s.AbsoluteArcSize)
            return Math.Min(minSide * 0.5, (s.ArcSize ?? 20) * 0.5);
        var pct = (s.ArcSize ?? 15) / 100.0;
        return Math.Min(minSide * 0.5, minSide * pct);
    }

    private static void EmitRect(SvgBuffer svg, double x, double y, double w, double h, DrawIoStyle s, double radius)
    {
        svg.Append($"""<rect x="{N(x)}" y="{N(y)}" width="{N(w)}" height="{N(h)}" """);
        if (radius > 0)
            svg.Append($"""rx="{N(radius)}" ry="{N(radius)}" """);
        AppendPaintAttributes(svg, s);
        svg.Append("/>");
    }

    private static void EmitStrokePath(SvgBuffer svg, string d, DrawIoStyle s)
    {
        svg.Append($"""<path d="{d}" fill="none" """);
        AppendStrokeAttributes(svg, s);
        svg.Append("/>");
    }

    private static void AppendPaintAttributes(SvgBuffer svg, DrawIoStyle s)
    {
        svg.Append($"""fill="{s.FillColor ?? "none"}" """);
        if (s.FillColor is not null && s.FillOpacity < 0.999)
            svg.Append($"""fill-opacity="{N(s.FillOpacity)}" """);
        AppendStrokeAttributes(svg, s);
    }

    private static void AppendStrokeAttributes(SvgBuffer svg, DrawIoStyle s)
    {
        if (s.StrokeColor is null || s.StrokeWidth <= 0)
        {
            svg.Append("""stroke="none" """);
            return;
        }
        svg.Append($"""stroke="{s.StrokeColor}" stroke-width="{N(s.StrokeWidth)}" """);
        if (s.StrokeOpacity < 0.999)
            svg.Append($"""stroke-opacity="{N(s.StrokeOpacity)}" """);
        if (s.Dashed)
        {
            var pattern = s.DashPattern is { Length: > 0 } dp
                ? string.Join(' ', dp.Select(N))
                : "6 4";
            svg.Append($"""stroke-dasharray="{pattern}" """);
        }
    }

    // ───────────────────────── Labels ─────────────────────────

    private static void DrawVertexLabel(SvgBuffer svg, DrawIoVertex vertex)
    {
        var s = vertex.Style;
        var boxX = vertex.X;
        var boxY = vertex.Y;
        var boxW = vertex.Width;
        var boxH = vertex.Height;
        var vAlign = s.VerticalAlign;

        if (s.Shape == DrawIoShape.Swimlane && s.StartSize > 0)
        {
            boxH = Math.Min(vertex.Height, s.StartSize);
            vAlign = DrawIoVerticalAlign.Middle;
        }
        else if (s.Shape == DrawIoShape.Cylinder)
        {
            var topCap = Math.Min(vertex.Height * 0.28, (s.Size ?? 15) * 1.1);
            boxY += topCap;
            boxH = Math.Max(0, vertex.Height - topCap);
        }

        var lines = LayoutLines(vertex.Label, s, s.Wrap && boxW > 0 ? Math.Max(s.FontSize, boxW - 2 * LabelPadding) : null);
        if (lines.Count == 0)
            return;

        var lineHeight = s.FontSize * LineHeightFactor;
        var totalHeight = lines.Count * lineHeight;

        var firstBaseline = vAlign switch
        {
            DrawIoVerticalAlign.Top => boxY + LabelPadding + s.FontSize * 0.85,
            DrawIoVerticalAlign.Bottom => boxY + boxH - LabelPadding - totalHeight + s.FontSize * 0.85,
            _ => boxY + (boxH - totalHeight) * 0.5 + s.FontSize * 0.85,
        };

        var (anchor, x) = s.Align switch
        {
            DrawIoAlign.Left => ("start", boxX + LabelPadding),
            DrawIoAlign.Right => ("end", boxX + boxW - LabelPadding),
            _ => ("middle", boxX + boxW * 0.5),
        };

        EmitTextLines(svg, lines, x, firstBaseline, lineHeight, anchor, s);
    }

    private static void EmitTextLines(
        SvgBuffer svg,
        List<string> lines,
        double x,
        double firstBaseline,
        double lineHeight,
        string anchor,
        DrawIoStyle s)
    {
        var family = FormatFontFamily(s.FontFamily);
        for (var i = 0; i < lines.Count; i++)
        {
            var clean = CleanXmlText(lines[i]);
            if (clean.Length == 0)
                continue;
            var y = firstBaseline + i * lineHeight;
            svg.Append($"""<text x="{N(x)}" y="{N(y)}" text-anchor="{anchor}" font-family="{family}" font-size="{N(s.FontSize)}" fill="{s.FontColor}" """);
            if (s.Bold)
                svg.Append("""font-weight="bold" """);
            if (s.Italic)
                svg.Append("""font-style="italic" """);
            if (s.Underline)
                svg.Append("""text-decoration="underline" """);
            svg.Append(">");
            AppendEscapedText(svg, clean);
            svg.Append("</text>");
        }
    }

    private static List<string> LayoutLines(string label, DrawIoStyle s, double? maxWidth)
    {
        var paragraphs = label.Split('\n');
        var result = new List<string>(paragraphs.Length);

        if (maxWidth is null)
        {
            foreach (var p in paragraphs)
            {
                if (result.Count >= MaxLinesPerLabel)
                    break;
                result.Add(p);
            }
            return result;
        }

        var face = CadFonts.Resolve(s.FontFamily, s.Bold, s.Italic);
        var limit = maxWidth.Value;

        foreach (var paragraph in paragraphs)
        {
            if (result.Count >= MaxLinesPerLabel)
                break;

            if (paragraph.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }

            if (MeasureTextWidth(paragraph, face, s.FontSize) <= limit)
            {
                result.Add(paragraph);
                continue;
            }

            var current = new StringBuilder();
            foreach (var word in paragraph.Split(' '))
            {
                if (result.Count >= MaxLinesPerLabel)
                    break;

                if (current.Length == 0)
                {
                    if (MeasureTextWidth(word, face, s.FontSize) <= limit)
                    {
                        current.Append(word);
                    }
                    else
                    {
                        BreakLongWord(word, face, s.FontSize, limit, result);
                    }
                }
                else
                {
                    var candidate = current + " " + word;
                    if (MeasureTextWidth(candidate, face, s.FontSize) <= limit)
                    {
                        current.Append(' ').Append(word);
                    }
                    else
                    {
                        result.Add(current.ToString());
                        current.Clear();
                        if (result.Count >= MaxLinesPerLabel)
                            break;
                        if (MeasureTextWidth(word, face, s.FontSize) <= limit)
                            current.Append(word);
                        else
                            BreakLongWord(word, face, s.FontSize, limit, result);
                    }
                }
            }

            if (current.Length > 0 && result.Count < MaxLinesPerLabel)
                result.Add(current.ToString());
        }

        return result;
    }

    private static void BreakLongWord(string word, SkiaSharp.SKTypeface face, double fontSize, double limit, List<string> lines)
    {
        var piece = new StringBuilder();
        for (var i = 0; i < word.Length && lines.Count < MaxLinesPerLabel;)
        {
            var step = char.IsSurrogatePair(word, i) ? 2 : 1;
            var next = piece + word.Substring(i, step);
            if (piece.Length > 0 && MeasureTextWidth(next, face, fontSize) > limit)
            {
                lines.Add(piece.ToString());
                piece.Clear();
                if (lines.Count >= MaxLinesPerLabel)
                    return;
            }
            piece.Append(word, i, step);
            i += step;
        }
        if (piece.Length > 0 && lines.Count < MaxLinesPerLabel)
            lines.Add(piece.ToString());
    }

    private static double MeasureTextWidth(string text, SkiaSharp.SKTypeface face, double fontSize)
    {
        if (text.Length == 0)
            return 0;
        var runs = CanvasFonts.Layout(text, face);
        var em = 0.0;
        foreach (var run in runs)
            em += run.Advance;
        return em > 0 ? em * fontSize : text.Length * fontSize * 0.55;
    }

    private static string FormatFontFamily(string? family)
    {
        if (string.IsNullOrEmpty(family))
            return "Helvetica, Arial, sans-serif";
        var lower = family.ToLowerInvariant();
        if (lower is "sans-serif" or "serif" or "monospace" or "cursive" or "fantasy")
            return lower;
        var generic = lower.Contains("mono", StringComparison.Ordinal) || lower.Contains("courier", StringComparison.Ordinal) || lower.Contains("consolas", StringComparison.Ordinal)
            ? "monospace"
            : lower.Contains("serif", StringComparison.Ordinal) || lower.Contains("times", StringComparison.Ordinal) || lower.Contains("georgia", StringComparison.Ordinal)
                ? "serif"
                : "sans-serif";
        return $"'{family}', {generic}";
    }

    // ───────────────────────── Edges ─────────────────────────

    private sealed record RoutedEdge(DrawIoEdge Edge, List<DrawIoPoint> Points);

    private static RoutedEdge? RouteEdge(DrawIoEdge edge, IReadOnlyDictionary<string, DrawIoVertex> verticesById)
    {
        var sourceVertex = edge.SourceId is not null ? verticesById.GetValueOrDefault(edge.SourceId) : null;
        var targetVertex = edge.TargetId is not null ? verticesById.GetValueOrDefault(edge.TargetId) : null;

        DrawIoPoint? start;
        var clipStart = false;
        if (sourceVertex is not null)
        {
            if (edge.Style.ExitX is { } ex && edge.Style.ExitY is { } ey)
            {
                start = new DrawIoPoint(sourceVertex.X + ex * sourceVertex.Width, sourceVertex.Y + ey * sourceVertex.Height);
            }
            else
            {
                start = new DrawIoPoint(sourceVertex.CenterX, sourceVertex.CenterY);
                clipStart = true;
            }
        }
        else
        {
            start = edge.SourcePoint;
        }

        DrawIoPoint? end;
        var clipEnd = false;
        if (targetVertex is not null)
        {
            if (edge.Style.EntryX is { } nx && edge.Style.EntryY is { } ny)
            {
                end = new DrawIoPoint(targetVertex.X + nx * targetVertex.Width, targetVertex.Y + ny * targetVertex.Height);
            }
            else
            {
                end = new DrawIoPoint(targetVertex.CenterX, targetVertex.CenterY);
                clipEnd = true;
            }
        }
        else
        {
            end = edge.TargetPoint;
        }

        if (start is null || end is null)
            return null;

        var points = new List<DrawIoPoint>(edge.Waypoints.Count + 4) { start.Value };

        if (edge.Waypoints.Count > 0)
        {
            points.AddRange(edge.Waypoints);
        }
        else if (edge.Style.IsOrthogonal)
        {
            AddOrthogonalRoute(points, start.Value, end.Value, edge.Style);
        }

        points.Add(end.Value);

        // Clip ends at source/target shape boundaries when connected to centres.
        if (clipStart && sourceVertex is not null && points.Count >= 2)
            points[0] = ClipToBoundary(sourceVertex, points[1]);

        if (clipEnd && targetVertex is not null && points.Count >= 2)
            points[^1] = ClipToBoundary(targetVertex, points[^2]);

        return new RoutedEdge(edge, points);
    }

    private static void AddOrthogonalRoute(List<DrawIoPoint> points, DrawIoPoint start, DrawIoPoint end, DrawIoStyle style)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        if (Math.Abs(dx) < 1e-3 || Math.Abs(dy) < 1e-3)
            return;

        // If explicit exit/entry anchors indicate perpendicular departure/arrival, use a simple L-bend.
        var exitHoriz = style.ExitX is 0 or 1;
        var exitVert = style.ExitY is 0 or 1 && !exitHoriz;
        var entryHoriz = style.EntryX is 0 or 1;
        var entryVert = style.EntryY is 0 or 1 && !entryHoriz;

        if (exitHoriz && entryVert)
        {
            points.Add(new DrawIoPoint(end.X, start.Y));
            return;
        }
        if (exitVert && entryHoriz)
        {
            points.Add(new DrawIoPoint(start.X, end.Y));
            return;
        }

        // Otherwise build a clean Z-route through the midpoint along the dominant axis.
        if (Math.Abs(dx) >= Math.Abs(dy))
        {
            var midX = (start.X + end.X) * 0.5;
            points.Add(new DrawIoPoint(midX, start.Y));
            points.Add(new DrawIoPoint(midX, end.Y));
        }
        else
        {
            var midY = (start.Y + end.Y) * 0.5;
            points.Add(new DrawIoPoint(start.X, midY));
            points.Add(new DrawIoPoint(end.X, midY));
        }
    }

    /// <summary>
    /// Intersects the ray from <paramref name="vertex"/>'s centre toward <paramref name="toward"/> with the shape's
    /// boundary (ellipse, rhombus, or rectangle).
    /// </summary>
    internal static DrawIoPoint ClipToBoundary(DrawIoVertex vertex, DrawIoPoint toward)
    {
        var cx = vertex.CenterX;
        var cy = vertex.CenterY;
        var dx = toward.X - cx;
        var dy = toward.Y - cy;
        var dist = double.Hypot(dx, dy);
        if (dist < 1e-6 || vertex.Width <= 0 || vertex.Height <= 0)
            return new DrawIoPoint(cx, cy);

        // Rotate ray into the vertex's local unrotated frame if the shape is rotated.
        var rxLocal = dx;
        var ryLocal = dy;
        if (vertex.Style.Rotation != 0)
        {
            var rad = -vertex.Style.Rotation * Math.PI / 180.0;
            var cos = Math.Cos(rad);
            var sin = Math.Sin(rad);
            rxLocal = dx * cos - dy * sin;
            ryLocal = dx * sin + dy * cos;
        }

        var hw = vertex.Width * 0.5;
        var hh = vertex.Height * 0.5;
        double t;

        switch (vertex.Style.Shape)
        {
            case DrawIoShape.Ellipse:
                {
                    var norm = double.Hypot(rxLocal / hw, ryLocal / hh);
                    t = norm > 1e-9 ? 1.0 / norm : 1.0;
                    break;
                }
            case DrawIoShape.Rhombus:
                {
                    var norm = Math.Abs(rxLocal) / hw + Math.Abs(ryLocal) / hh;
                    t = norm > 1e-9 ? 1.0 / norm : 1.0;
                    break;
                }
            default:
                {
                    var tx = Math.Abs(rxLocal) > 1e-9 ? hw / Math.Abs(rxLocal) : double.PositiveInfinity;
                    var ty = Math.Abs(ryLocal) > 1e-9 ? hh / Math.Abs(ryLocal) : double.PositiveInfinity;
                    t = Math.Min(tx, ty);
                    break;
                }
        }

        if (!double.IsFinite(t) || t >= 1.0)
            return toward;

        return new DrawIoPoint(cx + dx * t, cy + dy * t);
    }

    private static void DrawEdge(SvgBuffer svg, RoutedEdge routed, MarkerRegistry markers)
    {
        var s = routed.Edge.Style;
        if (s.StrokeColor is null || s.StrokeWidth <= 0 || routed.Points.Count < 2)
            return;

        var d = new StringBuilder();
        d.Append('M').Append(N(routed.Points[0].X)).Append(' ').Append(N(routed.Points[0].Y));
        for (var i = 1; i < routed.Points.Count; i++)
            d.Append(" L").Append(N(routed.Points[i].X)).Append(' ').Append(N(routed.Points[i].Y));

        var startMarker = s.StartArrow != DrawIoArrow.None
            ? markers.GetOrAdd(s.StartArrow, s.StrokeColor, s.StrokeWidth, isStart: true)
            : null;
        var endMarker = s.EndArrow != DrawIoArrow.None
            ? markers.GetOrAdd(s.EndArrow, s.StrokeColor, s.StrokeWidth, isStart: false)
            : null;

        svg.Append($"""<path d="{d}" fill="none" """);
        AppendStrokeAttributes(svg, s);
        if (s.Opacity < 0.999)
            svg.Append($"""opacity="{N(s.Opacity)}" """);
        svg.Append("""stroke-linejoin="round" stroke-linecap="round" """);
        if (startMarker is not null)
            svg.Append($"""marker-start="url(#{startMarker})" """);
        if (endMarker is not null)
            svg.Append($"""marker-end="url(#{endMarker})" """);
        svg.Append("/>");
    }

    private static void DrawEdgeLabels(SvgBuffer svg, RoutedEdge routed)
    {
        if (routed.Edge.Labels.Count == 0)
            return;

        foreach (var label in routed.Edge.Labels)
        {
            var t = Math.Clamp((label.RelativePosition + 1.0) * 0.5, 0.0, 1.0);
            var anchorPt = PolylinePointAt(routed.Points, t);
            var cx = anchorPt.X + label.OffsetX;
            var cy = anchorPt.Y + label.OffsetY;

            var s = label.Style;
            var lines = LayoutLines(label.Text, s, null);
            if (lines.Count == 0)
                continue;

            var face = CadFonts.Resolve(s.FontFamily, s.Bold, s.Italic);
            var maxW = 0.0;
            foreach (var line in lines)
                maxW = Math.Max(maxW, MeasureTextWidth(line, face, s.FontSize));

            var lineHeight = s.FontSize * LineHeightFactor;
            var totalH = lines.Count * lineHeight;

            if (s.LabelBackgroundColor is { } bg)
            {
                const double padX = 4;
                const double padY = 2;
                svg.Append($"""<rect x="{N(cx - maxW * 0.5 - padX)}" y="{N(cy - totalH * 0.5 - padY)}" width="{N(maxW + 2 * padX)}" height="{N(totalH + 2 * padY)}" rx="2" fill="{bg}"/>""");
            }

            var firstBaseline = cy - totalH * 0.5 + s.FontSize * 0.85;
            EmitTextLines(svg, lines, cx, firstBaseline, lineHeight, "middle", s);
        }
    }

    private static DrawIoPoint PolylinePointAt(List<DrawIoPoint> points, double t)
    {
        if (points.Count == 1)
            return points[0];

        var totalLen = 0.0;
        for (var i = 1; i < points.Count; i++)
            totalLen += double.Hypot(points[i].X - points[i - 1].X, points[i].Y - points[i - 1].Y);

        if (totalLen < 1e-6)
            return points[0];

        var target = totalLen * t;
        var walked = 0.0;
        for (var i = 1; i < points.Count; i++)
        {
            var segLen = double.Hypot(points[i].X - points[i - 1].X, points[i].Y - points[i - 1].Y);
            if (walked + segLen >= target && segLen > 1e-9)
            {
                var localT = (target - walked) / segLen;
                return new DrawIoPoint(
                    points[i - 1].X + (points[i].X - points[i - 1].X) * localT,
                    points[i - 1].Y + (points[i].Y - points[i - 1].Y) * localT);
            }
            walked += segLen;
        }
        return points[^1];
    }

    // ───────────────────────── Bounding Box ─────────────────────────

    private static (double MinX, double MinY, double MaxX, double MaxY)? ComputeBounds(
        IReadOnlyList<DrawIoVertex> vertices,
        List<RoutedEdge> edges)
    {
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        var any = false;

        void Include(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y))
                return;
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
            any = true;
        }

        foreach (var v in vertices)
        {
            if (v.Width <= 0 && v.Height <= 0 && v.Label.Length == 0)
                continue;
            if (v.Style.Shape == DrawIoShape.Group && v.Style.FillColor is null && v.Style.StrokeColor is null && v.Label.Length == 0)
                continue;
            var pad = v.Style.StrokeColor is not null ? v.Style.StrokeWidth * 0.5 : 0;

            var x0 = v.X - pad;
            var y0 = v.Y - pad;
            var x1 = v.Right + pad;
            var y1 = v.Bottom + pad;

            if (v.Style.Rotation == 0)
            {
                Include(x0, y0);
                Include(x1, y1);
            }
            else
            {
                var rad = v.Style.Rotation * Math.PI / 180.0;
                var cos = Math.Cos(rad);
                var sin = Math.Sin(rad);
                var cx = v.CenterX;
                var cy = v.CenterY;
                foreach (var (px, py) in new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) })
                {
                    var rx = cx + (px - cx) * cos - (py - cy) * sin;
                    var ry = cy + (px - cx) * sin + (py - cy) * cos;
                    Include(rx, ry);
                }
            }
        }

        foreach (var routed in edges)
        {
            var pad = Math.Max(routed.Edge.Style.StrokeWidth, 4);
            foreach (var pt in routed.Points)
            {
                Include(pt.X - pad, pt.Y - pad);
                Include(pt.X + pad, pt.Y + pad);
            }
            foreach (var label in routed.Edge.Labels)
            {
                var t = Math.Clamp((label.RelativePosition + 1.0) * 0.5, 0.0, 1.0);
                var anchor = PolylinePointAt(routed.Points, t);
                var cx = anchor.X + label.OffsetX;
                var cy = anchor.Y + label.OffsetY;
                var halfW = Math.Max(20, label.Text.Length * label.Style.FontSize * 0.35);
                var halfH = label.Style.FontSize;
                Include(cx - halfW, cy - halfH);
                Include(cx + halfW, cy + halfH);
            }
        }

        return any ? (minX, minY, maxX, maxY) : null;
    }

    // ───────────────────────── Markers ─────────────────────────

    private sealed class MarkerRegistry
    {
        private readonly Dictionary<(DrawIoArrow Kind, string Color, double Size, bool IsStart), string> _ids = new();
        private readonly List<(string Id, DrawIoArrow Kind, string Color, double Size, bool IsStart)> _ordered = [];

        public bool HasMarkers => _ordered.Count > 0;

        public string GetOrAdd(DrawIoArrow kind, string color, double strokeWidth, bool isStart)
        {
            var size = Math.Round(Math.Clamp(strokeWidth * 4 + 6, 8, 28), 1);
            var key = (kind, color, size, isStart);
            if (_ids.TryGetValue(key, out var existing))
                return existing;
            var id = $"arrow-{_ordered.Count + 1}";
            _ids[key] = id;
            _ordered.Add((id, kind, color, size, isStart));
            return id;
        }

        public void WriteTo(SvgBuffer svg)
        {
            foreach (var (id, kind, color, size, isStart) in _ordered)
            {
                var refX = isStart ? "0" : "10";
                svg.Append($"""<marker id="{id}" viewBox="0 0 10 10" refX="{refX}" refY="5" markerWidth="{N(size)}" markerHeight="{N(size)}" orient="auto" markerUnits="userSpaceOnUse">""");
                switch (kind)
                {
                    case DrawIoArrow.Classic:
                        svg.Append(isStart
                            ? $"""<path d="M 10 1 L 0 5 L 10 9 L 7.5 5 Z" fill="{color}"/>"""
                            : $"""<path d="M 0 1 L 10 5 L 0 9 L 2.5 5 Z" fill="{color}"/>""");
                        break;
                    case DrawIoArrow.Block:
                        svg.Append(isStart
                            ? $"""<path d="M 10 1 L 0 5 L 10 9 Z" fill="{color}"/>"""
                            : $"""<path d="M 0 1 L 10 5 L 0 9 Z" fill="{color}"/>""");
                        break;
                    case DrawIoArrow.Open:
                        svg.Append(isStart
                            ? $"""<path d="M 9 1 L 1 5 L 9 9" fill="none" stroke="{color}" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/>"""
                            : $"""<path d="M 1 1 L 9 5 L 1 9" fill="none" stroke="{color}" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/>""");
                        break;
                }
                svg.Append("</marker>");
            }
        }
    }

    // ───────────────────────── Helpers ─────────────────────────

    private sealed class SvgBuffer
    {
        private readonly StringBuilder _sb = new();

        public void Append(string text)
        {
            if (_sb.Length + text.Length > MaxSvgLength)
                throw new ConversionRefusedException("error.drawio_too_large", $"{MaxSvgLength / (1024 * 1024)} MB");
            _sb.Append(text);
        }

        public void Append(char ch)
        {
            if (_sb.Length + 1 > MaxSvgLength)
                throw new ConversionRefusedException("error.drawio_too_large", $"{MaxSvgLength / (1024 * 1024)} MB");
            _sb.Append(ch);
        }

        public override string ToString() => _sb.ToString();
    }

    /// <summary>Culture-invariant SVG number formatter (never emits locale commas).</summary>
    internal static string N(double value)
    {
        if (!double.IsFinite(value))
            return "0";
        var rounded = Math.Round(value, 2);
        if (rounded == 0)
            rounded = 0; // avoid "-0"
        return rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string CleanXmlText(string text)
    {
        StringBuilder? clean = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var keep = c is '\t' or '\n' or '\r' || (c >= 0x20 && c < 0xD800) || (c >= 0xE000 && c <= 0xFFFD);
            var width = 1;
            if (!keep && char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                keep = true;
                width = 2;
            }
            if (!keep)
            {
                clean ??= new StringBuilder(text, 0, i, text.Length);
                i += width - 1;
                continue;
            }
            clean?.Append(text, i, width);
            i += width - 1;
        }
        return clean?.ToString() ?? text;
    }

    private static void AppendEscapedText(SvgBuffer svg, string text)
    {
        foreach (var c in text)
        {
            switch (c)
            {
                case '<':
                    svg.Append("&lt;");
                    break;
                case '>':
                    svg.Append("&gt;");
                    break;
                case '&':
                    svg.Append("&amp;");
                    break;
                case '\t' or '\n' or '\r':
                    svg.Append(' ');
                    break;
                default:
                    svg.Append(c);
                    break;
            }
        }
    }

    /// <summary>Writes SVG text to a sibling temp file and moves into place atomically.</summary>
    internal static void WriteAtomically(string outputPath, string svg, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(svg);
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(bytes);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, outputPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
