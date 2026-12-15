// Style parser for draw.io (mxGraph) cells (#1220).
//
// Parses the semicolon-separated "shape;key=value;key=value;" style strings used on vertices and edges, normalizes
// colours and embedded data: image URIs, and maps draw.io shape names and arrow names to the renderer's enums.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Vector.DrawIo;

/// <summary>Supported draw.io vertex shape kinds.</summary>
internal enum DrawIoShape
{
    Rectangle,
    Ellipse,
    Rhombus,
    Triangle,
    Hexagon,
    Cylinder,
    Parallelogram,
    Process,
    Document,
    Cloud,
    Actor,
    Note,
    Swimlane,
    Text,
    Image,
    Group,
}

/// <summary>Supported draw.io edge arrow styles.</summary>
internal enum DrawIoArrow
{
    None,
    Classic,
    Block,
    Open,
}

/// <summary>Horizontal text alignment inside a cell.</summary>
internal enum DrawIoAlign
{
    Left,
    Center,
    Right,
}

/// <summary>Vertical text alignment inside a cell.</summary>
internal enum DrawIoVerticalAlign
{
    Top,
    Middle,
    Bottom,
}

/// <summary>Parsed style properties of a draw.io cell.</summary>
internal sealed class DrawIoStyle
{
    /// <summary>Maximum allowed embedded data URI length (8 MB).</summary>
    public const int MaxImageDataUriLength = 8 * 1024 * 1024;

    /// <summary>Maximum allowed font family name length.</summary>
    private const int MaxFontFamilyLength = 128;

    public DrawIoShape Shape { get; init; } = DrawIoShape.Rectangle;
    public bool IsEdgeLabel { get; init; }
    public bool Rounded { get; init; }
    public double? ArcSize { get; init; }
    public bool AbsoluteArcSize { get; init; }
    public double? Size { get; init; }
    public double StartSize { get; init; } = 23;
    public string Direction { get; init; } = "east";

    public string? FillColor { get; init; }
    public string? StrokeColor { get; init; }
    public string? LabelBackgroundColor { get; init; }
    public double StrokeWidth { get; init; } = 1;
    public bool Dashed { get; init; }
    public double[]? DashPattern { get; init; }
    public double Opacity { get; init; } = 1;
    public double FillOpacity { get; init; } = 1;
    public double StrokeOpacity { get; init; } = 1;

    public string FontColor { get; init; } = "#000000";
    public double FontSize { get; init; } = 12;
    public string? FontFamily { get; init; }
    public int FontStyle { get; init; }
    public DrawIoAlign Align { get; init; } = DrawIoAlign.Center;
    public DrawIoVerticalAlign VerticalAlign { get; init; } = DrawIoVerticalAlign.Middle;
    public bool Wrap { get; init; }
    public bool Html { get; init; }
    public double Rotation { get; init; }

    public bool IsOrthogonal { get; init; }
    public DrawIoArrow StartArrow { get; init; } = DrawIoArrow.None;
    public DrawIoArrow EndArrow { get; init; } = DrawIoArrow.Classic;
    public double? ExitX { get; init; }
    public double? ExitY { get; init; }
    public double? EntryX { get; init; }
    public double? EntryY { get; init; }

    public string? ImageDataUri { get; init; }

    public bool Bold => (FontStyle & 1) != 0;
    public bool Italic => (FontStyle & 2) != 0;
    public bool Underline => (FontStyle & 4) != 0;

    /// <summary>Parses a draw.io cell style string into normalized visual properties.</summary>
    public static DrawIoStyle Parse(string? raw, bool isEdge)
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? leadingShape = null;

        if (!string.IsNullOrWhiteSpace(raw))
            ParseTokens(raw, props, ref leadingShape);

        var isEdgeLabel = string.Equals(leadingShape, "edgeLabel", StringComparison.OrdinalIgnoreCase)
            || props.ContainsKey("edgeLabel");

        var explicitShape = props.TryGetValue("shape", out var shapeProp) ? shapeProp : null;
        var shape = ResolveShape(explicitShape, leadingShape, isEdgeLabel);

        // Text, group, edgeLabel and image cells have no border or background unless explicitly set.
        var borderlessByDefault = shape is DrawIoShape.Text or DrawIoShape.Group or DrawIoShape.Image || isEdgeLabel;
        var defaultFill = isEdge || borderlessByDefault ? null : "#ffffff";
        var defaultStroke = borderlessByDefault && !isEdge ? null : "#000000";

        var fillColor = ResolveColor(props, "fillColor", defaultFill, "#ffffff");
        var strokeColor = ResolveColor(props, "strokeColor", defaultStroke, "#000000");
        var fontColor = ResolveColor(props, "fontColor", "#000000", "#000000") ?? "#000000";
        var labelBg = ResolveColor(props, "labelBackgroundColor", isEdge || isEdgeLabel ? "#ffffff" : null, "#ffffff");

        var strokeWidth = ParseClampedDouble(props, "strokeWidth", 1, 0, 100);
        var dashed = IsTrue(props, "dashed");
        var dashPattern = ParseDashPattern(props);
        var opacity = ParseClampedDouble(props, "opacity", 100, 0, 100) / 100.0;
        var fillOpacity = ParseClampedDouble(props, "fillOpacity", 100, 0, 100) / 100.0;
        var strokeOpacity = ParseClampedDouble(props, "strokeOpacity", 100, 0, 100) / 100.0;

        var fontSize = ParseClampedDouble(props, "fontSize", 12, 1, 500);
        var fontStyle = ParseInt(props, "fontStyle", 0);
        var fontFamily = SanitizeFontFamily(props.GetValueOrDefault("fontFamily"));

        var align = props.GetValueOrDefault("align")?.ToLowerInvariant() switch
        {
            "left" => DrawIoAlign.Left,
            "right" => DrawIoAlign.Right,
            _ => DrawIoAlign.Center,
        };
        var verticalAlign = props.GetValueOrDefault("verticalAlign")?.ToLowerInvariant() switch
        {
            "top" => DrawIoVerticalAlign.Top,
            "bottom" => DrawIoVerticalAlign.Bottom,
            _ => DrawIoVerticalAlign.Middle,
        };

        var wrap = string.Equals(props.GetValueOrDefault("whiteSpace"), "wrap", StringComparison.OrdinalIgnoreCase);
        var html = IsTrue(props, "html");
        var rounded = IsTrue(props, "rounded");
        var absoluteArcSize = IsTrue(props, "absoluteArcSize");
        var arcSize = ParseOptionalDouble(props, "arcSize", 0, 500);
        var size = ParseOptionalDouble(props, "size", 0, 10000);
        var startSize = ParseClampedDouble(props, "startSize", 23, 0, 500);
        var rotation = NormalizeAngle(ParseClampedDouble(props, "rotation", 0, -36000, 36000));
        var direction = props.GetValueOrDefault("direction")?.ToLowerInvariant() switch
        {
            "north" or "south" or "west" or "east" => props["direction"].ToLowerInvariant(),
            _ => "east",
        };

        var edgeStyle = props.GetValueOrDefault("edgeStyle");
        var isOrthogonal = edgeStyle is not null && (
            edgeStyle.Equals("orthogonalEdgeStyle", StringComparison.OrdinalIgnoreCase)
            || edgeStyle.Equals("elbowEdgeStyle", StringComparison.OrdinalIgnoreCase)
            || edgeStyle.Equals("entityRelationEdgeStyle", StringComparison.OrdinalIgnoreCase)
            || edgeStyle.Equals("segmentEdgeStyle", StringComparison.OrdinalIgnoreCase));

        var startArrow = ResolveArrow(props.GetValueOrDefault("startArrow"), DrawIoArrow.None);
        var endArrow = ResolveArrow(props.GetValueOrDefault("endArrow"), DrawIoArrow.Classic);

        var exitX = ParseOptionalDouble(props, "exitX", 0, 1);
        var exitY = ParseOptionalDouble(props, "exitY", 0, 1);
        var entryX = ParseOptionalDouble(props, "entryX", 0, 1);
        var entryY = ParseOptionalDouble(props, "entryY", 0, 1);

        var imageDataUri = shape == DrawIoShape.Image
            ? SanitizeImageDataUri(props.GetValueOrDefault("image"))
            : null;

        return new DrawIoStyle
        {
            Shape = shape,
            IsEdgeLabel = isEdgeLabel,
            Rounded = rounded,
            ArcSize = arcSize,
            AbsoluteArcSize = absoluteArcSize,
            Size = size,
            StartSize = startSize,
            Direction = direction,
            FillColor = fillColor,
            StrokeColor = strokeColor,
            LabelBackgroundColor = labelBg,
            StrokeWidth = strokeWidth,
            Dashed = dashed,
            DashPattern = dashPattern,
            Opacity = opacity,
            FillOpacity = fillOpacity,
            StrokeOpacity = strokeOpacity,
            FontColor = fontColor,
            FontSize = fontSize,
            FontFamily = fontFamily,
            FontStyle = fontStyle,
            Align = align,
            VerticalAlign = verticalAlign,
            Wrap = wrap,
            Html = html,
            Rotation = rotation,
            IsOrthogonal = isOrthogonal,
            StartArrow = startArrow,
            EndArrow = endArrow,
            ExitX = exitX,
            ExitY = exitY,
            EntryX = entryX,
            EntryY = entryY,
            ImageDataUri = imageDataUri,
        };
    }

    /// <summary>
    /// Normalizes a CSS/hex colour string for safe SVG emission, or returns <c>null</c> for <c>none</c>/<c>transparent</c>
    /// or unrecognized syntax.
    /// </summary>
    public static string? NormalizeColor(string? value, string? defaultForKeyword = null)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            return null;
        if (trimmed.Equals("default", StringComparison.OrdinalIgnoreCase))
            return defaultForKeyword;

        // light-dark(light, dark): the light one, as the diagram is drawn on white.
        const string lightDark = "light-dark(";
        if (trimmed.StartsWith(lightDark, StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith(')'))
            return NormalizeColor(FirstArgument(trimmed[lightDark.Length..^1]), defaultForKeyword);

        if (trimmed[0] == '#')
        {
            var hex = trimmed[1..];
            if (hex.Length is 3 or 4 or 6 or 8 && IsAllHex(hex))
                return "#" + hex.ToLowerInvariant();
            return null;
        }

        // rgb(r, g, b) / rgba(r, g, b, a) with digits, spaces, dots, commas and percent signs only.
        if ((trimmed.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase))
            && trimmed.EndsWith(')')
            && trimmed.Length <= 48)
        {
            var inner = trimmed[(trimmed.IndexOf('(') + 1)..^1];
            foreach (var c in inner)
            {
                if (!char.IsAsciiDigit(c) && c is not (' ' or ',' or '.' or '%'))
                    return null;
            }
            return trimmed.ToLowerInvariant();
        }

        // Named CSS colour: ASCII letters only (e.g. "black", "white", "lightblue").
        if (trimmed.Length <= 32 && IsAllAsciiLetters(trimmed))
            return trimmed.ToLowerInvariant();

        return null;
    }

    /// <summary>
    /// The text before the first comma that isn't inside brackets (<c>rgb(1, 2, 3), #000</c>). Empty for another
    /// light-dark, which CSS doesn't nest and a hostile file could nest without end.
    /// </summary>
    private static string FirstArgument(string arguments)
    {
        var depth = 0;
        var end = arguments.Length;
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] == '(')
                depth++;
            else if (arguments[i] == ')')
                depth--;
            else if (arguments[i] == ',' && depth == 0)
            {
                end = i;
                break;
            }
        }
        var first = arguments[..end].Trim();
        return first.StartsWith("light-dark", StringComparison.OrdinalIgnoreCase) ? "" : first;
    }

    /// <summary>Splits a style string into tokens while keeping embedded <c>data:image/...;base64,...</c> URIs intact.</summary>
    private static void ParseTokens(string raw, Dictionary<string, string> props, ref string? leadingShape)
    {
        var parts = raw.Split(';');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i].Trim();
            if (part.Length == 0)
                continue;

            var eq = part.IndexOf('=');
            if (eq < 0)
            {
                leadingShape ??= part;
                continue;
            }

            var key = part[..eq].Trim();
            var value = part[(eq + 1)..].Trim();
            if (key.Length == 0)
                continue;

            // Rejoin "image=data:image/png;base64,AAAA..." which got split at the semicolon before "base64,".
            if (key.Equals("image", StringComparison.OrdinalIgnoreCase)
                && value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                && !value.Contains(',')
                && i + 1 < parts.Length
                && parts[i + 1].TrimStart().StartsWith("base64,", StringComparison.OrdinalIgnoreCase))
            {
                value = value + ";" + parts[++i].Trim();
            }

            props[key] = value;
        }
    }

    private static DrawIoShape ResolveShape(string? explicitShape, string? leadingShape, bool isEdgeLabel)
    {
        if (isEdgeLabel)
            return DrawIoShape.Text;

        if (!string.IsNullOrEmpty(explicitShape) && TryMapShape(explicitShape, out var mapped))
            return mapped;

        if (!string.IsNullOrEmpty(leadingShape) && TryMapShape(leadingShape, out var leadingMapped))
            return leadingMapped;

        return DrawIoShape.Rectangle;
    }

    private static bool TryMapShape(string name, out DrawIoShape shape)
    {
        var normalized = name.Trim();
        // Strip common mxgraph prefixes like "mxgraph.flowchart.document" when matching known shapes.
        var lastDot = normalized.LastIndexOf('.');
        var shortName = lastDot >= 0 ? normalized[(lastDot + 1)..] : normalized;

        switch (normalized.ToLowerInvariant())
        {
            case "rectangle" or "rect" or "box" or "square" or "callout":
                shape = DrawIoShape.Rectangle;
                return true;
            case "ellipse" or "circle" or "doubleellipse":
                shape = DrawIoShape.Ellipse;
                return true;
            case "rhombus" or "diamond":
                shape = DrawIoShape.Rhombus;
                return true;
            case "triangle":
                shape = DrawIoShape.Triangle;
                return true;
            case "hexagon":
                shape = DrawIoShape.Hexagon;
                return true;
            case "cylinder" or "cylinder3" or "datastore":
                shape = DrawIoShape.Cylinder;
                return true;
            case "parallelogram":
                shape = DrawIoShape.Parallelogram;
                return true;
            case "process":
                shape = DrawIoShape.Process;
                return true;
            case "document":
                shape = DrawIoShape.Document;
                return true;
            case "cloud":
                shape = DrawIoShape.Cloud;
                return true;
            case "actor" or "umlactor":
                shape = DrawIoShape.Actor;
                return true;
            case "note" or "card":
                shape = DrawIoShape.Note;
                return true;
            case "swimlane" or "table":
                shape = DrawIoShape.Swimlane;
                return true;
            case "text":
                shape = DrawIoShape.Text;
                return true;
            case "image":
                shape = DrawIoShape.Image;
                return true;
            case "group":
                shape = DrawIoShape.Group;
                return true;
        }

        if (lastDot >= 0)
            return TryMapShape(shortName, out shape);

        shape = DrawIoShape.Rectangle;
        return false;
    }

    private static DrawIoArrow ResolveArrow(string? raw, DrawIoArrow fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        return raw.Trim().ToLowerInvariant() switch
        {
            "none" => DrawIoArrow.None,
            "classic" or "classicthin" => DrawIoArrow.Classic,
            "block" or "blockthin" => DrawIoArrow.Block,
            "open" or "openthin" or "openasync" or "async" => DrawIoArrow.Open,
            _ => DrawIoArrow.Classic,
        };
    }

    private static string? ResolveColor(Dictionary<string, string> props, string key, string? defaultColor, string keywordDefault)
    {
        if (!props.TryGetValue(key, out var raw))
            return defaultColor;
        var trimmed = raw.Trim();
        if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            return null;
        return NormalizeColor(trimmed, keywordDefault) ?? defaultColor;
    }

    private static bool IsTrue(Dictionary<string, string> props, string key) =>
        props.TryGetValue(key, out var v)
        && (v.Equals("1", StringComparison.Ordinal) || v.Equals("true", StringComparison.OrdinalIgnoreCase));

    private static double ParseClampedDouble(Dictionary<string, string> props, string key, double fallback, double min, double max)
    {
        if (!props.TryGetValue(key, out var raw))
            return fallback;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || !double.IsFinite(val))
            return fallback;
        return Math.Clamp(val, min, max);
    }

    private static double? ParseOptionalDouble(Dictionary<string, string> props, string key, double min, double max)
    {
        if (!props.TryGetValue(key, out var raw))
            return null;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || !double.IsFinite(val))
            return null;
        return Math.Clamp(val, min, max);
    }

    private static int ParseInt(Dictionary<string, string> props, string key, int fallback)
    {
        if (!props.TryGetValue(key, out var raw))
            return fallback;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) ? val : fallback;
    }

    private static double[]? ParseDashPattern(Dictionary<string, string> props)
    {
        if (!props.TryGetValue("dashPattern", out var raw) || string.IsNullOrWhiteSpace(raw))
            return null;
        var tokens = raw.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is 0 or > 16)
            return null;
        var values = new double[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            if (!double.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                || !double.IsFinite(v) || v <= 0 || v > 1000)
                return null;
            values[i] = v;
        }
        return values;
    }

    private static double NormalizeAngle(double degrees)
    {
        var a = degrees % 360.0;
        if (a < 0)
            a += 360.0;
        return Math.Abs(a) < 1e-6 || Math.Abs(a - 360.0) < 1e-6 ? 0 : a;
    }

    /// <summary>Keeps safe characters in a font family name and bounds its length.</summary>
    private static string? SanitizeFontFamily(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var sb = new StringBuilder(Math.Min(raw.Length, MaxFontFamilyLength));
        foreach (var ch in raw.Trim())
        {
            if (sb.Length >= MaxFontFamilyLength)
                break;
            if (char.IsLetterOrDigit(ch) || ch is ' ' or '-' or '_')
                sb.Append(ch);
        }
        var cleaned = sb.ToString().Trim();
        return cleaned.Length > 0 ? cleaned : null;
    }

    /// <summary>
    /// Accepts only embedded <c>data:image/…</c> URIs (external HTTP/file/relative URLs are dropped). Normalizes draw.io's
    /// shorthand <c>data:image/png,&lt;base64&gt;</c> into standard <c>data:image/png;base64,&lt;base64&gt;</c>.
    /// </summary>
    internal static string? SanitizeImageDataUri(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxImageDataUriLength)
            return null;

        var trimmed = raw.Trim();
        if (!trimmed.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            return null;

        var comma = trimmed.IndexOf(',');
        if (comma < 0 || comma + 1 >= trimmed.Length)
            return null;

        var header = trimmed[5..comma].Trim(); // after "data:"
        var payload = trimmed[(comma + 1)..];

        var semi = header.IndexOf(';');
        var mime = (semi >= 0 ? header[..semi] : header).Trim().ToLowerInvariant();
        var encoding = semi >= 0 ? header[(semi + 1)..].Trim().ToLowerInvariant() : string.Empty;

        if (mime is not ("image/png" or "image/jpeg" or "image/jpg" or "image/gif" or "image/webp" or "image/bmp" or "image/svg+xml"))
            return null;

        if (encoding.Length > 0 && encoding != "base64")
            return null;

        // Validate base64 payload (draw.io omits ";base64" in style strings because ";" separates style properties).
        var cleanBase64 = new StringBuilder(payload.Length);
        foreach (var c in payload)
        {
            if (char.IsWhiteSpace(c))
                continue;
            if (char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')
                cleanBase64.Append(c);
            else
                return null;
        }

        if (cleanBase64.Length == 0 || cleanBase64.Length % 4 == 1)
            return null;

        var canonicalMime = mime == "image/jpg" ? "image/jpeg" : mime;
        return $"data:{canonicalMime};base64,{cleanBase64}";
    }

    private static bool IsAllHex(string s)
    {
        foreach (var c in s)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }
        return true;
    }

    private static bool IsAllAsciiLetters(string s)
    {
        foreach (var c in s)
        {
            if (!char.IsAsciiLetter(c))
                return false;
        }
        return true;
    }
}
