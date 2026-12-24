// Excalidraw drawings (.excalidraw): the JSON scene as the web app saves it, read by Filee itself and drawn as SVG
// (then PDF, PNG and every other picture through the vector engine). Elements are checked before anything is drawn:
// file size, element and point counts, coordinates, sizes and embedded image budgets. Elements the first version can't
// draw are left out with a notice, not silently reported as converted.

using System.Text;
using System.Text.Json;
using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Excalidraw;

/// <summary>The element kinds this reader draws.</summary>
internal enum ExcalidrawElementKind
{
    Rectangle,
    Ellipse,
    Diamond,
    Line,
    Arrow,
    Text,
    Freedraw,
    Image,
    StickyNote,
}

/// <summary>A point in the element's local coordinates (or a saved path's bounding box).</summary>
internal sealed record ExcalidrawPoint(double X, double Y);

/// <summary>An ellipse wedge: <see cref="Start"/> and <see cref="Sweep"/> are canvas angles in radians.</summary>
internal sealed record ExcalidrawArc(double Start, double Sweep);

/// <summary>A picture's crop in the image's natural pixels.</summary>
internal sealed record ExcalidrawCrop(double X, double Y, double Width, double Height, double NaturalWidth, double NaturalHeight);

/// <summary>An embedded file from the scene's <c>files</c> object.</summary>
internal sealed record ExcalidrawFile(string MimeType, string DataUrl);

/// <summary>A frame: a container that clips its children (arrows and arrow labels keep their path out).</summary>
internal sealed record ExcalidrawFrame(string Id, double X, double Y, double Width, double Height, double Angle, double Opacity);

/// <summary>A drawable Excalidraw element, as saved in the file (z-order is the array order).</summary>
internal sealed record ExcalidrawElement(
    string Id, ExcalidrawElementKind Kind, double X, double Y, double Width, double Height, double Angle,
    string StrokeColor, string BackgroundColor, string StrokeStyle, double StrokeWidth, double Opacity, bool Rounded,
    string Text = "", double FontSize = 20, string FontFamily = "5", string TextAlign = "left", string VerticalAlign = "top",
    double LineHeight = 1.25, IReadOnlyList<ExcalidrawPoint>? Points = null, bool Polygon = false,
    string? StartArrowhead = null, string? EndArrowhead = null, string? FileId = null, double ScaleX = 1, double ScaleY = 1,
    ExcalidrawCrop? Crop = null, ExcalidrawArc? Arc = null, string? FrameId = null, string? ContainerId = null,
    bool ConstantWidth = false);

/// <summary>A parsed Excalidraw scene: its background, drawable elements in z-order, embedded files and skipped elements.</summary>
internal sealed record ExcalidrawScene(
    string Background, IReadOnlyList<ExcalidrawElement> Elements, IReadOnlyDictionary<string, ExcalidrawFile> Files,
    int SkippedElements, IReadOnlyDictionary<string, ExcalidrawFrame> Frames)
{
    /// <summary>Largest file read: an Excalidraw scene with embedded pictures is a few MB (same limit as JSON Canvas).</summary>
    public const long MaxFileBytes = 32L * 1024 * 1024;

    /// <summary>Most elements read (same limit as JSON Canvas cards).</summary>
    public const int MaxElements = 10_000;

    /// <summary>Largest coordinate (and element side) read, in canvas pixels (same as JSON Canvas).</summary>
    public const double MaxCoordinate = 1_000_000;

    /// <summary>Largest element side read, in canvas pixels (same as JSON Canvas).</summary>
    public const double MaxElementSide = 100_000;

    /// <summary>Largest scene extent drawn, in canvas pixels a side (same as JSON Canvas and draw.io).</summary>
    public const double MaxExtent = 200_000;

    /// <summary>Longest text of one element; more is refused rather than silently cut.</summary>
    public const int MaxTextLength = 100_000;

    /// <summary>Most points all elements' paths may hold together.</summary>
    public const int MaxPoints = 1_000_000;

    /// <summary>Largest embedded image edge read, in pixels (matching the vector renderer's raster bounds).</summary>
    public const double MaxImageSide = 16_384;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        MaxDepth = 64,
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads the Excalidraw file at <paramref name="path"/>.</summary>
    /// <exception cref="ConversionRefusedException">The file is too large or isn't an Excalidraw scene.</exception>
    /// <exception cref="InvalidDataException">The file is a damaged Excalidraw scene.</exception>
    public static ExcalidrawScene Read(string path, CancellationToken ct = default)
    {
        var length = new FileInfo(path).Length;
        if (length > MaxFileBytes)
            throw new ConversionRefusedException("error.excalidraw_too_large", "32 MB");
        return Parse(File.ReadAllBytes(path), ct);
    }

    /// <summary>Reads an Excalidraw scene from its UTF-8 JSON bytes (with or without a byte order mark).</summary>
    public static ExcalidrawScene Parse(byte[] data, CancellationToken ct = default)
    {
        if (data.LongLength > MaxFileBytes)
            throw new ConversionRefusedException("error.excalidraw_too_large", "32 MB");
        var json = data.AsMemory();
        if (json.Span.StartsWith("\xEF\xBB\xBF"u8))
            json = json[3..];

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            if (LooksLikeExcalidraw(json.Span))
                throw new InvalidDataException("The Excalidraw file is damaged or cut short: " + ex.Message, ex);
            throw new ConversionRefusedException("error.excalidraw_not_excalidraw");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
                || !string.Equals(type.GetString(), "excalidraw", StringComparison.Ordinal)
                || !root.TryGetProperty("elements", out var elements) || elements.ValueKind != JsonValueKind.Array)
                throw new ConversionRefusedException("error.excalidraw_not_excalidraw");

            if (root.TryGetProperty("version", out var version) && version.ValueKind != JsonValueKind.Null)
            {
                if (version.ValueKind != JsonValueKind.Number || !version.TryGetDouble(out var number) || !double.IsFinite(number))
                    throw Damaged("the format version isn't a number");
                if (number > 2)
                    throw new ConversionRefusedException("error.excalidraw_unsupported_version", number.ToString("0.###"));
                if (number < 1)
                    throw Damaged("the format version is invalid");
            }

            var readElements = ReadElements(root, elements, ct, out var skipped, out var frames);
            var files = ReadFiles(root, ct);
            var background = ReadBackground(root);
            return new ExcalidrawScene(background, readElements, files, skipped, frames);
        }
    }

    private static bool LooksLikeExcalidraw(ReadOnlySpan<byte> json)
    {
        json = json.TrimStart(" \t\r\n"u8);
        if (json.IsEmpty || json[0] != (byte)'{')
            return false;
        var head = Encoding.UTF8.GetString(json[..Math.Min(json.Length, 256)]).TrimStart('{', ' ', '\t', '\r', '\n');
        return head.StartsWith("\"type\"", StringComparison.Ordinal)
            || head.StartsWith("\"version\"", StringComparison.Ordinal)
            || head.StartsWith("\"source\"", StringComparison.Ordinal)
            || head.StartsWith("\"elements\"", StringComparison.Ordinal)
            || head.StartsWith("\"appState\"", StringComparison.Ordinal)
            || head.StartsWith("\"files\"", StringComparison.Ordinal);
    }

    private static List<ExcalidrawElement> ReadElements(JsonElement root, JsonElement array, CancellationToken ct, out int skipped,
        out Dictionary<string, ExcalidrawFrame> frames)
    {
        skipped = 0;
        frames = new Dictionary<string, ExcalidrawFrame>(StringComparer.Ordinal);
        var count = array.GetArrayLength();
        if (count > MaxElements)
            throw new ConversionRefusedException("error.excalidraw_too_large", $"{count:N0} elements, at most {MaxElements:N0}");

        var elements = new List<ExcalidrawElement>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var pointCount = 0;
        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            index++;
            if (element.ValueKind != JsonValueKind.Object)
                throw Damaged($"element {index} is not an object");
            var type = RequiredString(element, "type", "element", index);
            if (element.TryGetProperty("isDeleted", out var deleted) && deleted.ValueKind == JsonValueKind.True)
                continue;

            if (type == "selection")
                continue;
            if (type is "frame" or "magicframe")
            {
                var frameKey = RequiredString(element, "id", "element", index);
                if (frameKey.Length is 0 or > 1024)
                    throw Damaged($"element {index} has an invalid id");
                if (!ids.Add(frameKey))
                    throw Damaged($"element {index} has the same id as an earlier element ({Shorten(frameKey)})");
                var frameX = Coordinate(element, "x", type, index, frameKey);
                var frameY = Coordinate(element, "y", type, index, frameKey);
                var frameWidth = Size(element, "width", type, index, frameKey);
                var frameHeight = Size(element, "height", type, index, frameKey);
                var frameAngle = OptionalNumber(element, "angle", type, index, frameKey, 0);
                if (Math.Abs(frameAngle) > MaxCoordinate)
                    throw TooLarge($"{type} {Shorten(frameKey)} has an angle out of range");
                var frameOpacity = Math.Clamp(OptionalNumber(element, "opacity", type, index, frameKey, 100), 0, 100);
                frames[frameKey] = new ExcalidrawFrame(frameKey, frameX, frameY, frameWidth, frameHeight, frameAngle, frameOpacity);
                continue;
            }

            ExcalidrawElementKind? kind = type switch
            {
                "rectangle" => ExcalidrawElementKind.Rectangle,
                "ellipse" => ExcalidrawElementKind.Ellipse,
                "diamond" => ExcalidrawElementKind.Diamond,
                "line" => ExcalidrawElementKind.Line,
                "arrow" => ExcalidrawElementKind.Arrow,
                "text" => ExcalidrawElementKind.Text,
                "freedraw" => ExcalidrawElementKind.Freedraw,
                "image" => ExcalidrawElementKind.Image,
                "stickynote" or "stickyNote" => ExcalidrawElementKind.StickyNote,
                _ => null,
            };
            if (kind is null)
            {
                skipped++;
                continue;
            }

            var id = RequiredString(element, "id", "element", index);
            if (id.Length is 0 or > 1024)
                throw Damaged($"element {index} has an invalid id");
            if (!ids.Add(id))
                throw Damaged($"element {index} has the same id as an earlier element ({Shorten(id)})");

            var x = Coordinate(element, "x", type, index, id);
            var y = Coordinate(element, "y", type, index, id);
            var angle = OptionalNumber(element, "angle", type, index, id, 0);
            if (Math.Abs(angle) > MaxCoordinate)
                throw TooLarge($"{type} {Shorten(id)} has an angle out of range");

            var isLinear = kind is ExcalidrawElementKind.Line or ExcalidrawElementKind.Arrow or ExcalidrawElementKind.Freedraw;
            double width = 0, height = 0;
            if (isLinear)
            {
                // Linear elements compute their box from their points; saved width and height are optional.
                if (element.TryGetProperty("width", out _))
                    width = Size(element, "width", type, index, id);
                if (element.TryGetProperty("height", out _))
                    height = Size(element, "height", type, index, id);
            }
            else
            {
                width = Size(element, "width", type, index, id);
                height = Size(element, "height", type, index, id);
            }

            var stroke = ColorValue(element, "strokeColor", "#1e1e1e");
            var background = ColorValue(element, "backgroundColor", "transparent");
            var strokeStyle = StrokeStyleValue(element);
            var strokeWidth = OptionalNumber(element, "strokeWidth", type, index, id, 2);
            if (strokeWidth < 0)
                throw Damaged($"{type} {Shorten(id)} has a negative stroke width");
            if (strokeWidth > 1_000)
                throw TooLarge($"{type} {Shorten(id)} has a stroke too wide");
            var opacity = OptionalNumber(element, "opacity", type, index, id, 100);
            opacity = Math.Clamp(opacity, 0, 100);
            var rounded = element.TryGetProperty("roundness", out var roundness) && roundness.ValueKind == JsonValueKind.Object;

            IReadOnlyList<ExcalidrawPoint>? points = null;
            var polygon = false;
            string? startArrowhead = null;
            string? endArrowhead = null;
            var constantWidth = false;
            if (isLinear)
            {
                points = ReadPoints(element, type, index, id, ref pointCount, ct);
                polygon = element.TryGetProperty("polygon", out var p) && p.ValueKind == JsonValueKind.True;
                startArrowhead = Arrowhead(element, "startArrowhead");
                endArrowhead = Arrowhead(element, "endArrowhead");
                constantWidth = type == "freedraw"
                    && element.TryGetProperty("strokeOptions", out var strokeOptions) && strokeOptions.ValueKind == JsonValueKind.Object
                    && OptionalString(strokeOptions, "variability") == "constant";
            }

            var frameId = OptionalString(element, "frameId");
            if (frameId is { Length: 0 or > 1024 })
                frameId = null;
            var kindElement = kind.Value switch
            {
                ExcalidrawElementKind.Text => ReadText(element, id, x, y, width, height, angle, stroke, background, strokeStyle,
                    strokeWidth, opacity, rounded, type, index),
                ExcalidrawElementKind.Image => ReadImage(element, id, x, y, width, height, angle, stroke, background, strokeStyle,
                    strokeWidth, opacity, rounded, type, index),
                ExcalidrawElementKind.Ellipse => new ExcalidrawElement(id, kind.Value, x, y, width, height, angle, stroke, background,
                    strokeStyle, strokeWidth, opacity, rounded, Arc: ReadArc(element)),
                _ => new ExcalidrawElement(id, kind.Value, x, y, width, height, angle, stroke, background, strokeStyle, strokeWidth,
                    opacity, rounded, Points: points, Polygon: polygon, StartArrowhead: startArrowhead, EndArrowhead: endArrowhead,
                    ConstantWidth: constantWidth),
            };
            elements.Add(kindElement with { FrameId = frameId });
        }
        return elements;
    }

    private static ExcalidrawElement ReadText(JsonElement element, string id, double x, double y, double width, double height,
        double angle, string stroke, string background, string strokeStyle, double strokeWidth, double opacity, bool rounded,
        string type, int index)
    {
        var text = RequiredString(element, "text", type, index);
        if (text.Length > MaxTextLength)
            throw TooLarge($"text {Shorten(id)} is longer than {MaxTextLength:N0} characters");
        var fontSize = OptionalNumber(element, "fontSize", type, index, id, 20);
        if (fontSize <= 0)
            throw Damaged($"text {Shorten(id)} has no font size");
        if (fontSize > MaxElementSide)
            throw TooLarge($"text {Shorten(id)} has a font too large");
        var lineHeight = OptionalNumber(element, "lineHeight", type, index, id, 1.25);
        if (lineHeight <= 0 || lineHeight > 100)
            throw Damaged($"text {Shorten(id)} has an invalid line height");
        var family = element.TryGetProperty("fontFamily", out var familyValue)
            ? familyValue.ValueKind switch
            {
                JsonValueKind.Number when familyValue.TryGetDouble(out var number) && double.IsFinite(number)
                    => number.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                JsonValueKind.String when familyValue.GetString() is { Length: > 0 and <= 128 } custom => custom,
                _ => "5",
            }
            : "5";
        var containerId = OptionalString(element, "containerId");
        if (containerId is { Length: 0 or > 1024 })
            containerId = null;
        return new ExcalidrawElement(id, ExcalidrawElementKind.Text, x, y, width, height, angle, stroke, background, strokeStyle,
            strokeWidth, opacity, rounded, Text: text, FontSize: fontSize, FontFamily: family,
            TextAlign: TextAlignValue(element), VerticalAlign: VerticalAlignValue(element), LineHeight: lineHeight,
            ContainerId: containerId);
    }

    private static ExcalidrawElement ReadImage(JsonElement element, string id, double x, double y, double width, double height,
        double angle, string stroke, string background, string strokeStyle, double strokeWidth, double opacity, bool rounded,
        string type, int index)
    {
        string? fileId = null;
        if (element.TryGetProperty("fileId", out var fileValue))
        {
            if (fileValue.ValueKind == JsonValueKind.String)
                fileId = fileValue.GetString() is { Length: > 0 } file ? file : null;
            else if (fileValue.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                throw Damaged($"image {Shorten(id)} has an invalid file id");
        }
        double scaleX = 1, scaleY = 1;
        if (element.TryGetProperty("scale", out var scale) && scale.ValueKind != JsonValueKind.Null)
        {
            if (scale.ValueKind != JsonValueKind.Array || scale.GetArrayLength() != 2
                || !scale[0].TryGetDouble(out scaleX) || !scale[1].TryGetDouble(out scaleY)
                || !double.IsFinite(scaleX) || !double.IsFinite(scaleY))
                throw Damaged($"image {Shorten(id)} has an invalid scale");
            if (Math.Abs(scaleX) > 1_000 || Math.Abs(scaleY) > 1_000)
                throw TooLarge($"image {Shorten(id)} has a scale out of range");
        }
        ExcalidrawCrop? crop = null;
        if (element.TryGetProperty("crop", out var cropValue) && cropValue.ValueKind != JsonValueKind.Null)
        {
            if (cropValue.ValueKind != JsonValueKind.Object)
                throw Damaged($"image {Shorten(id)} has an invalid crop");
            var cropX = RequiredNumber(cropValue, "x", "image", index);
            var cropY = RequiredNumber(cropValue, "y", "image", index);
            var cropWidth = RequiredNumber(cropValue, "width", "image", index);
            var cropHeight = RequiredNumber(cropValue, "height", "image", index);
            var naturalWidth = RequiredNumber(cropValue, "naturalWidth", "image", index);
            var naturalHeight = RequiredNumber(cropValue, "naturalHeight", "image", index);
            if (cropWidth <= 0 || cropHeight <= 0 || naturalWidth <= 0 || naturalHeight <= 0
                || !double.IsFinite(cropX + cropY + cropWidth + cropHeight + naturalWidth + naturalHeight))
                throw Damaged($"image {Shorten(id)} has an invalid crop");
            if (Math.Abs(cropX) > MaxCoordinate || Math.Abs(cropY) > MaxCoordinate
                || cropWidth > MaxCoordinate || cropHeight > MaxCoordinate || naturalWidth > MaxCoordinate || naturalHeight > MaxCoordinate)
                throw TooLarge($"image {Shorten(id)} has a crop out of range");
            crop = new ExcalidrawCrop(cropX, cropY, cropWidth, cropHeight, naturalWidth, naturalHeight);
        }
        return new ExcalidrawElement(id, ExcalidrawElementKind.Image, x, y, width, height, angle, stroke, background, strokeStyle,
            strokeWidth, opacity, rounded, FileId: fileId, ScaleX: scaleX, ScaleY: scaleY, Crop: crop);
    }

    private static ExcalidrawArc? ReadArc(JsonElement element)
    {
        if (!element.TryGetProperty("arc", out var arc) || arc.ValueKind != JsonValueKind.Object)
            return null;
        if (!arc.TryGetProperty("start", out var start) || !start.TryGetDouble(out var startValue) || !double.IsFinite(startValue)
            || !arc.TryGetProperty("sweep", out var sweep) || !sweep.TryGetDouble(out var sweepValue) || !double.IsFinite(sweepValue))
            return null;
        return new ExcalidrawArc(startValue, sweepValue);
    }

    private static List<ExcalidrawPoint> ReadPoints(JsonElement element, string type, int index, string id, ref int pointCount,
        CancellationToken ct)
    {
        if (!element.TryGetProperty("points", out var array) || array.ValueKind != JsonValueKind.Array)
            throw Damaged($"{type} {Shorten(id)} has no points");
        var count = array.GetArrayLength();
        if (count == 0 || count == 1 && type != "freedraw")
            throw Damaged($"{type} {Shorten(id)} has too few points");
        pointCount += count;
        if (pointCount > MaxPoints)
            throw TooLarge($"{pointCount:N0} path points, at most {MaxPoints:N0}");
        var points = new List<ExcalidrawPoint>(count);
        var i = 0;
        foreach (var point in array.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            i++;
            if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() != 2
                || point[0].ValueKind != JsonValueKind.Number || point[1].ValueKind != JsonValueKind.Number
                || !point[0].TryGetDouble(out var px) || !point[1].TryGetDouble(out var py)
                || !double.IsFinite(px) || !double.IsFinite(py))
                throw Damaged($"{type} {Shorten(id)} has an invalid point {i}");
            if (Math.Abs(px) > MaxCoordinate || Math.Abs(py) > MaxCoordinate)
                throw TooLarge($"{type} {Shorten(id)} has a point out of range");
            points.Add(new ExcalidrawPoint(px, py));
        }
        return points;
    }

    private static Dictionary<string, ExcalidrawFile> ReadFiles(JsonElement root, CancellationToken ct)
    {
        var files = new Dictionary<string, ExcalidrawFile>(StringComparer.Ordinal);
        if (!root.TryGetProperty("files", out var filesValue) || filesValue.ValueKind == JsonValueKind.Null)
            return files;
        if (filesValue.ValueKind != JsonValueKind.Object)
            throw Damaged("the files field is not an object");
        var count = 0;
        foreach (var file in filesValue.EnumerateObject())
        {
            ct.ThrowIfCancellationRequested();
            if (++count > MaxElements)
                throw TooLarge($"more than {MaxElements:N0} embedded files");
            if (file.Value.ValueKind != JsonValueKind.Object)
                continue;
            var mime = OptionalString(file.Value, "mimeType") ?? "";
            var data = OptionalString(file.Value, "dataURL") ?? "";
            if (mime.Length > 128 || data.Length > MaxFileBytes * 2)
                throw TooLarge($"embedded file {Shorten(file.Name)} is too large");
            files[file.Name] = new ExcalidrawFile(mime, data);
        }
        return files;
    }

    private static string ReadBackground(JsonElement root)
    {
        if (root.TryGetProperty("appState", out var state) && state.ValueKind == JsonValueKind.Object
            && OptionalString(state, "viewBackgroundColor") is { Length: > 0 and <= 64 } color)
            return color;
        return "#ffffff";
    }

    private static string ColorValue(JsonElement element, string name, string fallback) =>
        OptionalString(element, name) is { Length: > 0 and <= 64 } value ? value : fallback;

    private static string StrokeStyleValue(JsonElement element) => OptionalString(element, "strokeStyle")?.ToLowerInvariant() switch
    {
        "dashed" => "dashed",
        "dotted" => "dotted",
        _ => "solid",
    };

    private static string TextAlignValue(JsonElement element) => OptionalString(element, "textAlign")?.ToLowerInvariant() switch
    {
        "center" or "middle" => "center",
        "right" => "right",
        _ => "left",
    };

    private static string VerticalAlignValue(JsonElement element) => OptionalString(element, "verticalAlign")?.ToLowerInvariant() switch
    {
        "middle" => "middle",
        "bottom" => "bottom",
        _ => "top",
    };

    private static string? Arrowhead(JsonElement element, string name)
    {
        var value = OptionalString(element, name);
        return value is { Length: > 0 and <= 64 } && !value.Equals("none", StringComparison.OrdinalIgnoreCase) ? value : null;
    }

    private static double Coordinate(JsonElement element, string name, string type, int index, string id)
    {
        var value = RequiredNumber(element, name, type, index);
        if (Math.Abs(value) > MaxCoordinate)
            throw TooLarge($"{type} {Shorten(id)} has a coordinate out of range");
        return value;
    }

    private static double Size(JsonElement element, string name, string type, int index, string id)
    {
        var value = RequiredNumber(element, name, type, index);
        if (value < 0)
            throw Damaged($"{type} {Shorten(id)} has a negative {name}");
        if (value > MaxElementSide)
            throw TooLarge($"{type} {Shorten(id)} is larger than {MaxElementSide:N0} px");
        return value;
    }

    private static double RequiredNumber(JsonElement element, string name, string type, int index)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
            throw Damaged($"{type} {index} has no {name}");
        if (!value.TryGetDouble(out var number) || !double.IsFinite(number))
            throw TooLarge($"{type} {index} {name} is out of range");
        return number;
    }

    private static double OptionalNumber(JsonElement element, string name, string type, int index, string id, double fallback)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return fallback;
        if (value.ValueKind != JsonValueKind.Number)
            throw Damaged($"{type} {Shorten(id)} has a non-numeric {name}");
        if (!value.TryGetDouble(out var number) || !double.IsFinite(number))
            throw TooLarge($"{type} {Shorten(id)} {name} is out of range");
        return number;
    }

    private static string RequiredString(JsonElement element, string name, string kind, int index)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw Damaged($"{kind} {index} has no {name}");
        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Shorten(string value) => value.Length <= 32 ? value : value[..32] + "…";

    private static InvalidDataException Damaged(string message) => new("The Excalidraw file is damaged: " + message);

    private static ConversionRefusedException TooLarge(string message) =>
        new("error.excalidraw_too_large", message);
}
