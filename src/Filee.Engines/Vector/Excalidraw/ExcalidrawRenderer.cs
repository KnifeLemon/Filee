// Draws an Excalidraw scene as SVG for the vector engine to turn into PDF, PNG and other pictures. Shapes, lines,
// arrows, freehand strokes, text and embedded pictures are drawn as clean vector graphics in their saved z-order:
// rotation, strokes, fills, opacity, dashes, arrow heads, text alignment and picture crops are kept. Excalidraw's
// rough.js hand-drawn stroke jitter and hachure texture aren't reproduced (fills are flat and strokes are clean);
// frames aren't drawn themselves: their children are clipped to them and take their opacity, while arrows and arrow
// labels keep their path out. Elements the reader doesn't know are left out with a notice.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Cad;
using Filee.Engines.Vector.Canvas;
using ImageMagick;
using SkiaSharp;

namespace Filee.Engines.Vector.Excalidraw;

/// <summary>The SVG drawn for a scene, and whether anything the file held couldn't be drawn.</summary>
internal sealed record ExcalidrawRenderResult(string Svg, bool LeftOut);

internal static class ExcalidrawRenderer
{
    /// <summary>Margin around the drawing's bounds, in canvas pixels.</summary>
    public const double Margin = 16;

    /// <summary>Most bytes all embedded pictures may take together before the SVG is written.</summary>
    public const long MaxEmbeddedBytes = 64L * 1024 * 1024;

    /// <summary>Most pixels all embedded pictures may decode to together (one image's budget, matching JSON Canvas).</summary>
    public const long MaxTotalPixels = CanvasFiles.MaxPixels;

    /// <summary>Largest SVG written, shared with the canvas renderer (Svg.Skia loads it into memory).</summary>
    public const int MaxSvgLength = CanvasSvg.MaxLength;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Draws <paramref name="scene"/> as standalone SVG text.</summary>
    /// <exception cref="ConversionRefusedException">The scene is empty or too large to draw.</exception>
    public static ExcalidrawRenderResult Render(ExcalidrawScene scene, CancellationToken ct = default,
        long maxDecodedPixels = MaxTotalPixels)
    {
        var leftOut = scene.SkippedElements > 0;
        var pictures = new Dictionary<string, CanvasPicture?>(StringComparer.Ordinal);
        var drawable = new List<ExcalidrawElement>();
        long embeddedBytes = 0;
        long decodedPixels = 0;
        foreach (var element in scene.Elements)
        {
            ct.ThrowIfCancellationRequested();
            if (element.Kind == ExcalidrawElementKind.Image)
            {
                if (element.FileId is not { } fileId || !scene.Files.TryGetValue(fileId, out var file))
                {
                    leftOut = true;
                    continue;
                }
                if (!pictures.TryGetValue(fileId, out var picture))
                {
                    picture = DecodePicture(file, maxDecodedPixels - decodedPixels, ct, out var pixels);
                    decodedPixels += pixels;
                    if (picture is not null)
                    {
                        embeddedBytes += picture.Data.Length;
                        if (embeddedBytes > MaxEmbeddedBytes)
                            throw new ConversionRefusedException("error.excalidraw_too_large", "the embedded pictures are too large together");
                    }
                    pictures[fileId] = picture;
                }
                if (picture is null)
                {
                    leftOut = true;
                    continue;
                }
            }
            drawable.Add(element);
        }
        if (drawable.Count == 0)
            throw new ConversionRefusedException("error.excalidraw_empty");

        var (left, top, right, bottom) = Bounds(drawable);
        var width = right - left + 2 * Margin;
        var height = bottom - top + 2 * Margin;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0
            || width > ExcalidrawScene.MaxExtent || height > ExcalidrawScene.MaxExtent)
            throw new ConversionRefusedException("error.excalidraw_too_large",
                $"{CanvasSvg.N(Math.Max(width, height))} px a side, at most {ExcalidrawScene.MaxExtent:N0}");

        var svg = new CanvasSvg("error.excalidraw_too_large");
        var N = CanvasSvg.N;
        var vbX = left - Margin;
        var vbY = top - Margin;
        svg.Raw($"""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="{N(width)}" height="{N(height)}" viewBox="{N(vbX)} {N(vbY)} {N(width)} {N(height)}">""");
        var clipIds = new Dictionary<string, string>(StringComparer.Ordinal);
        if (scene.Frames.Count > 0)
        {
            svg.Raw("<defs>");
            var frameIndex = 0;
            foreach (var frame in scene.Frames.Values)
            {
                var clipId = $"excalidraw-frame-{++frameIndex}";
                clipIds[frame.Id] = clipId;
                var transform = Math.Abs(frame.Angle) > 1e-12
                    ? $" transform=\"rotate({N(Degree(frame.Angle))} {N(frame.X + frame.Width / 2)} {N(frame.Y + frame.Height / 2)})\""
                    : "";
                svg.Raw($"""<clipPath id="{clipId}" clipPathUnits="userSpaceOnUse"><rect x="{N(frame.X)}" y="{N(frame.Y)}" width="{N(frame.Width)}" height="{N(frame.Height)}" rx="8" ry="8"{transform}/></clipPath>""");
            }
            svg.Raw("</defs>");
        }
        var background = ParsePaint(scene.Background, Paint.White);
        if (background.Visible)
        {
            var extra = background.Alpha < 0.999 ? $"fill-opacity=\"{N(background.Alpha)}\"" : null;
            svg.Rect(vbX, vbY, width, height, 0, background.Color, extra: extra);
        }

        var kindsById = new Dictionary<string, ExcalidrawElementKind>(StringComparer.Ordinal);
        foreach (var element in scene.Elements)
            kindsById[element.Id] = element.Kind;
        foreach (var element in drawable)
        {
            ct.ThrowIfCancellationRequested();
            ExcalidrawFrame? frame = null;
            if (element.FrameId is { } frameId)
                scene.Frames.TryGetValue(frameId, out frame);
            var opacity = element.Opacity / 100 * (frame?.Opacity ?? 100) / 100;
            var clipped = frame is not null && clipIds.TryGetValue(frame.Id, out _) && Clippable(element, kindsById);
            if (clipped)
                svg.Raw($"<g clip-path=\"url(#{clipIds[frame!.Id]})\">");
            switch (element.Kind)
            {
                case ExcalidrawElementKind.Rectangle:
                case ExcalidrawElementKind.StickyNote:
                case ExcalidrawElementKind.Diamond:
                case ExcalidrawElementKind.Ellipse:
                    Shape(svg, element, opacity);
                    break;
                case ExcalidrawElementKind.Text:
                    Text(svg, element, opacity);
                    break;
                case ExcalidrawElementKind.Line:
                case ExcalidrawElementKind.Arrow:
                case ExcalidrawElementKind.Freedraw:
                    Stroke(svg, element, opacity);
                    break;
                case ExcalidrawElementKind.Image:
                    Image(svg, element, pictures[element.FileId!]!, opacity);
                    break;
            }
            if (clipped)
                svg.Raw("</g>");
        }
        svg.Raw("</svg>");
        return new ExcalidrawRenderResult(svg.ToString(), leftOut);
    }

    private static bool Clippable(ExcalidrawElement element, IReadOnlyDictionary<string, ExcalidrawElementKind> kindsById)
    {
        if (element.Kind == ExcalidrawElementKind.Arrow)
            return false;
        return element.Kind != ExcalidrawElementKind.Text || element.ContainerId is not { } container
            || !kindsById.TryGetValue(container, out var kind) || kind != ExcalidrawElementKind.Arrow;
    }

    // ───────────────────────── Pictures ─────────────────────────

    private static CanvasPicture? DecodePicture(ExcalidrawFile file, long remainingPixels, CancellationToken ct, out long pixels)
    {
        pixels = 0;
        var mime = file.MimeType.Trim().ToLowerInvariant();
        MagickFormat? format = mime switch
        {
            "image/png" => MagickFormat.Png,
            "image/jpeg" => MagickFormat.Jpeg,
            "image/webp" => MagickFormat.WebP,
            "image/gif" => MagickFormat.Gif,
            _ => null,
        };
        if (format is null)
            return null;
        var url = file.DataUrl;
        if (!url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;
        var comma = url.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
            return null;
        var meta = url[5..comma].Split(';');
        if (meta.Length != 2 || !meta[1].Equals("base64", StringComparison.OrdinalIgnoreCase)
            || !meta[0].Equals(mime, StringComparison.OrdinalIgnoreCase))
            return null;
        var payload = url[(comma + 1)..];
        if (payload.Length > ExcalidrawScene.MaxFileBytes * 2L)
            throw new ConversionRefusedException("error.excalidraw_too_large", "an embedded picture is too large");
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(payload);
        }
        catch (FormatException)
        {
            return null;
        }
        if (bytes.Length > CanvasFiles.MaxFileBytes)
            throw new ConversionRefusedException("error.excalidraw_too_large", "an embedded picture is too large");
        ct.ThrowIfCancellationRequested();
        try
        {
            var settings = new MagickReadSettings { Format = format.Value, FrameIndex = 0, FrameCount = 1 };
            var info = new MagickImageInfo();
            info.Read(bytes, settings);
            CheckPixels(info.Width, info.Height, ct);
            var count = (long)info.Width * info.Height;
            if (count > remainingPixels)
                throw new ConversionRefusedException("error.excalidraw_too_large",
                    $"the embedded pictures together are over {MaxTotalPixels:N0} pixels");
            pixels = count;
            using var image = new MagickImage(bytes, new MagickReadSettings { Format = format.Value, FrameIndex = 0, FrameCount = 1 });
            CheckPixels(image.Width, image.Height, ct);
            // PNG and JPEG are embedded as saved (no generational loss); other formats are turned into PNG first.
            var original = mime is "image/png" or "image/jpeg";
            var data = original ? bytes : image.ToByteArray(MagickFormat.Png);
            var media = original ? mime : "image/png";
            return new CanvasPicture(media, data, image.Width, image.Height, info.Width, info.Height);
        }
        catch (MagickException)
        {
            return null;
        }
    }

    private static void CheckPixels(uint width, uint height, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (width == 0 || height == 0 || width > ExcalidrawScene.MaxImageSide || height > ExcalidrawScene.MaxImageSide
            || (long)width * height > CanvasFiles.MaxPixels)
            throw new ConversionRefusedException("error.excalidraw_too_large",
                $"a picture is {width}×{height} px, at most {ExcalidrawScene.MaxImageSide:N0} px a side and {CanvasFiles.MaxPixels:N0} pixels");
    }

    private static void Image(CanvasSvg svg, ExcalidrawElement element, CanvasPicture picture, double opacity)
    {
        var width = element.Width;
        var height = element.Height;
        if (width <= 0 || height <= 0)
            return;
        var crop = element.Crop;
        var cropX = 0.0;
        var cropY = 0.0;
        var cropWidth = (double)picture.Width;
        var cropHeight = (double)picture.Height;
        if (crop is not null)
        {
            cropWidth = Math.Min(crop.Width, picture.Width);
            cropHeight = Math.Min(crop.Height, picture.Height);
            if (cropWidth <= 0 || cropHeight <= 0)
                return;
            cropX = Math.Clamp(crop.X, 0, Math.Max(0, picture.Width - cropWidth));
            cropY = Math.Clamp(crop.Y, 0, Math.Max(0, picture.Height - cropHeight));
        }
        var N = CanvasSvg.N;
        var degree = Degree(element.Angle);
        svg.Raw($"""<g opacity="{N(Math.Clamp(opacity, 0, 1))}" transform="translate({N(element.X)} {N(element.Y)}) rotate({N(degree)} {N(width / 2)} {N(height / 2)})">""");
        var flipped = Math.Abs(element.ScaleX - 1) > 1e-6 || Math.Abs(element.ScaleY - 1) > 1e-6;
        if (flipped)
            svg.Raw($"""<g transform="translate({N(width / 2)} {N(height / 2)}) scale({N(element.ScaleX)} {N(element.ScaleY)}) translate({N(-width / 2)} {N(-height / 2)})">""");
        var clipped = element.Rounded || crop is not null;
        if (clipped)
            svg.BeginClip(0, 0, width, height, element.Rounded ? CornerRadius(width, height, true) : 0);
        if (crop is null)
        {
            svg.Picture(picture, 0, 0, width, height);
        }
        else
        {
            var scaleX = width / cropWidth;
            var scaleY = height / cropHeight;
            svg.Picture(picture, -cropX * scaleX, -cropY * scaleY, picture.Width * scaleX, picture.Height * scaleY);
        }
        if (clipped)
            svg.EndClip();
        if (flipped)
            svg.Raw("</g>");
        svg.Raw("</g>");
    }

    // ───────────────────────── Shapes ─────────────────────────

    private static void Shape(CanvasSvg svg, ExcalidrawElement e, double opacity)
    {
        var fill = ParsePaint(e.BackgroundColor, Paint.None);
        var stroke = ParsePaint(e.StrokeColor, Paint.DefaultStroke);
        var hasFill = fill.Visible;
        var hasStroke = stroke.Visible && e.StrokeWidth > 0;
        if (!hasFill && !hasStroke)
            return;
        var cx = e.X + e.Width / 2;
        var cy = e.Y + e.Height / 2;
        var wrapped = BeginGroup(svg, cx, cy, e.Angle, opacity);
        var extra = ShapeExtra(fill, stroke, e.StrokeStyle, e.StrokeWidth);
        if (e.Kind == ExcalidrawElementKind.Ellipse)
        {
            if (e.Arc is { } arc)
            {
                var sweep = Math.Clamp(arc.Sweep, 0, 2 * Math.PI);
                if (sweep > 1e-6 && sweep < 2 * Math.PI - 1e-6)
                {
                    Wedge(svg, e, fill, stroke, extra, arc.Start, sweep);
                    EndGroup(svg, wrapped);
                    return;
                }
            }
            var rx = e.Width / 2;
            var ry = e.Height / 2;
            var attrs = $"{FillAttributes(fill)} {StrokeAttributes(stroke, e.StrokeWidth, StrokeExtra(stroke, e.StrokeStyle, e.StrokeWidth))}";
            svg.Raw($"""<ellipse cx="{CanvasSvg.N(cx)}" cy="{CanvasSvg.N(cy)}" rx="{CanvasSvg.N(rx)}" ry="{CanvasSvg.N(ry)}" {attrs}/>""");
        }
        else if (e.Kind == ExcalidrawElementKind.Diamond)
        {
            var N = CanvasSvg.N;
            var data = $"M{N(cx)} {N(e.Y)} L{N(e.X + e.Width)} {N(cy)} L{N(cx)} {N(e.Y + e.Height)} L{N(e.X)} {N(cy)} Z";
            svg.Path(data, hasFill ? fill.Color : null, hasStroke ? stroke.Color : null, e.StrokeWidth, extra);
        }
        else
        {
            var radius = e.Kind == ExcalidrawElementKind.StickyNote && !e.Rounded
                ? Math.Min(12, Math.Min(e.Width, e.Height) * 0.15)
                : CornerRadius(e.Width, e.Height, e.Rounded);
            svg.Rect(e.X, e.Y, e.Width, e.Height, radius, hasFill ? fill.Color : null,
                hasStroke ? stroke.Color : null, e.StrokeWidth, extra);
        }
        EndGroup(svg, wrapped);
    }

    private static void Wedge(CanvasSvg svg, ExcalidrawElement e, Paint fill, Paint stroke, string extra, double start, double sweep)
    {
        var N = CanvasSvg.N;
        var cx = e.X + e.Width / 2;
        var cy = e.Y + e.Height / 2;
        var rx = e.Width / 2;
        var ry = e.Height / 2;
        var a0 = start;
        var a1 = start + sweep;
        var x0 = cx + rx * Math.Cos(a0);
        var y0 = cy + ry * Math.Sin(a0);
        var x1 = cx + rx * Math.Cos(a1);
        var y1 = cy + ry * Math.Sin(a1);
        var large = sweep > Math.PI ? 1 : 0;
        var data = $"M{N(cx)} {N(cy)} L{N(x0)} {N(y0)} A{N(rx)} {N(ry)} 0 {large} 1 {N(x1)} {N(y1)} Z";
        svg.Path(data, fill.Visible ? fill.Color : null, stroke.Visible && e.StrokeWidth > 0 ? stroke.Color : null, e.StrokeWidth, extra);
    }

    private static double CornerRadius(double width, double height, bool rounded) =>
        rounded ? Math.Min(32, Math.Min(width, height) / 4) : 0;

    // ───────────────────────── Lines and arrows ─────────────────────────

    private const double LoopConfirmDistance = 8;
    private const double VariablePenWidthFactor = 4.25;
    private const double ConstantPenWidthFactor = 1.4;

    /// <summary>Freedraw strokes are outlines sized from the pen width, not a stroke of the saved width.</summary>
    private static double StrokeWidth(ExcalidrawElement e) =>
        e.Kind == ExcalidrawElementKind.Freedraw
            ? e.StrokeWidth * (e.ConstantWidth ? ConstantPenWidthFactor : VariablePenWidthFactor)
            : e.StrokeWidth;

    private static bool IsClosedPath(ExcalidrawElement e, IReadOnlyList<(double X, double Y)> points) =>
        e.Polygon || (e.Kind is ExcalidrawElementKind.Line or ExcalidrawElementKind.Freedraw
            && points.Count >= 3 && Distance(points[0], points[^1]) <= LoopConfirmDistance);

    private static double Distance((double X, double Y) a, (double X, double Y) b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static void Stroke(CanvasSvg svg, ExcalidrawElement e, double opacity)
    {
        var points = WorldPoints(e);
        if (points.Count == 0)
            return;
        var (cx, cy) = PointsCenter(points);
        var stroke = ParsePaint(e.StrokeColor, Paint.DefaultStroke);
        var fill = ParsePaint(e.BackgroundColor, Paint.None);
        var width = StrokeWidth(e);
        var hasStroke = stroke.Visible && width > 0;
        if (points.Count == 1)
        {
            if (!hasStroke)
                return;
            var wrappedDot = BeginGroup(svg, cx, cy, e.Angle, opacity);
            svg.Raw($"""<circle cx="{CanvasSvg.N(points[0].X)}" cy="{CanvasSvg.N(points[0].Y)}" r="{CanvasSvg.N(Math.Max(0.5, width / 2))}" fill="{stroke.Color}"/>""");
            EndGroup(svg, wrappedDot);
            return;
        }
        var smooth = e.Rounded;
        var data = PathData(points, smooth, e.Polygon);
        var extra = ShapeExtra(fill, stroke, e.StrokeStyle, width);
        var wrapped = BeginGroup(svg, cx, cy, e.Angle, opacity);
        var fillPath = IsClosedPath(e, points) && fill.Visible;
        svg.Path(data, fillPath ? fill.Color : null, hasStroke ? stroke.Color : null, width, extra);
        if ((e.Kind is ExcalidrawElementKind.Line or ExcalidrawElementKind.Arrow) && hasStroke)
        {
            if (e.StartArrowhead is { } start)
                Arrowhead(svg, points[0], Direction(points[1], points[0]), start, stroke, width, Distance(points[0], points[1]));
            if (e.EndArrowhead is { } end)
                Arrowhead(svg, points[^1], Direction(points[^2], points[^1]), end, stroke, width, Distance(points[^2], points[^1]));
        }
        EndGroup(svg, wrapped);
    }

    private static string PathData(IReadOnlyList<(double X, double Y)> points, bool smooth, bool closed)
    {
        var N = CanvasSvg.N;
        var sb = new StringBuilder();
        sb.Append("M").Append(N(points[0].X)).Append(' ').Append(N(points[0].Y));
        if (!smooth)
        {
            for (var i = 1; i < points.Count; i++)
                sb.Append(" L").Append(N(points[i].X)).Append(' ').Append(N(points[i].Y));
        }
        else
        {
            for (var i = 0; i < points.Count - 1; i++)
            {
                var p0 = points[i];
                var p1 = points[i + 1];
                var previous = i > 0 ? points[i - 1] : p0;
                var next = i + 2 < points.Count ? points[i + 2] : p1;
                var c1 = (X: p0.X + (p1.X - previous.X) / 6, Y: p0.Y + (p1.Y - previous.Y) / 6);
                var c2 = (X: p1.X - (next.X - p0.X) / 6, Y: p1.Y - (next.Y - p0.Y) / 6);
                sb.Append(" C").Append(N(c1.X)).Append(' ').Append(N(c1.Y)).Append(' ')
                    .Append(N(c2.X)).Append(' ').Append(N(c2.Y)).Append(' ')
                    .Append(N(p1.X)).Append(' ').Append(N(p1.Y));
            }
        }
        if (closed)
            sb.Append(" Z");
        return sb.ToString();
    }

    private static void Arrowhead(CanvasSvg svg, (double X, double Y) tip, (double X, double Y) direction, string type,
        Paint stroke, double strokeWidth, double segmentLength)
    {
        if (direction.X == 0 && direction.Y == 0)
            return;
        var kind = type.Trim().ToLowerInvariant();
        var length = ArrowheadLength(type, segmentLength);
        var baseX = tip.X - direction.X * length;
        var baseY = tip.Y - direction.Y * length;
        var sideX = -direction.Y;
        var sideY = direction.X;
        var half = length * 0.5;
        var left = (X: baseX + sideX * half, Y: baseY + sideY * half);
        var right = (X: baseX - sideX * half, Y: baseY - sideY * half);
        var N = CanvasSvg.N;
        switch (kind)
        {
            case "arrow":
                svg.Path($"M{N(tip.X)} {N(tip.Y)} L{N(left.X)} {N(left.Y)} M{N(tip.X)} {N(tip.Y)} L{N(right.X)} {N(right.Y)}",
                    null, stroke.Color, strokeWidth);
                break;
            case "triangle":
                svg.Path($"M{N(tip.X)} {N(tip.Y)} L{N(left.X)} {N(left.Y)} L{N(right.X)} {N(right.Y)} Z",
                    stroke.Color, stroke.Color, strokeWidth);
                break;
            case "triangle_outline":
                svg.Path($"M{N(tip.X)} {N(tip.Y)} L{N(left.X)} {N(left.Y)} L{N(right.X)} {N(right.Y)} Z",
                    null, stroke.Color, strokeWidth);
                break;
            case "bar":
                svg.Path($"M{N(tip.X + sideX * half)} {N(tip.Y + sideY * half)} L{N(tip.X - sideX * half)} {N(tip.Y - sideY * half)}",
                    null, stroke.Color, strokeWidth);
                break;
            case "dot" or "circle" or "circle_outline":
                var radius = Math.Max(1, length * 0.25);
                var filled = kind != "circle_outline";
                svg.Raw($"""<circle cx="{N(tip.X)}" cy="{N(tip.Y)}" r="{N(radius)}" fill="{(filled ? stroke.Color : "none")}" stroke="{stroke.Color}" stroke-width="{N(strokeWidth)}"/>""");
                break;
            case "diamond" or "diamond_outline":
                var midX = tip.X - direction.X * length * 0.5;
                var midY = tip.Y - direction.Y * length * 0.5;
                var halfD = length * 0.3;
                var d0 = (X: midX + sideX * halfD, Y: midY + sideY * halfD);
                var d1 = (X: midX - sideX * halfD, Y: midY - sideY * halfD);
                svg.Path($"M{N(tip.X)} {N(tip.Y)} L{N(d0.X)} {N(d0.Y)} L{N(baseX)} {N(baseY)} L{N(d1.X)} {N(d1.Y)} Z",
                    kind == "diamond" ? stroke.Color : null, stroke.Color, strokeWidth);
                break;
            default:
                svg.Path($"M{N(tip.X)} {N(tip.Y)} L{N(left.X)} {N(left.Y)} M{N(tip.X)} {N(tip.Y)} L{N(right.X)} {N(right.Y)}",
                    null, stroke.Color, strokeWidth);
                break;
        }
    }

    /// <summary>Arrowhead length from Excalidraw's size table, shortened on very short final segments.</summary>
    private static double ArrowheadLength(string type, double segmentLength)
    {
        var kind = type.Trim().ToLowerInvariant();
        var size = kind switch
        {
            "arrow" => 25.0,
            "diamond" or "diamond_outline" => 12.0,
            _ => 15.0,
        };
        var multiplier = kind is "diamond" or "diamond_outline" ? 0.25 : 0.5;
        return Math.Min(size, Math.Max(0, segmentLength) * multiplier);
    }

    private static (double X, double Y) Direction((double X, double Y) from, (double X, double Y) to)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        return length <= 1e-9 ? (0, 0) : (dx / length, dy / length);
    }

    private static List<(double X, double Y)> WorldPoints(ExcalidrawElement e)
    {
        var points = e.Points ?? [];
        var world = new List<(double X, double Y)>(points.Count);
        foreach (var point in points)
            world.Add((e.X + point.X, e.Y + point.Y));
        return world;
    }

    private static (double X, double Y) PointsCenter(IReadOnlyList<(double X, double Y)> points)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (x, y) in points)
        {
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }
        return ((minX + maxX) / 2, (minY + maxY) / 2);
    }

    // ───────────────────────── Text ─────────────────────────

    private static void Text(CanvasSvg svg, ExcalidrawElement e, double opacity)
    {
        var color = ParsePaint(e.StrokeColor, Paint.DefaultStroke);
        if (!color.Visible || e.Text.Length == 0)
            return;
        var lines = e.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var face = FaceFor(e.FontFamily);
        var lineHeightPx = e.FontSize * e.LineHeight;
        if (!double.IsFinite(lineHeightPx) || lineHeightPx <= 0)
            return;
        var cx = e.X + e.Width / 2;
        var cy = e.Y + e.Height / 2;
        var wrapped = BeginGroup(svg, cx, cy, e.Angle, opacity * color.Alpha);
        var baselineOffset = lineHeightPx / 2 + e.FontSize * 0.35;
        for (var i = 0; i < lines.Length; i++)
        {
            var runs = CanvasFonts.Layout(lines[i], face);
            var lineWidth = runs.Sum(r => r.Advance) * e.FontSize;
            if (runs.Count == 0 || lineWidth <= 0)
                continue;
            var x = e.TextAlign switch
            {
                "center" or "middle" => e.X + e.Width / 2 - lineWidth / 2,
                "right" => e.X + e.Width - lineWidth,
                _ => e.X,
            };
            var y = e.Y + i * lineHeightPx + baselineOffset;
            foreach (var run in runs)
            {
                svg.Text(x, y, run.Text, run.Typeface, e.FontSize, false, false, color.Color);
                x += run.Advance * e.FontSize;
            }
        }
        EndGroup(svg, wrapped);
    }

    private static SKTypeface FaceFor(string family)
    {
        if (family is "3" or "8")
            return CadFonts.Resolve("Consolas", false, false);
        if (family is "2" or "9")
            return CadFonts.Resolve("Arial", false, false);
        return CadFonts.Resolve(null, false, false);
    }

    // ───────────────────────── Bounds ─────────────────────────

    private static (double Left, double Top, double Right, double Bottom) Bounds(IReadOnlyList<ExcalidrawElement> elements)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        void Include(double x, double y, double padding = 0)
        {
            left = Math.Min(left, x - padding);
            top = Math.Min(top, y - padding);
            right = Math.Max(right, x + padding);
            bottom = Math.Max(bottom, y + padding);
        }
        foreach (var e in elements)
        {
            switch (e.Kind)
            {
                case ExcalidrawElementKind.Text:
                    {
                        var cx = e.X + e.Width / 2;
                        var cy = e.Y + e.Height / 2;
                        var face = FaceFor(e.FontFamily);
                        var lineHeightPx = e.FontSize * e.LineHeight;
                        var lines = e.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                        for (var i = 0; i < lines.Length; i++)
                        {
                            var lineWidth = CanvasFonts.Layout(lines[i], face).Sum(r => r.Advance) * e.FontSize;
                            var x1 = e.TextAlign switch
                            {
                                "center" or "middle" => e.X + e.Width / 2 - lineWidth / 2,
                                "right" => e.X + e.Width - lineWidth,
                                _ => e.X,
                            };
                            var y1 = e.Y + i * lineHeightPx;
                            IncludeRotatedBox(x1, y1, Math.Max(lineWidth, 0.1), lineHeightPx, cx, cy, e.Angle, 2, Include);
                        }
                        IncludeRotatedBox(e.X, e.Y, e.Width, e.Height, cx, cy, e.Angle, 0, Include);
                        break;
                    }
                case ExcalidrawElementKind.Line:
                case ExcalidrawElementKind.Arrow:
                case ExcalidrawElementKind.Freedraw:
                    {
                        var points = WorldPoints(e);
                        if (points.Count == 0)
                            break;
                        var (cx, cy) = PointsCenter(points);
                        var stroke = ParsePaint(e.StrokeColor, Paint.DefaultStroke);
                        var half = stroke.Visible ? Math.Max(0, StrokeWidth(e)) / 2 : 0;
                        for (var i = 0; i < points.Count; i++)
                        {
                            var padding = half;
                            if (e.Kind is ExcalidrawElementKind.Line or ExcalidrawElementKind.Arrow && points.Count > 1)
                            {
                                if (i == 0 && e.StartArrowhead is { } start)
                                    padding = Math.Max(padding, ArrowheadLength(start, Distance(points[0], points[1])) + half);
                                if (i == points.Count - 1 && e.EndArrowhead is { } end)
                                    padding = Math.Max(padding, ArrowheadLength(end, Distance(points[^2], points[^1])) + half);
                            }
                            var (x, y) = Rotate(points[i].X, points[i].Y, cx, cy, e.Angle);
                            Include(x, y, padding);
                        }
                        break;
                    }
                default:
                    {
                        var cx = e.X + e.Width / 2;
                        var cy = e.Y + e.Height / 2;
                        var stroke = ParsePaint(e.StrokeColor, Paint.DefaultStroke);
                        var padding = e.Kind == ExcalidrawElementKind.Image || !stroke.Visible || e.StrokeWidth <= 0
                            ? 0
                            : e.StrokeWidth / 2;
                        IncludeRotatedBox(e.X, e.Y, e.Width, e.Height, cx, cy, e.Angle, padding, Include);
                        break;
                    }
            }
        }
        return (left, top, right, bottom);
    }

    private static void IncludeRotatedBox(double x, double y, double width, double height, double cx, double cy, double angle,
        double padding, Action<double, double, double> include)
    {
        var x1 = x - padding;
        var y1 = y - padding;
        var x2 = x + width + padding;
        var y2 = y + height + padding;
        foreach (var (px, py) in new[] { (x1, y1), (x2, y1), (x2, y2), (x1, y2) })
        {
            var (rx, ry) = Rotate(px, py, cx, cy, angle);
            include(rx, ry, 0);
        }
    }

    private static (double X, double Y) Rotate(double x, double y, double cx, double cy, double angle)
    {
        if (Math.Abs(angle) < 1e-12)
            return (x, y);
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);
        var dx = x - cx;
        var dy = y - cy;
        return (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
    }

    // ───────────────────────── SVG helpers ─────────────────────────

    private readonly record struct Paint(string Color, double Alpha, bool Visible)
    {
        public static readonly Paint None = new("", 1, false);
        public static readonly Paint White = new("#FFFFFF", 1, true);
        public static readonly Paint DefaultStroke = new("#1E1E1E", 1, true);
    }

    private static Paint ParsePaint(string? value, Paint fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var text = value.Trim();
        if (text.Equals("transparent", StringComparison.OrdinalIgnoreCase) || text.Equals("none", StringComparison.OrdinalIgnoreCase))
            return Paint.None;
        if (text[0] != '#' || text.Length is not (4 or 5 or 7 or 9))
            return fallback;
        var hex = text[1..];
        for (var i = 0; i < hex.Length; i++)
            if (!Uri.IsHexDigit(hex[i]))
                return fallback;
        if (hex.Length is 3 or 4)
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        var alpha = 1.0;
        if (hex.Length == 8)
        {
            alpha = int.Parse(hex[6..], NumberStyles.HexNumber, Invariant) / 255.0;
            hex = hex[..6];
        }
        return new Paint("#" + hex.ToUpperInvariant(), alpha, alpha > 0);
    }

    private static string ShapeExtra(Paint fill, Paint stroke, string strokeStyle, double strokeWidth)
    {
        var parts = new List<string>();
        if (fill.Visible && fill.Alpha < 0.999)
            parts.Add($"fill-opacity=\"{CanvasSvg.N(fill.Alpha)}\"");
        var strokeExtra = StrokeExtra(stroke, strokeStyle, strokeWidth);
        if (strokeExtra.Length > 0)
            parts.Add(strokeExtra);
        return string.Join(' ', parts);
    }

    private static string StrokeExtra(Paint stroke, string strokeStyle, double strokeWidth)
    {
        if (!stroke.Visible || strokeWidth <= 0)
            return "";
        var parts = new List<string>();
        if (stroke.Alpha < 0.999)
            parts.Add($"stroke-opacity=\"{CanvasSvg.N(stroke.Alpha)}\"");
        var dash = DashArray(strokeStyle, strokeWidth);
        if (dash is not null)
            parts.Add($"stroke-dasharray=\"{dash}\"");
        return string.Join(' ', parts);
    }

    private static string FillAttributes(Paint fill) =>
        fill.Visible ? $"fill=\"{fill.Color}\" fill-opacity=\"{CanvasSvg.N(fill.Alpha)}\"" : "fill=\"none\"";

    private static string StrokeAttributes(Paint stroke, double strokeWidth, string extra)
    {
        if (!stroke.Visible || strokeWidth <= 0)
            return "stroke=\"none\"";
        var attrs = $"stroke=\"{stroke.Color}\" stroke-width=\"{CanvasSvg.N(strokeWidth)}\" stroke-linejoin=\"round\"";
        if (stroke.Alpha < 0.999)
            attrs += $" stroke-opacity=\"{CanvasSvg.N(stroke.Alpha)}\"";
        if (extra.Length > 0)
            attrs += " " + extra;
        return attrs;
    }

    private static string? DashArray(string style, double width)
    {
        if (width <= 0)
            return null;
        return style switch
        {
            "dashed" => $"{CanvasSvg.N(width * 4)} {CanvasSvg.N(width * 3)}",
            "dotted" => $"{CanvasSvg.N(width)} {CanvasSvg.N(width * 3)}",
            _ => null,
        };
    }

    private static bool BeginGroup(CanvasSvg svg, double cx, double cy, double angle, double opacity)
    {
        opacity = Math.Clamp(opacity, 0, 1);
        var rotated = Math.Abs(angle) > 1e-12;
        if (!rotated && opacity >= 0.999)
            return false;
        var attrs = new StringBuilder("<g");
        if (opacity < 0.999)
            attrs.Append($" opacity=\"{CanvasSvg.N(opacity)}\"");
        if (rotated)
            attrs.Append($" transform=\"rotate({CanvasSvg.N(Degree(angle))} {CanvasSvg.N(cx)} {CanvasSvg.N(cy)})\"");
        attrs.Append('>');
        svg.Raw(attrs.ToString());
        return true;
    }

    private static void EndGroup(CanvasSvg svg, bool wrapped)
    {
        if (wrapped)
            svg.Raw("</g>");
    }

    private static double Degree(double radians) => radians * 180 / Math.PI;

    /// <summary>Writes <paramref name="svg"/> to <paramref name="outputPath"/> through a sibling temp file, so failure never touches an existing file.</summary>
    internal static void WriteAtomically(string outputPath, string svg, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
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
