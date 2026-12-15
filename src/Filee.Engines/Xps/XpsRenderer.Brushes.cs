// XPS brushes as Skia paints: solid colours (#AARRGGBB, #RRGGBB, sc#), linear and radial gradients, and image brushes
// (PNG, JPEG, GIF and BMP through Skia, TIFF through Magick.NET). A visual brush, or a picture Filee can't read
// (JPEG XR), has no paint: the shape is then drawn as its outline and named in the notice.

using System.Globalization;
using System.Xml.Linq;
using ImageMagick;
using SkiaSharp;

namespace Filee.Engines.Xps;

internal sealed partial class XpsRenderer
{
    /// <summary>A decoded picture and how many XPS units (1/96 inch) one of its pixels takes.</summary>
    private sealed record Picture(SKImage Image, double UnitsPerPixelX, double UnitsPerPixelY);

    /// <summary>
    /// The paint of a brush (a colour string or a brush element) filling a shape with these bounds; null when the brush
    /// can't be drawn.
    /// </summary>
    private SKPaint? Brush(object brush, SKRect bounds, Scope scope)
    {
        if (brush is string text)
            return Color(text) is { } color ? new SKPaint { Color = color, IsAntialias = true } : null;
        if (brush is not XElement element)
            return null;
        var opacity = Math.Clamp(Number(element.Attribute("Opacity"), 1), 0, 1);
        var paint = element.Name.LocalName switch
        {
            "SolidColorBrush" => Color((string?)element.Attribute("Color")) is { } c ? new SKPaint { Color = c } : null,
            "LinearGradientBrush" or "RadialGradientBrush" => Gradient(element, bounds, scope),
            "ImageBrush" => ImageBrush(element, bounds, scope),
            _ => null,
        };
        if (paint is null)
        {
            LeftOut.Add(element.Name.LocalName == "VisualBrush" ? "visual brush" : element.Name.LocalName);
            return null;
        }
        paint.IsAntialias = true;
        if (opacity < 1)
            paint.Color = paint.Color.WithAlpha((byte)Math.Round(paint.Color.Alpha * opacity));
        return paint;
    }

    /// <summary>"#AARRGGBB", "#RRGGBB", "sc#A,R,G,B" or "sc#R,G,B" (linear, 0–1); ICC colours by their first channels.</summary>
    private static SKColor? Color(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        text = text.Trim();
        if (text.StartsWith("sc#", StringComparison.OrdinalIgnoreCase))
        {
            if (Numbers(text[3..]) is not { Count: 3 or 4 } sc)
                return null;
            var (a, r, g, b) = sc.Count == 4 ? (sc[0], sc[1], sc[2], sc[3]) : (1, sc[0], sc[1], sc[2]);
            return new SKColor(ToSrgb(r), ToSrgb(g), ToSrgb(b), (byte)Math.Round(Math.Clamp(a, 0, 1) * 255));
        }
        if (text.StartsWith("ContextColor", StringComparison.Ordinal))
        {
            // "ContextColor profile.icc a,c1,c2,c3[,c4]": read as RGB, or CMYK with four channels.
            var space = text.IndexOf(' ', "ContextColor ".Length);
            if (space < 0 || Numbers(text[(space + 1)..]) is not { Count: >= 4 } cc)
                return null;
            var alpha = (byte)Math.Round(Math.Clamp(cc[0], 0, 1) * 255);
            if (cc.Count >= 5)
            {
                var k = 1 - Math.Clamp(cc[4], 0, 1);
                return new SKColor(Byte((1 - cc[1]) * k), Byte((1 - cc[2]) * k), Byte((1 - cc[3]) * k), alpha);
            }
            return new SKColor(Byte(cc[1]), Byte(cc[2]), Byte(cc[3]), alpha);
        }
        if (text.StartsWith('#') && uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return text.Length switch
            {
                9 => new SKColor(value),
                7 => new SKColor(value | 0xFF000000),
                _ => null,
            };
        }
        return null;
    }

    private static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    private static byte ToSrgb(double linear)
    {
        linear = Math.Clamp(linear, 0, 1);
        return Byte(linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055);
    }

    // ───────────────────────── Gradients ─────────────────────────

    private static SKPaint? Gradient(XElement brush, SKRect bounds, Scope scope)
    {
        var stops = brush.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith(".GradientStops", StringComparison.Ordinal))?
            .Elements().Where(e => e.Name.LocalName == "GradientStop")
            .Select(e => (Color: Color((string?)e.Attribute("Color")), Offset: Math.Clamp(Number(e.Attribute("Offset"), 0), 0, 1)))
            .Where(s => s.Color is not null)
            .OrderBy(s => s.Offset)
            .ToList() ?? [];
        if (stops.Count == 0)
            return null;
        if (stops.Count == 1)
            return new SKPaint { Color = stops[0].Color!.Value };
        var colors = stops.Select(s => s.Color!.Value).ToArray();
        var offsets = stops.Select(s => (float)s.Offset).ToArray();
        var mode = (string?)brush.Attribute("SpreadMethod") switch
        {
            "Reflect" => SKShaderTileMode.Mirror,
            "Repeat" => SKShaderTileMode.Repeat,
            _ => SKShaderTileMode.Clamp,
        };
        // Points are in the shape's bounding box (0–1) when MappingMode says so, else absolute.
        var matrix = (string?)brush.Attribute("MappingMode") == "RelativeToBoundingBox"
            ? SKMatrix.CreateScaleTranslation(bounds.Width, bounds.Height, bounds.Left, bounds.Top)
            : SKMatrix.Identity;
        if (Transform(brush, brush.Name.LocalName + ".Transform", "Transform", scope) is { } transform)
            matrix = transform.PreConcat(matrix);

        SKShader shader;
        if (brush.Name.LocalName == "LinearGradientBrush")
        {
            if (Point((string?)brush.Attribute("StartPoint")) is not { } start || Point((string?)brush.Attribute("EndPoint")) is not { } end)
                return null;
            shader = SKShader.CreateLinearGradient(start, end, colors, offsets, mode, matrix);
        }
        else
        {
            if (Point((string?)brush.Attribute("Center")) is not { } center)
                return null;
            var origin = Point((string?)brush.Attribute("GradientOrigin")) ?? center;
            var rx = (float)Number(brush.Attribute("RadiusX"), 0);
            var ry = (float)Number(brush.Attribute("RadiusY"), 0);
            if (rx <= 0 || ry <= 0)
                return new SKPaint { Color = colors[^1] };
            // A circle of radius RadiusX, stretched to the ellipse around the centre.
            var ellipse = SKMatrix.CreateScale(1, ry / rx, center.X, center.Y);
            var focus = new SKPoint(origin.X, center.Y + (origin.Y - center.Y) * rx / ry);
            shader = SKShader.CreateTwoPointConicalGradient(focus, 0, center, rx, colors, offsets, mode, matrix.PreConcat(ellipse));
        }
        return new SKPaint { Shader = shader };
    }

    // ───────────────────────── Pictures ─────────────────────────

    private SKPaint? ImageBrush(XElement brush, SKRect bounds, Scope scope)
    {
        var source = (string?)brush.Attribute("ImageSource");
        if (XpsPackage.Resolve(scope.BaseDir, source) is not { } part || LoadPicture(part) is not { } picture)
        {
            LeftOut.Add("picture " + Path.GetExtension(source ?? "").ToLowerInvariant());
            return null;
        }
        var imageWidth = picture.Image.Width * picture.UnitsPerPixelX;
        var imageHeight = picture.Image.Height * picture.UnitsPerPixelY;
        if (Rect((string?)brush.Attribute("Viewbox"), (string?)brush.Attribute("ViewboxUnits"), new SKRect(0, 0, (float)imageWidth, (float)imageHeight)) is not { } viewbox
            || Rect((string?)brush.Attribute("Viewport"), (string?)brush.Attribute("ViewportUnits"), bounds) is not { } viewport
            || viewbox.Width <= 0 || viewbox.Height <= 0 || viewport.Width <= 0 || viewport.Height <= 0)
            return null;

        // The part of the picture in the viewbox, in pixels, stretched over the viewport.
        var crop = SKRectI.Round(new SKRect(
            (float)(viewbox.Left / picture.UnitsPerPixelX), (float)(viewbox.Top / picture.UnitsPerPixelY),
            (float)(viewbox.Right / picture.UnitsPerPixelX), (float)(viewbox.Bottom / picture.UnitsPerPixelY)));
        crop.Intersect(new SKRectI(0, 0, picture.Image.Width, picture.Image.Height));
        if (crop.Width <= 0 || crop.Height <= 0)
            return null;
        using var image = crop == new SKRectI(0, 0, picture.Image.Width, picture.Image.Height) ? null : picture.Image.Subset(crop);
        var tile = image ?? picture.Image;
        var matrix = SKMatrix.CreateScaleTranslation(viewport.Width / tile.Width, viewport.Height / tile.Height, viewport.Left, viewport.Top);
        if (Transform(brush, "ImageBrush.Transform", "Transform", scope) is { } transform)
            matrix = transform.PreConcat(matrix);
        var (x, y) = (string?)brush.Attribute("TileMode") switch
        {
            "Tile" => (SKShaderTileMode.Repeat, SKShaderTileMode.Repeat),
            "FlipX" => (SKShaderTileMode.Mirror, SKShaderTileMode.Repeat),
            "FlipY" => (SKShaderTileMode.Repeat, SKShaderTileMode.Mirror),
            "FlipXY" => (SKShaderTileMode.Mirror, SKShaderTileMode.Mirror),
            _ => (SKShaderTileMode.Decal, SKShaderTileMode.Decal),
        };
        return new SKPaint { Shader = tile.ToShader(x, y, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), matrix) };
    }

    /// <summary>"x,y,width,height", absolute or relative to <paramref name="relativeTo"/> (RelativeToBoundingBox).</summary>
    private static SKRect? Rect(string? text, string? units, SKRect relativeTo)
    {
        if (Numbers(text) is not { Count: 4 } r)
            return null;
        var rect = SKRect.Create((float)r[0], (float)r[1], (float)r[2], (float)r[3]);
        return units == "RelativeToBoundingBox"
            ? SKRect.Create(relativeTo.Left + rect.Left * relativeTo.Width, relativeTo.Top + rect.Top * relativeTo.Height,
                rect.Width * relativeTo.Width, rect.Height * relativeTo.Height)
            : rect;
    }

    /// <summary>A picture with more pixels than this isn't read.</summary>
    private const long MaxPicturePixels = 200_000_000;

    /// <summary>A picture part, decoded once; null when it is missing, too large or a kind Filee can't read here.</summary>
    private Picture? LoadPicture(string part)
    {
        if (_pictures.TryGetValue(part, out var cached))
            return cached;
        Picture? picture = null;
        if (_package.Read(part, XpsPackage.MaxResourceBytes) is { } bytes)
        {
            try
            {
                // The header first: its resolution sets the picture's size on the page, and a huge one is refused
                // (Skia decodes 4 bytes a pixel, so 200 MP is about 800 MB).
                var info = new MagickImageInfo(bytes);
                if (info.Width > 0 && info.Height > 0 && (long)info.Width * info.Height <= MaxPicturePixels)
                {
                    var image = SKImage.FromEncodedData(bytes);
                    if (image is null)
                    {
                        using var magick = new MagickImage(bytes);
                        image = SKImage.FromEncodedData(magick.ToByteArray(MagickFormat.Png));
                    }
                    // A resolution without a unit (a PNG without pHYs, a JPEG without JFIF) says nothing.
                    var dpi = info.Density is { Units: not DensityUnit.Undefined } density ? density.ChangeUnits(DensityUnit.PixelsPerInch) : null;
                    if (image is not null)
                        picture = new Picture(image, UnitsPerPixel(dpi?.X), UnitsPerPixel(dpi?.Y));
                }
            }
            catch (MagickException)
            {
                picture = null;
            }
        }
        _pictures[part] = picture;
        return picture;
    }

    /// <summary>XPS units per pixel at a resolution: 96 dpi (one unit per pixel) when the picture names none.</summary>
    private static double UnitsPerPixel(double? dpi) => dpi is > 1 and < 100_000 ? 96 / dpi.Value : 1;
}
