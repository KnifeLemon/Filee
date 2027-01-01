// SVGA 1.x movie.spec JSON reader (ZIP package): movie viewBox, fps and frames, image key to package file map,
// sprite frames with layout, transform, clipPath and shapes (SVG path, rounded rect, ellipse; "keep" reuses previous).

using System.Globalization;
using System.Text.Json;

namespace Filee.Engines.Magick;

internal static class SvgaJson
{
    /// <summary>Parses movie.spec, loading each referenced package picture through <paramref name="loadAsset"/>.</summary>
    public static SvgaMovie Parse(ReadOnlyMemory<byte> spec, Func<string, string, byte[]?> loadAsset)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(spec, new JsonDocumentOptions
            {
                MaxDepth = 64,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            });
        }
        catch (JsonException ex)
        {
            throw Svga.Refuse("The SVGA movie.spec is not valid JSON.", ex);
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw Svga.Refuse("The SVGA movie.spec is not a JSON object.");
            var version = OptionalString(root, "ver", "");
            if (!root.TryGetProperty("movie", out var movieElement) || movieElement.ValueKind != JsonValueKind.Object)
                throw Svga.Refuse("The SVGA movie.spec has no movie object.");
            if (!movieElement.TryGetProperty("viewBox", out var viewBox) || viewBox.ValueKind != JsonValueKind.Object)
                throw Svga.Refuse("The SVGA movie.spec has no movie.viewBox.");
            var viewWidth = RequiredNumber(viewBox, "width", "viewBox.width");
            var viewHeight = RequiredNumber(viewBox, "height", "viewBox.height");
            var fps = OptionalInt(movieElement, "fps", 20);
            if (fps == 0)
                fps = 20;
            var frameCount = OptionalInt(movieElement, "frames", 0);

            var movie = new SvgaMovie
            {
                Version = version,
                ViewWidth = viewWidth,
                ViewHeight = viewHeight,
                Fps = fps,
                FrameCount = frameCount,
            };
            ReadImages(root, movie, loadAsset);
            ReadSprites(root, movie);
            ReadAudios(root, movie);
            return movie;
        }
    }

    private static void ReadImages(JsonElement root, SvgaMovie movie, Func<string, string, byte[]?> loadAsset)
    {
        if (!root.TryGetProperty("images", out var images) || images.ValueKind is JsonValueKind.Null)
            return;
        if (images.ValueKind != JsonValueKind.Object)
            throw Svga.Refuse("The SVGA movie.spec's images field is not an object.");
        long assetBytes = 0;
        foreach (var property in images.EnumerateObject())
        {
            var key = property.Name;
            if (key.Length == 0 || key.Length > Svga.MaxTextLength)
                throw Svga.Refuse("An SVGA image key is empty or too long.");
            if (property.Value.ValueKind != JsonValueKind.String)
                throw Svga.Refuse($"The SVGA movie.spec's image '{key}' is not a file name.");
            var fileName = property.Value.GetString()!;
            if (fileName.Length == 0 || fileName.Length > Svga.MaxTextLength)
                continue;
            if (!movie.Images.ContainsKey(SvgaMovie.AssetKey(key)) && movie.Images.Count >= Svga.MaxImages)
                throw Svga.Refuse($"The SVGA animation has more than {Svga.MaxImages} assets.");
            var bytes = fileName.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? DecodeDataUri(fileName)
                : loadAsset(key, fileName);
            if (bytes is not { Length: > 0 })
                continue;
            assetBytes += bytes.Length;
            if (assetBytes > Svga.MaxDecompressedBytes)
                throw Svga.Refuse("The SVGA animation's assets are too large to read.");
            movie.Images[SvgaMovie.AssetKey(key)] = bytes;
        }
    }

    private static byte[]? DecodeDataUri(string value)
    {
        var comma = value.IndexOf(',');
        if (comma < 0)
            return null;
        var header = value[..comma];
        if (!header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            return null;
        var payload = value[(comma + 1)..];
        if ((long)payload.Length * 3 / 4 > Svga.MaxEntryBytes)
            throw Svga.Refuse("An embedded SVG image is too large to read.");
        try
        {
            return Convert.FromBase64String(payload);
        }
        catch (FormatException ex)
        {
            throw Svga.Refuse("An embedded SVGA image is not valid base64.", ex);
        }
    }

    private static void ReadSprites(JsonElement root, SvgaMovie movie)
    {
        if (!root.TryGetProperty("sprites", out var sprites) || sprites.ValueKind is JsonValueKind.Null)
            return;
        if (sprites.ValueKind != JsonValueKind.Array)
            throw Svga.Refuse("The SVGA movie.spec's sprites field is not an array.");
        foreach (var spriteElement in sprites.EnumerateArray())
        {
            if (movie.Sprites.Count >= Svga.MaxSprites)
                throw Svga.Refuse($"The SVGA animation has more than {Svga.MaxSprites} sprites.");
            if (spriteElement.ValueKind != JsonValueKind.Object)
                throw Svga.Refuse("An SVGA sprite is not an object.");
            var sprite = new SvgaSprite
            {
                ImageKey = OptionalString(spriteElement, "imageKey", ""),
                MatteKey = OptionalString(spriteElement, "matteKey", ""),
            };
            if (!spriteElement.TryGetProperty("frames", out var frames) || frames.ValueKind != JsonValueKind.Array)
                throw Svga.Refuse("An SVGA sprite has no frames array.");
            foreach (var frameElement in frames.EnumerateArray())
            {
                if (sprite.Frames.Count >= Svga.MaxFrames)
                    throw Svga.Refuse($"An SVGA sprite has more than {Svga.MaxFrames} frames.");
                sprite.Frames.Add(ParseFrame(frameElement));
            }
            movie.Sprites.Add(sprite);
        }
    }

    private static void ReadAudios(JsonElement root, SvgaMovie movie)
    {
        if (!root.TryGetProperty("audios", out var audios) || audios.ValueKind is JsonValueKind.Null)
            return;
        if (audios.ValueKind != JsonValueKind.Array)
            throw Svga.Refuse("The SVGA movie.spec's audios field is not an array.");
        foreach (var audioElement in audios.EnumerateArray())
        {
            if (movie.Audios.Count >= Svga.MaxAudios)
                throw Svga.Refuse($"The SVGA animation has more than {Svga.MaxAudios} audio cues.");
            if (audioElement.ValueKind != JsonValueKind.Object)
                throw Svga.Refuse("An SVGA audio cue is not an object.");
            movie.Audios.Add(new SvgaAudio
            {
                AudioKey = OptionalString(audioElement, "audioKey", ""),
                StartFrame = OptionalInt(audioElement, "startFrame", 0),
                EndFrame = OptionalInt(audioElement, "endFrame", 0),
                StartTime = OptionalInt(audioElement, "startTime", 0),
                TotalTime = OptionalInt(audioElement, "totalTime", 0),
            });
        }
    }

    private static SvgaFrame ParseFrame(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Svga.Refuse("An SVGA frame is not an object.");
        var frame = new SvgaFrame
        {
            Alpha = OptionalNumber(element, "alpha", 0),
            Layout = ParseLayout(element),
            Transform = ParseTransform(element),
            ClipPath = OptionalString(element, "clipPath", ""),
        };
        if (element.TryGetProperty("shapes", out var shapes) && shapes.ValueKind is not JsonValueKind.Null)
        {
            if (shapes.ValueKind != JsonValueKind.Array)
                throw Svga.Refuse("An SVGA frame's shapes field is not an array.");
            foreach (var shape in shapes.EnumerateArray())
            {
                if (frame.Shapes.Count >= Svga.MaxShapesPerFrame)
                    throw Svga.Refuse($"An SVGA frame has more than {Svga.MaxShapesPerFrame} shapes.");
                frame.Shapes.Add(ParseShape(shape));
            }
        }
        return frame;
    }

    private static SvgaLayout ParseLayout(JsonElement frame)
    {
        if (!frame.TryGetProperty("layout", out var layout) || layout.ValueKind is JsonValueKind.Null)
            return new SvgaLayout(0, 0, 0, 0);
        if (layout.ValueKind != JsonValueKind.Object)
            throw Svga.Refuse("An SVGA frame's layout is not an object.");
        return new SvgaLayout(
            OptionalNumber(layout, "x", 0),
            OptionalNumber(layout, "y", 0),
            OptionalNumber(layout, "width", 0),
            OptionalNumber(layout, "height", 0));
    }

    private static SvgaTransform ParseTransform(JsonElement parent)
    {
        if (!parent.TryGetProperty("transform", out var transform) || transform.ValueKind is JsonValueKind.Null)
            return SvgaTransform.Identity;
        if (transform.ValueKind != JsonValueKind.Object)
            throw Svga.Refuse("An SVGA transform is not an object.");
        return new SvgaTransform(
            OptionalNumber(transform, "a", 1),
            OptionalNumber(transform, "b", 0),
            OptionalNumber(transform, "c", 0),
            OptionalNumber(transform, "d", 1),
            OptionalNumber(transform, "tx", 0),
            OptionalNumber(transform, "ty", 0));
    }

    private static SvgaShape ParseShape(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Svga.Refuse("An SVGA shape is not an object.");
        var type = ParseShapeType(element);
        var args = FindArgs(element, type);
        var shape = new SvgaShape
        {
            Type = type,
            PathData = type == SvgaShapeType.Shape ? OptionalString(args, "d", "") : "",
            X = type is SvgaShapeType.Rect or SvgaShapeType.Ellipse ? OptionalNumber(args, "x", 0) : 0,
            Y = type is SvgaShapeType.Rect or SvgaShapeType.Ellipse ? OptionalNumber(args, "y", 0) : 0,
            Width = type == SvgaShapeType.Rect ? OptionalNumber(args, "width", 0) : 0,
            Height = type == SvgaShapeType.Rect ? OptionalNumber(args, "height", 0) : 0,
            CornerRadius = type == SvgaShapeType.Rect ? OptionalNumber(args, "cornerRadius", 0) : 0,
            RadiusX = type == SvgaShapeType.Ellipse ? OptionalNumber(args, "radiusX", 0) : 0,
            RadiusY = type == SvgaShapeType.Ellipse ? OptionalNumber(args, "radiusY", 0) : 0,
            Style = ParseStyle(element),
            Transform = ParseTransform(element),
        };
        return shape;
    }

    private static SvgaShapeType ParseShapeType(JsonElement element)
    {
        if (!element.TryGetProperty("type", out var type))
            return SvgaShapeType.Shape;
        if (type.ValueKind == JsonValueKind.Number)
        {
            var number = Number(type, "shape type");
            if (number is >= 0 and <= 3 && number == MathF.Floor(number))
                return (SvgaShapeType)(int)number;
            throw Svga.Refuse($"Unsupported SVGA shape type ({number}).");
        }
        if (type.ValueKind == JsonValueKind.String)
        {
            return type.GetString()?.ToLowerInvariant() switch
            {
                "shape" => SvgaShapeType.Shape,
                "rect" => SvgaShapeType.Rect,
                "ellipse" => SvgaShapeType.Ellipse,
                "keep" => SvgaShapeType.Keep,
                _ => throw Svga.Refuse("An SVGA shape has an unknown type."),
            };
        }
        throw Svga.Refuse("An SVGA shape's type is not a name or number.");
    }

    private static JsonElement FindArgs(JsonElement shape, SvgaShapeType type)
    {
        if (shape.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Object)
            return args;
        var alternate = type switch
        {
            SvgaShapeType.Shape => "shape",
            SvgaShapeType.Rect => "rect",
            SvgaShapeType.Ellipse => "ellipse",
            _ => "",
        };
        if (alternate.Length > 0 && shape.TryGetProperty(alternate, out var value) && value.ValueKind == JsonValueKind.Object)
            return value;
        return default;
    }

    private static SvgaStyle? ParseStyle(JsonElement shape)
    {
        if (!shape.TryGetProperty("styles", out var styles) || styles.ValueKind is JsonValueKind.Null)
            return null;
        if (styles.ValueKind != JsonValueKind.Object)
            throw Svga.Refuse("An SVGA shape's styles field is not an object.");
        var dashI = OptionalNumber(styles, "lineDashI", 0);
        var dashII = OptionalNumber(styles, "lineDashII", 0);
        var dashIII = OptionalNumber(styles, "lineDashIII", 0);
        if (styles.TryGetProperty("lineDash", out var dash) && dash.ValueKind is JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in dash.EnumerateArray())
            {
                var value = Number(item, "lineDash");
                if (index == 0)
                    dashI = value;
                else if (index == 1)
                    dashII = value;
                else if (index == 2)
                    dashIII = value;
                index++;
            }
        }
        return new SvgaStyle
        {
            Fill = OptionalColor(styles, "fill"),
            Stroke = OptionalColor(styles, "stroke"),
            StrokeWidth = OptionalNumber(styles, "strokeWidth", 0),
            LineCap = ParseLineCap(styles),
            LineJoin = ParseLineJoin(styles),
            MiterLimit = OptionalNumber(styles, "miterLimit", 0),
            LineDashI = dashI,
            LineDashII = dashII,
            LineDashIII = dashIII,
        };
    }

    private static SvgaColor? OptionalColor(JsonElement styles, string name)
    {
        if (!styles.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null)
            return null;
        if (value.ValueKind == JsonValueKind.Array)
        {
            var components = new float[4];
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                if (index >= 4)
                    throw Svga.Refuse($"An SVGA {name} colour has more than four components.");
                components[index++] = Number(item, $"{name} colour");
            }
            if (index != 4)
                throw Svga.Refuse($"An SVGA {name} colour has fewer than four components.");
            return new SvgaColor(components[0], components[1], components[2], components[3]);
        }
        if (value.ValueKind == JsonValueKind.Object)
        {
            return new SvgaColor(
                OptionalNumber(value, "r", 0),
                OptionalNumber(value, "g", 0),
                OptionalNumber(value, "b", 0),
                OptionalNumber(value, "a", 0));
        }
        throw Svga.Refuse($"An SVGA {name} colour is neither an array nor an object.");
    }

    private static int ParseLineCap(JsonElement styles)
    {
        if (!styles.TryGetProperty("lineCap", out var value) || value.ValueKind is JsonValueKind.Null)
            return 0;
        if (value.ValueKind == JsonValueKind.Number)
            return (int)Number(value, "lineCap");
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString()?.ToLowerInvariant() switch
            {
                "butt" => 0,
                "round" => 1,
                "square" => 2,
                _ => throw Svga.Refuse("An SVGA shape has an unknown line cap."),
            };
        throw Svga.Refuse("An SVGA shape's line cap is neither a number nor a name.");
    }

    private static int ParseLineJoin(JsonElement styles)
    {
        if (!styles.TryGetProperty("lineJoin", out var value) || value.ValueKind is JsonValueKind.Null)
            return 0;
        if (value.ValueKind == JsonValueKind.Number)
            return (int)Number(value, "lineJoin");
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString()?.ToLowerInvariant() switch
            {
                "miter" => 0,
                "round" => 1,
                "bevel" => 2,
                _ => throw Svga.Refuse("An SVGA shape has an unknown line join."),
            };
        throw Svga.Refuse("An SVGA shape's line join is neither a number nor a name.");
    }

    private static float OptionalNumber(JsonElement parent, string name, float fallback) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind is not JsonValueKind.Null
            ? Number(value, name)
            : fallback;

    private static float RequiredNumber(JsonElement parent, string name, string what) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind is not JsonValueKind.Null
            ? Number(value, what)
            : throw Svga.Refuse($"The SVGA movie.spec is missing {what}.");

    private static string OptionalString(JsonElement parent, string name, string fallback)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null)
            return fallback;
        if (value.ValueKind != JsonValueKind.String)
            throw Svga.Refuse($"The SVGA movie.spec field '{name}' is not a string.");
        return value.GetString() ?? fallback;
    }

    private static int OptionalInt(JsonElement parent, string name, int fallback)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null)
            return fallback;
        var number = Number(value, name);
        if (number != MathF.Floor(number) || number < int.MinValue || number > int.MaxValue)
            throw Svga.Refuse($"The SVGA movie.spec field '{name}' is not a whole number.");
        return (int)number;
    }

    private static float Number(JsonElement value, string what)
    {
        double number;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetDouble(out number))
                throw Svga.Refuse($"The SVGA movie.spec field '{what}' is not a number.");
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            if (!double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                throw Svga.Refuse($"The SVGA movie.spec field '{what}' is not a number.");
        }
        else
        {
            throw Svga.Refuse($"The SVGA movie.spec field '{what}' is not a number.");
        }
        if (!double.IsFinite(number) || Math.Abs(number) > float.MaxValue)
            throw Svga.Refuse($"The SVGA movie.spec field '{what}' is not a finite number.");
        return (float)number;
    }
}
