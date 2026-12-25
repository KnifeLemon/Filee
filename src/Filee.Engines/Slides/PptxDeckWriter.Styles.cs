// Fills, lines, effects, 3D, pictures and links of the PPTX deck writer, as DrawingML has them (ECMA-376 Part 1, 20.1.8):
//
// - Fills: solid; gradients along a line or out from a focus (an elliptical one, which DrawingML doesn't have, as a circular
//   one); pictures cropped, stretched or tiled; two-colour patterns by their DrawingML names.
// - Lines: width, colour, preset dashes where the pattern is one, else their lengths (a:custDash), caps, joins, compound
//   lines and arrowheads in the nearest of DrawingML's three sizes.
// - Effects of shapes, groups and text: glow, outer and inner shadow, reflection, soft edges, blur, fill overlay (a second
//   outer shadow as a preset one). 3D: a camera turned as the shape is (or an oblique one), the light, and the solid:
//   extrusion, bevels, contour, material. An extrusion that says no light gets PowerPoint's own.
// - Pictures: PNG, JPEG, GIF, BMP, TIFF, EMF and WMF as they are, others as PNG, each once.
// - Links: web and mail addresses, and slides of the deck by name ("#page3").

using System.Security.Cryptography;
using System.Text;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Pptx;
using Filee.Engines.Odf.Draw;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Slides;

internal sealed partial class PptxDeckWriter
{
    /// <summary>The fallback pictures of equations are drawn at this resolution.</summary>
    private const float FallbackDpi = 144;

    /// <summary>Longest side of a fallback picture, in pixels.</summary>
    private const float MaxFallbackSide = 4000;

    /// <summary>DrawingML's pattern names (ST_PresetPatternVal).</summary>
    private static readonly HashSet<string> Patterns =
    [
        "pct5", "pct10", "pct20", "pct25", "pct30", "pct40", "pct50", "pct60", "pct70", "pct75", "pct80", "pct90", "horz", "vert", "ltHorz", "ltVert", "dkHorz", "dkVert",
        "narHorz", "narVert", "dashHorz", "dashVert", "cross", "dnDiag", "upDiag", "ltDnDiag", "ltUpDiag", "dkDnDiag", "dkUpDiag", "wdDnDiag", "wdUpDiag", "dashDnDiag",
        "dashUpDiag", "diagCross", "smCheck", "lgCheck", "smGrid", "lgGrid", "dotGrid", "smConfetti", "lgConfetti", "horzBrick", "diagBrick", "solidDmnd", "openDmnd",
        "dotDmnd", "plaid", "sphere", "weave", "divot", "shingle", "wave", "trellis", "zigZag",
    ];

    /// <summary>DrawingML's preset dashes as multiples of the line width.</summary>
    private static readonly (string Name, float[] Dash)[] Dashes =
    [
        ("dot", [1, 3]), ("dash", [4, 3]), ("lgDash", [8, 3]), ("dashDot", [4, 3, 1, 3]), ("lgDashDot", [8, 3, 1, 3]), ("lgDashDotDot", [8, 3, 1, 3, 1, 3]),
        ("sysDot", [1, 1]), ("sysDash", [3, 1]), ("sysDashDot", [3, 1, 1, 1]), ("sysDashDotDot", [3, 1, 1, 1, 1, 1]),
    ];

    // ───────────────────────── Fills ─────────────────────────

    internal static string Color(SKColor color) =>
        $"<a:srgbClr val=\"{Rgb(color)}\"" + (color.Alpha == 255 ? "/>" : $"><a:alpha val=\"{Share(color.Alpha / 255.0)}\"/></a:srgbClr>");

    private static string Rgb(SKColor color) => $"{color.Red:X2}{color.Green:X2}{color.Blue:X2}";

    private string Fill(SlideFill fill)
    {
        switch (fill)
        {
            case SolidFill solid:
                return $"<a:solidFill>{Color(solid.Color)}</a:solidFill>";
            case GradientFill { Stops.Count: > 0 } gradient:
                return Gradient(gradient);
            case PictureFill picture:
                return BlipFill("a:blipFill", picture) ?? "<a:noFill/>";
            case PatternFill pattern:
                return $"<a:pattFill prst=\"{(Patterns.Contains(pattern.Preset) ? pattern.Preset : "pct50")}\"><a:fgClr>{Color(pattern.Foreground)}</a:fgClr><a:bgClr>{Color(pattern.Background)}</a:bgClr></a:pattFill>";
            default:
                return "<a:noFill/>";
        }
    }

    internal static string Gradient(GradientFill gradient)
    {
        var stops = new List<GradientStop>();
        foreach (var stop in gradient.Stops.OrderBy(s => s.Position))
        {
            if (stops.Count == 0 || stops[^1] != stop)
                stops.Add(stop);
        }
        if (stops.Count == 1)
            stops.Add(stops[0] with { Position = 1 });
        var sb = new StringBuilder($"<a:gradFill rotWithShape=\"{(gradient.RotateWithShape ? 1 : 0)}\"><a:gsLst>");
        foreach (var stop in stops)
            sb.Append($"<a:gs pos=\"{Share(stop.Position)}\">{Color(stop.Color)}</a:gs>");
        sb.Append("</a:gsLst>");
        if (gradient.Shape == GradientShape.Linear)
            return sb.Append($"<a:lin ang=\"{N(Angle(gradient.Angle))}\" scaled=\"{(gradient.Scaled ? 1 : 0)}\"/></a:gradFill>").ToString();
        return sb.Append($"<a:path path=\"{(gradient.Shape == GradientShape.Rectangle ? "rect" : "circle")}\"><a:fillToRect {Insets(gradient.Focus)}/></a:path></a:gradFill>").ToString();
    }

    internal static string Insets(SKRect insets) =>
        $"l=\"{Share(insets.Left, -10, 10)}\" t=\"{Share(insets.Top, -10, 10)}\" r=\"{Share(insets.Right, -10, 10)}\" b=\"{Share(insets.Bottom, -10, 10)}\"";

    /// <summary>A picture fill, as a shape's fill (a:blipFill) or a picture's (p:blipFill); null when its picture can't be stored.</summary>
    private string? BlipFill(string element, PictureFill fill) =>
        Media(fill.Image.Data) is { } media ? BlipFill(element, fill, _part.Relate("image", "../media/" + media), _scale) : null;

    /// <param name="relationship">The picture's relationship in the part being written.</param>
    /// <param name="scale">Points of the file to a point of the model.</param>
    internal static string BlipFill(string element, PictureFill fill, string relationship, double scale)
    {
        long Emu(double points) => Emus(points, scale);
        var effects = new StringBuilder();
        if (fill.Effects is { IsNone: false } e)
        {
            if (e.Alpha < 1)
                effects.Append($"<a:alphaModFix amt=\"{Share(e.Alpha)}\"/>");
            if (e.BiLevel is { } threshold)
                effects.Append($"<a:biLevel thresh=\"{Share(threshold)}\"/>");
            if (e.Duotone is var (dark, light))
                effects.Append($"<a:duotone>{Color(dark)}{Color(light)}</a:duotone>");
            if (e.Grayscale)
                effects.Append("<a:grayscl/>");
            if (e.Brightness != 0 || e.Contrast != 0)
                effects.Append($"<a:lum bright=\"{Share(e.Brightness, -1)}\" contrast=\"{Share(e.Contrast, -1)}\"/>");
        }
        var sb = new StringBuilder($"<{element}{(element[0] == 'a' ? " rotWithShape=\"1\"" : "")}><a:blip r:embed=\"{relationship}\"{(effects.Length == 0 ? "/>" : $">{effects}</a:blip>")}");
        if (fill.Crop != SKRect.Empty)
            sb.Append($"<a:srcRect {Insets(fill.Crop)}/>");
        if (fill.Tile is { } tile)
        {
            var flip = (tile.FlipX, tile.FlipY) switch { (true, true) => "xy", (true, _) => "x", (_, true) => "y", _ => "none" };
            var align = tile.Align is "t" or "tr" or "l" or "ctr" or "r" or "bl" or "b" or "br" ? tile.Align : "tl";
            sb.Append($"<a:tile tx=\"{N(Emu(tile.OffsetX))}\" ty=\"{N(Emu(tile.OffsetY))}\" sx=\"{Share(tile.ScaleX * scale, -100, 100)}\" sy=\"{Share(tile.ScaleY * scale, -100, 100)}\" flip=\"{flip}\" algn=\"{align}\"/>");
        }
        else
        {
            sb.Append(fill.Stretch == SKRect.Empty ? "<a:stretch><a:fillRect/></a:stretch>" : $"<a:stretch><a:fillRect {Insets(fill.Stretch)}/></a:stretch>");
        }
        return sb.Append($"</{element}>").ToString();
    }

    // ───────────────────────── Lines ─────────────────────────

    /// <param name="inherited">Nothing said means no line (a placeholder's, a text box's).</param>
    /// <param name="name">a:ln, or a cell's border.</param>
    private string Line(SlideLine? line, bool inherited = false, string name = "ln")
    {
        if (line is null)
            return inherited ? "" : $"<a:{name}><a:noFill/></a:{name}>";
        var width = float.IsFinite(line.Width) ? Math.Clamp(line.Width, 0, 1584) : 0;
        var sb = new StringBuilder($"<a:{name} w=\"{N(Math.Min(Emu(width), 20_116_800))}\"");
        sb.Append(line.Cap switch { SKStrokeCap.Round => " cap=\"rnd\"", SKStrokeCap.Square => " cap=\"sq\"", _ => " cap=\"flat\"" });
        sb.Append(line.Compound switch
        {
            LineCompound.Double => " cmpd=\"dbl\"",
            LineCompound.ThickThin => " cmpd=\"thickThin\"",
            LineCompound.ThinThick => " cmpd=\"thinThick\"",
            LineCompound.Triple => " cmpd=\"tri\"",
            _ => "",
        }).Append('>');
        // A line has a colour, gradient or pattern, no picture.
        sb.Append(Fill(line.Fill is PictureFill ? new SolidFill(SlidePaint.Representative(line.Fill)) : line.Fill)).Append(Dash(line.Dash));
        sb.Append(line.Join switch { SKStrokeJoin.Miter => "<a:miter lim=\"800000\"/>", SKStrokeJoin.Bevel => "<a:bevel/>", _ => "<a:round/>" });
        return sb.Append(End("headEnd", line.Head)).Append(End("tailEnd", line.Tail)).Append($"</a:{name}>").ToString();
    }

    internal static string Dash(float[]? dash)
    {
        if (dash is not { Length: > 0 } || !dash.All(d => float.IsFinite(d) && d >= 0) || !(dash.Sum() > 0))
            return "";
        if (dash.Length % 2 != 0)
            dash = [.. dash, .. dash];
        foreach (var (name, preset) in Dashes)
        {
            if (preset.Length == dash.Length && preset.Zip(dash).All(p => Math.Abs(p.First - p.Second) < 0.05f))
                return $"<a:prstDash val=\"{name}\"/>";
        }
        var sb = new StringBuilder("<a:custDash>");
        for (var i = 0; i + 1 < dash.Length; i += 2)
            sb.Append($"<a:ds d=\"{Share(dash[i], 0, 1000)}\" sp=\"{Share(dash[i + 1], 0, 1000)}\"/>");
        return sb.Append("</a:custDash>").ToString();
    }

    internal static string End(string name, LineEnd end)
    {
        if (end.Kind == LineEndKind.None)
            return "";
        var type = end.Kind switch
        {
            LineEndKind.Stealth => "stealth",
            LineEndKind.Diamond => "diamond",
            LineEndKind.Oval => "oval",
            LineEndKind.Arrow => "arrow",
            _ => "triangle",
        };
        static string Step(float multiple) => multiple < 2.5f ? "sm" : multiple < 4 ? "med" : "lg";
        return $"<a:{name} type=\"{type}\" w=\"{Step(end.Width)}\" len=\"{Step(end.Length)}\"/>";
    }

    // ───────────────────────── Effects and 3D ─────────────────────────

    private string Effects(SlideEffects? effects)
    {
        if (effects is null || effects.IsNone)
            return "";
        // In the schema's order.
        var sb = new StringBuilder("<a:effectLst>");
        if (effects.Blur is { } blur)
            sb.Append($"<a:blur rad=\"{N(Size(blur.Radius))}\" grow=\"{(blur.Grows ? 1 : 0)}\"/>");
        if (effects.Overlay is { } overlay)
        {
            var blend = overlay.Blend switch { SKBlendMode.Multiply => "mult", SKBlendMode.Screen => "screen", SKBlendMode.Darken => "darken", SKBlendMode.Lighten => "lighten", _ => "over" };
            sb.Append($"<a:fillOverlay blend=\"{blend}\">{Fill(overlay.Fill)}</a:fillOverlay>");
        }
        if (effects.Glow is { } glow)
            sb.Append($"<a:glow rad=\"{N(Size(glow.Radius))}\">{Color(glow.Color)}</a:glow>");
        if (effects.InnerShadow is { } inner)
            sb.Append($"<a:innerShdw blurRad=\"{N(Size(inner.Blur))}\"{Thrown(inner)}>{Color(inner.Color)}</a:innerShdw>");
        if (effects.Shadow is { } shadow)
        {
            sb.Append($"<a:outerShdw blurRad=\"{N(Size(shadow.Blur))}\"{Thrown(shadow)}")
              .Append(shadow.IsPlain ? " algn=\"ctr\"" : Shaped(shadow.ScaleX, shadow.ScaleY, shadow.SkewX, shadow.SkewY, shadow.Align))
              .Append($" rotWithShape=\"{(shadow.TurnsWithShape ? 1 : 0)}\">{Color(shadow.Color)}</a:outerShdw>");
        }
        // A list has room for one outer shadow: the second is a preset one, which is never blurred.
        if (effects.SecondShadow is { } second)
            sb.Append($"<a:prstShdw prst=\"shdw1\"{Thrown(second)}>{Color(second.Color)}</a:prstShdw>");
        if (effects.Reflection is { } r)
        {
            sb.Append($"<a:reflection blurRad=\"{N(Size(r.Blur))}\" stA=\"{Share(r.StartAlpha)}\"{(r.StartPosition > 0 ? $" stPos=\"{Share(r.StartPosition)}\"" : "")} endA=\"{Share(r.EndAlpha)}\" endPos=\"{Share(r.EndPosition)}\" ")
              .Append($"dist=\"{N(Size(r.Distance))}\" dir=\"{N(Angle(r.Direction))}\"{(r.FadeDirection == 90 ? "" : $" fadeDir=\"{N(Angle(r.FadeDirection))}\"")}")
              .Append(Shaped(r.ScaleX, r.ScaleY, r.SkewX, r.SkewY, r.Align)).Append($" rotWithShape=\"{(r.TurnsWithShape ? 1 : 0)}\"/>");
        }
        if (effects.SoftEdge > 0)
            sb.Append($"<a:softEdge rad=\"{N(Size(effects.SoftEdge))}\"/>");
        return sb.Append("</a:effectLst>").ToString();
    }

    /// <summary>A shadow's offset as a distance and a direction.</summary>
    private string Thrown(SlideShadow shadow)
    {
        var distance = MathF.Sqrt(shadow.OffsetX * shadow.OffsetX + shadow.OffsetY * shadow.OffsetY);
        return $" dist=\"{N(Size(distance))}\" dir=\"{N(Angle(Math.Atan2(shadow.OffsetY, shadow.OffsetX) * 180 / Math.PI))}\"";
    }

    /// <summary>The scale, the lean and the fixed point of a shadow or a reflection.</summary>
    private static string Shaped(float scaleX, float scaleY, float skewX, float skewY, SKPoint align)
    {
        var sb = new StringBuilder();
        if (scaleX != 1)
            sb.Append($" sx=\"{Share(scaleX, -100, 100)}\"");
        if (scaleY != 1)
            sb.Append($" sy=\"{Share(scaleY, -100, 100)}\"");
        // Leans are between -90 and 90 degrees.
        static long Lean(float angle) => float.IsFinite(angle) ? (long)Math.Round(Math.Clamp(Math.IEEERemainder(angle, 180), -89.9, 89.9) * 60000) : 0;
        if (Lean(skewX) != 0)
            sb.Append($" kx=\"{N(Lean(skewX))}\"");
        if (Lean(skewY) != 0)
            sb.Append($" ky=\"{N(Lean(skewY))}\"");
        var row = align.Y < 0.25f ? "t" : align.Y > 0.75f ? "b" : "";
        var column = align.X < 0.25f ? "l" : align.X > 0.75f ? "r" : "";
        return sb.Append($" algn=\"{(row + column is { Length: > 0 } side ? side : "ctr")}\"").ToString();
    }

    /// <summary>A scene and a solid that turn off what a shape or text would inherit.</summary>
    private const string NoThreeD = "<a:scene3d><a:camera prst=\"orthographicFront\"/><a:lightRig rig=\"threePt\" dir=\"t\"/></a:scene3d><a:sp3d/>";

    private string ThreeD(SlideThreeD? three)
    {
        if (three is null || three.IsFlat && !three.HasSurface)
            return "";
        var depth = float.IsFinite(three.Depth) ? Math.Clamp(three.Depth, 0, 10_000) : 0;
        string camera;
        if (three is { Perspective: false, SkewAmount: > 0, RotationX: 0, RotationY: 0, RotationZ: 0 })
        {
            // An oblique view: DrawingML's has eight directions and shows half the depth.
            string[] sides = ["Right", "TopRight", "Top", "TopLeft", "Left", "BottomLeft", "Bottom", "BottomRight"];
            var side = float.IsFinite(three.SkewAngle) ? (int)Math.Round((three.SkewAngle % 360 + 360) % 360 / 45) % 8 : 1;
            camera = $"<a:camera prst=\"oblique{sides[side]}\"/>";
            depth = Math.Min(depth * three.SkewAmount * 2, 10_000);
        }
        else
        {
            var (latitude, longitude, revolution) = SlideCamera.Rotation(three.RotationX, three.RotationY, three.RotationZ);
            var field = three is { Perspective: true, FieldOfView: > 0 } ? $" fov=\"{N(Angle(Math.Clamp(three.FieldOfView, 1, 180)))}\"" : "";
            camera = $"<a:camera prst=\"{(three.Perspective ? "perspectiveFront" : "orthographicFront")}\"{field}>" +
                     $"<a:rot lat=\"{N(Angle(latitude))}\" lon=\"{N(Angle(longitude))}\" rev=\"{N(Angle(revolution))}\"/></a:camera>";
        }

        var attributes = new StringBuilder();
        if (float.IsFinite(three.Elevation) && three.Elevation != 0)
            attributes.Append($" z=\"{N(Emu(Math.Clamp(three.Elevation, -10_000, 10_000)))}\"");
        if (depth > 0)
            attributes.Append($" extrusionH=\"{N(Size(depth))}\"");
        if (three.ContourWidth > 0)
            attributes.Append($" contourW=\"{N(Size(Math.Min(three.ContourWidth, 10_000)))}\"");
        if (three.Material is { } material && Name(material, "") is { Length: > 0 } surface)
            attributes.Append($" prstMaterial=\"{surface}\"");
        var children = new StringBuilder();
        foreach (var (name, bevel) in new[] { ("bevelT", three.BevelTop), ("bevelB", three.BevelBottom) })
        {
            if (bevel is not null)
                children.Append(Bevel(name, bevel));
        }
        if (three.Color is { } own)
            children.Append($"<a:extrusionClr>{Color(own)}</a:extrusionClr>");
        if (three.ContourColor is { } contour)
            children.Append($"<a:contourClr>{Color(contour)}</a:contourClr>");
        var solid = attributes.Length == 0 && children.Length == 0 ? "" : $"<a:sp3d{attributes}" + (children.Length == 0 ? "/>" : $">{children}</a:sp3d>");
        return $"<a:scene3d>{camera}{LightRig(three.Light)}</a:scene3d>{solid}";
    }

    private string Bevel(string name, SlideBevel bevel) =>
        $"<a:{name} w=\"{N(Size(bevel.Width))}\" h=\"{N(Size(bevel.Height))}\" prst=\"{Name(bevel.Preset, "circle")}\"/>";

    private static string LightRig(SlideLight? light) => $"<a:lightRig rig=\"{Name(light?.Rig, "threePt")}\" dir=\"{Name(light?.Direction, "t")}\"" +
        (light is { Turn: not 0 } ? $"><a:rot lat=\"0\" lon=\"0\" rev=\"{N(Angle(light.Turn))}\"/></a:lightRig>" : "/>");

    /// <summary>The names DrawingML has for light rigs, their directions, materials and bevels (20.1.10).</summary>
    private static readonly HashSet<string> ThreeDNames =
    [
        "legacyFlat1", "legacyFlat2", "legacyFlat3", "legacyFlat4", "legacyNormal1", "legacyNormal2", "legacyNormal3", "legacyNormal4", "legacyHarsh1", "legacyHarsh2",
        "legacyHarsh3", "legacyHarsh4", "threePt", "balanced", "soft", "harsh", "flood", "contrasting", "morning", "sunrise", "sunset", "chilly", "freezing", "flat", "twoPt",
        "glow", "brightRoom", "tl", "t", "tr", "l", "r", "bl", "b", "br", "legacyMatte", "legacyPlastic", "legacyMetal", "legacyWireframe", "matte", "plastic", "metal",
        "warmMatte", "translucentPowder", "powder", "dkEdge", "softEdge", "clear", "softmetal", "relaxedInset", "circle", "slope", "cross", "angle", "softRound", "convex",
        "coolSlant", "divot", "riblet", "hardEdge", "artDeco",
    ];

    private static string Name(string? name, string fallback) => name is not null && ThreeDNames.Contains(name) ? name : fallback;

    // ───────────────────────── Pictures ─────────────────────────

    private readonly Dictionary<byte[], string?> _stored = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string> _media = new(StringComparer.Ordinal);
    private readonly SlidePictures _pictures = new();
    private long _mediaBytes;

    /// <summary>The name of a picture in ppt/media, stored once; null for one that can't be read.</summary>
    private string? Media(byte[] data)
    {
        if (_stored.TryGetValue(data, out var known))
            return known;
        string? name = null;
        if (OdpWriter.Media.Kind(data) is { } kind)
        {
            name = Store(data, kind.Extension, kind.MediaType);
        }
        else if (SlidePictures.IsConverted(data))
        {
            // JPEG XR, which few programs but PowerPoint show.
            if (_pictures.Png(data, _limits.MaxPicturePixels) is { } png)
                name = Store(png, "png", "image/png");
        }
        else if (data.Length > 0)
        {
            // WEBP and other formats Skia reads: PNG.
            using var bitmap = SKBitmap.Decode(data);
            if (bitmap is not null && (long)bitmap.Width * bitmap.Height <= _limits.MaxPicturePixels)
            {
                using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                if (encoded is not null)
                    name = Store(encoded.ToArray(), "png", "image/png");
            }
        }
        return _stored[data] = name;
    }

    private string Store(byte[] data, string extension, string mediaType)
    {
        var hash = Convert.ToHexString(SHA256.HashData(data));
        if (_media.TryGetValue(hash, out var known))
            return known;
        _mediaBytes += data.Length;
        if (_mediaBytes > _limits.MaxPackageBytes)
            throw DocumentLimits.TooLarge($"The presentation's pictures are larger than {DocumentLimits.Megabytes(_limits.MaxPackageBytes)} together.");
        var name = $"image{N(_media.Count + 1)}.{extension}";
        using (var target = _package.Create("ppt/media/" + name, extension, mediaType, compress: extension is "bmp" or "tif" or "emf" or "wmf"))
            target.Write(data);
        return _media[hash] = name;
    }

    // ───────────────────────── Links ─────────────────────────

    /// <summary>
    /// A click's a:hlinkClick for an address or a slide of the deck ("#" and its name); empty for what isn't allowed or
    /// isn't there.
    /// </summary>
    /// <param name="ownColor">The text keeps its colour instead of the theme's for links.</param>
    private string Click(string? link, bool ownColor = false)
    {
        if (link is null)
            return "";
        var keep = ownColor
            ? $"<a:extLst><a:ext uri=\"{{A12FA001-AC4F-418D-AE19-62706E023703}}\"><ahyp:hlinkClr xmlns:ahyp=\"{PptxSlideReader.LinkColor}\" val=\"tx\"/></a:ext></a:extLst>"
            : "";
        string Written(string attributes) => $"<a:hlinkClick {attributes}" + (keep.Length == 0 ? "/>" : $">{keep}</a:hlinkClick>");
        if (link.StartsWith('#'))
        {
            return _part.IsSlide && _slideNames.TryGetValue(Uri.UnescapeDataString(link[1..]), out var index)
                ? Written($"r:id=\"{_part.Relate("slide", $"slide{N(index + 1)}.xml")}\" action=\"ppaction://hlinksldjump\"")
                : "";
        }
        return PptxWriter.Hyperlink(link) is { } address ? Written($"r:id=\"{_part.Relate("hyperlink", address, external: true)}\"") : "";
    }

    // ───────────────────────── Fallback pictures ─────────────────────────

    private (FontResolver Fonts, Shaper Shaper)? _drawing;

    private void DisposeDrawing() => _drawing?.Shaper.Dispose();

    /// <summary>
    /// A shape's text with its equations drawn by the slide renderer on a transparent ground, for readers without Office
    /// Math: the picture's relationship; null when it can't be drawn.
    /// </summary>
    private string? TextPicture(SlideShape shape)
    {
        var (w, h) = (shape.Bounds.Width, shape.Bounds.Height);
        if (!(w > 1 && h > 1))
            return null;
        var deck = new SlideDeck { Width = w, Height = h };
        var slide = new Slide();
        slide.Elements.Add(new SlideShape { Bounds = new SKRect(0, 0, w, h), Text = shape.Text });
        _drawing ??= (new FontResolver(), new Shaper());
        using var renderer = new SlideRenderer(_drawing.Value.Fonts, _drawing.Value.Shaper, _token);
        var page = renderer.Render(deck, slide, withBackground: false);
        var scale = Math.Min(FallbackDpi / 72f, MaxFallbackSide / Math.Max(w, h));
        using var bitmap = new SKBitmap(Math.Max(1, (int)Math.Ceiling(w * scale)), Math.Max(1, (int)Math.Ceiling(h * scale)), SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            page.Draw(canvas);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data is null ? null : _part.Relate("image", "../media/" + Store(data.ToArray(), "png", "image/png"));
    }
}
