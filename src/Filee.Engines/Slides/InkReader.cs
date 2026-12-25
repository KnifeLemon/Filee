// Ink drawn on a slide (p:contentPart), kept as InkML 1.0 (W3C, 2011): traces of pen points with a brush each. The
// strokes become outlines: a round pen of even width a line, any other (pressure, a flat or wide tip) the area it
// passes over.
//
// Read: traceFormat with the channels X, Y and F (their range, unit and resolution; other channels are passed over),
// intermittent channels, contexts, brushes and their inheritance through groups, explicit values, first and second
// differences and the wildcards of a trace, brush width, height, colour, transparency, tip (ellipse, rectangle),
// rasterOp maskPen (a highlighter), fitToCurve and ignorePressure. Not read: canvas transforms, timestamps, trace views,
// tilt and rotation of the pen; a drop tip is an ellipse.
//
// Two things the standard leaves to the application, chosen here: pressure makes a stroke from half to one and a half
// times its brush's width, and lengths without a unit are in the unit of the points, which without one is 1/1000 cm.
//
// Ink is untrusted: points, traces, group depth and chains of references are bounded, and what is past them isn't read
// (IsWhole says so, and such a deck is named).

using System.Globalization;
using System.Xml.Linq;
using SkiaSharp;

namespace Filee.Engines.Slides;

/// <summary>How a stroke looks.</summary>
/// <param name="Width">The pen tip's width in points.</param>
/// <param name="IsFlat">A rectangular tip; else an ellipse.</param>
/// <param name="IsMarker">A highlighter: its colour is multiplied with what is under it.</param>
internal sealed record InkBrush(SKColor Color, float Width, float Height, bool IsFlat, bool IsMarker, bool IsCurved, bool IsEven);

/// <summary>A stroke: its points (in points of 1/72 inch, from the ink's own origin) and the pen's pressure at each (0–1), or null.</summary>
internal sealed record InkStroke(SKPoint[] Points, float[]? Pressure, InkBrush Brush);

/// <summary>The strokes of an ink part.</summary>
/// <param name="IsWhole">Every trace was read; false for damaged ink and for more than the limits allow.</param>
internal sealed record Ink(IReadOnlyList<InkStroke> Strokes, bool IsWhole)
{
    /// <summary>Whether a highlighter is among its brushes.</summary>
    public bool HasMarker { get; } = Strokes.Any(s => s.Brush.IsMarker);
}

internal sealed class InkReader
{
    /// <summary>Points of an ink part read: forty minutes of steady writing.</summary>
    public const int MaxPoints = 500_000;

    public const int MaxStrokes = 50_000;

    /// <summary>Groups in groups, and references from one context or brush to the next.</summary>
    private const int MaxDepth = 32;

    /// <summary>Elements looked at in one context, ink source, format or brush, which many traces may share.</summary>
    private const int MaxChildren = 128;

    /// <summary>Points of a brush: PowerPoint's own pens go to a sixth of it.</summary>
    private const float MaxTip = 720;

    private const float MinTip = 0.1f;

    /// <summary>1.5 pt, when a brush has no width.</summary>
    private const float DefaultTip = 1.5f;

    private const float PointsPerCentimetre = 72 / 2.54f;

    private static readonly XNamespace Xml = XNamespace.Xml;

    private readonly XNamespace _ink;
    private readonly Dictionary<string, XElement> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<XElement, Format> _formats = [];
    private readonly Dictionary<(XElement, float), InkBrush> _brushes = [];
    private readonly List<InkStroke> _strokes = [];
    private readonly CancellationToken _cancellationToken;
    private int _points;
    private bool _isWhole = true;

    private InkReader(XElement root, CancellationToken cancellationToken)
    {
        _ink = root.Name.Namespace;
        _cancellationToken = cancellationToken;
        foreach (var element in root.Descendants())
        {
            if ((string?)element.Attribute(Xml + "id") is { Length: > 0 } id)
                _byId.TryAdd(id, element);
        }
    }

    /// <summary>The strokes under <paramref name="root"/>; null when it isn't InkML or has no stroke that can be drawn.</summary>
    public static Ink? Read(XElement? root, CancellationToken cancellationToken = default)
    {
        if (root?.Name.LocalName != "ink")
            return null;
        var reader = new InkReader(root, cancellationToken);
        reader.Traces(root, null, null, 0);
        return reader._strokes.Count == 0 ? null : new Ink(reader._strokes, reader._isWhole);
    }

    // ───────────────────────── Traces ─────────────────────────

    /// <param name="context">The context the traces here have unless they name one of their own.</param>
    private void Traces(XElement owner, XElement? context, XElement? brush, int depth)
    {
        if (depth > MaxDepth)
        {
            _isWhole = false;
            return;
        }
        foreach (var element in owner.Elements())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (element.Name.Namespace != _ink)
                continue;
            switch (element.Name.LocalName)
            {
                // Outside the definitions both set what the traces after them have.
                case "context" when depth == 0:
                    (context, brush) = (element, null);
                    break;
                case "brush" when depth == 0:
                    brush = element;
                    break;
                case "traceGroup":
                    Traces(element, Reference(element, "contextRef") ?? context, Brush(element, brush), depth + 1);
                    break;
                case "trace":
                    if (_strokes.Count >= MaxStrokes || _points >= MaxPoints)
                    {
                        _isWhole = false;
                        return;
                    }
                    if ((string?)element.Attribute("type") != "penUp")
                        Trace(element, Reference(element, "contextRef") ?? context, Brush(element, brush));
                    break;
            }
        }
    }

    /// <summary>The brush an element names, or its context does; else the one it inherits.</summary>
    private XElement? Brush(XElement element, XElement? inherited) =>
        Reference(element, "brushRef") ?? (Reference(element, "contextRef") is { } context ? InContext(context, "brush") ?? inherited : inherited);

    private XElement? Reference(XElement? element, string attribute) =>
        (string?)element?.Attribute(attribute) is ['#', .. var id] ? _byId.GetValueOrDefault(id) : null;

    private XElement? Child(XElement? element, string name) => element?.Elements().Take(MaxChildren).FirstOrDefault(e => e.Name == _ink + name);

    /// <summary>A context's own <paramref name="kind"/> (brush or traceFormat), the one it refers to, its ink source's, or that of the context it is based on.</summary>
    private XElement? InContext(XElement? context, string kind)
    {
        for (var i = 0; i < MaxDepth && context is not null; i++)
        {
            var found = Child(context, kind) ?? Reference(context, kind + "Ref");
            if (found is null && kind == "traceFormat")
                found = Child(Child(context, "inkSource") ?? Reference(context, "inkSourceRef"), kind);
            if (found is not null)
                return found;
            context = Reference(context, "contextRef");
        }
        return null;
    }

    private void Trace(XElement trace, XElement? context, XElement? brushElement)
    {
        var format = FormatOf(context);
        if (format.X < 0 || format.Y < 0)
        {
            _isWhole = false;
            return;
        }
        var brush = BrushOf(brushElement ?? InContext(context, "brush"), format.Scale);
        var points = new List<SKPoint>();
        var pressure = format.Force >= 0 && !brush.IsEven ? new List<float>() : null;
        var states = new Channel[format.Count];
        var text = trace.Value.AsSpan();
        var at = 0;
        while (Blank(text, ref at))
        {
            if (_points >= MaxPoints || !Point(text, ref at, states, format.Regular))
            {
                _isWhole = false;
                break;
            }
            _points++;
            var point = new SKPoint((float)(states[format.X].Value * format.ScaleX), (float)(states[format.Y].Value * format.ScaleY));
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || Math.Abs(point.X) > 1e6f || Math.Abs(point.Y) > 1e6f)
            {
                _isWhole = false;
                break;
            }
            points.Add(point);
            pressure?.Add((float)Math.Clamp((states[format.Force].Value - format.ForceFrom) / format.ForceRange, 0, 1));
        }
        if (points.Count > 0)
            _strokes.Add(new InkStroke([.. points], pressure is null || pressure.TrueForAll(p => p == pressure[0]) && pressure[0] is 0 or 1 ? null : [.. pressure], brush));
    }

    /// <summary>A channel's value so far: how it is written, and the first and second differences that go on.</summary>
    private struct Channel
    {
        public double Value, Velocity, Acceleration;
        public byte Order;
    }

    /// <summary>Skips white space; false at the end.</summary>
    private static bool Blank(ReadOnlySpan<char> text, ref int at)
    {
        while (at < text.Length && text[at] is ' ' or '\t' or '\r' or '\n')
            at++;
        return at < text.Length;
    }

    /// <summary>Reads a point and the comma after it into <paramref name="states"/>; false when it isn't one.</summary>
    /// <param name="regular">The channels every point has; those after them may be left out.</param>
    private static bool Point(ReadOnlySpan<char> text, ref int at, Channel[] states, int regular)
    {
        var read = 0;
        while (Blank(text, ref at))
        {
            if (text[at] == ',')
            {
                at++;
                break;
            }
            if (read == states.Length)
                return false;
            if (!Value(text, ref at, ref states[read++]))
                return false;
        }
        return read >= regular;
    }

    private static bool Value(ReadOnlySpan<char> text, ref int at, ref Channel state)
    {
        switch (text[at])
        {
            case 'T' or 'F':
                state = new Channel { Value = text[at++] == 'T' ? 1 : 0 };
                return true;
            case '?':
                at++;
                return true;
            case '*':
                at++;
                if (state.Order == 2)
                    state.Velocity += state.Acceleration;
                if (state.Order > 0)
                    state.Value += state.Velocity;
                return true;
        }
        var order = text[at] switch { '!' => 0, '\'' => 1, '"' => 2, _ => -1 };
        if (order >= 0)
        {
            state.Order = (byte)order;
            at++;
            if (!Blank(text, ref at))
                return false;
        }
        var negative = text[at] == '-';
        if (negative)
        {
            at++;
            if (!Blank(text, ref at))
                return false;
        }
        if (Number(text, ref at) is not { } number)
            return false;
        if (negative)
            number = -number;
        switch (state.Order)
        {
            case 0:
                state.Value = number;
                state.Velocity = 0;
                break;
            case 1:
                state.Velocity = number;
                state.Value += number;
                break;
            default:
                state.Acceleration = number;
                state.Velocity += number;
                state.Value += state.Velocity;
                break;
        }
        return true;
    }

    /// <summary>The longest number at <paramref name="at"/>: "0.923.45" is 0.923, then .45.</summary>
    private static double? Number(ReadOnlySpan<char> text, ref int at)
    {
        var start = at;
        if (text[at] == '#')
        {
            at++;
            while (at < text.Length && char.IsAsciiHexDigit(text[at]))
                at++;
            return long.TryParse(text[(start + 1)..at], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : null;
        }
        static void Digits(ReadOnlySpan<char> text, ref int at)
        {
            while (at < text.Length && char.IsAsciiDigit(text[at]))
                at++;
        }
        Digits(text, ref at);
        if (at < text.Length && text[at] == '.')
        {
            at++;
            Digits(text, ref at);
        }
        if (at < text.Length && text[at] is 'e' or 'E')
        {
            var exponent = at + 1;
            if (exponent < text.Length && text[exponent] is '+' or '-')
                exponent++;
            if (exponent < text.Length && char.IsAsciiDigit(text[exponent]))
            {
                at = exponent;
                Digits(text, ref at);
            }
        }
        return double.TryParse(text[start..at], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    // ───────────────────────── Formats ─────────────────────────

    /// <summary>What the values of a point are.</summary>
    /// <param name="Count">All channels; the first <paramref name="Regular"/> of them are in every point.</param>
    /// <param name="X">The place of X among the channels; −1 for none.</param>
    /// <param name="ScaleX">Points (1/72 inch) per unit of X.</param>
    private sealed record Format(int Count, int Regular, int X, int Y, int Force, double ScaleX, double ScaleY, double ForceFrom, double ForceRange)
    {
        public float Scale => (float)Math.Abs(ScaleX);
    }

    private const double DefaultScale = PointsPerCentimetre / 1000;

    private static readonly Format Plain = new(2, 2, 0, 1, -1, DefaultScale, DefaultScale, 0, 1);

    private Format FormatOf(XElement? context)
    {
        if (InContext(context, "traceFormat") is not { } element)
            return Plain;
        if (_formats.TryGetValue(element, out var known))
            return known;
        var regular = element.Elements().Take(MaxChildren).Where(e => e.Name == _ink + "channel").Take(65).ToList();
        var channels = regular.Concat(Child(element, "intermittentChannels")?.Elements(_ink + "channel") ?? []).Take(65).ToList();
        if (channels.Count is 0 or > 64)
            return _formats[element] = channels.Count == 0 ? Plain : Plain with { X = -1 };
        // A resolution is in the ink source beside the format.
        var resolutions = Child(element.Parent, "channelProperties")?.Elements().Take(MaxChildren)
            .Where(p => p.Name == _ink + "channelProperty" && (string?)p.Attribute("name") == "resolution").ToList() ?? [];
        int Place(string name) => channels.FindIndex(c => (string?)c.Attribute("name") == name);
        double Scale(int channel, string name)
        {
            if (channel < 0)
                return DefaultScale;
            var resolution = resolutions.FirstOrDefault(p => (string?)p.Attribute("channel") == name);
            double? scale = Decimal(resolution?.Attribute("value")) is > 0 and var value && (string?)resolution?.Attribute("units") is ['1', '/', .. var per] ? Unit(per) / value
                : Unit((string?)channels[channel].Attribute("units"));
            var used = scale is > 1e-9 and < 1e6 ? scale.Value : DefaultScale;
            return (string?)channels[channel].Attribute("orientation") == "-ve" ? -used : used;
        }
        var (x, y, force) = (Place("X"), Place("Y"), Place("F"));
        var from = force < 0 ? 0 : Decimal(channels[force].Attribute("min")) ?? 0;
        // Without a range of its own the pressure is 0 to 1.
        var to = force < 0 ? 1 : Decimal(channels[force].Attribute("max")) ?? 1;
        return _formats[element] = new Format(channels.Count, regular.Count, x, y, to > from ? force : -1, Scale(x, "X"), Scale(y, "Y"), from, Math.Max(to - from, 1e-9));
    }

    private static double? Decimal(XAttribute? attribute) =>
        attribute is not null && double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    /// <summary>Points of 1/72 inch in a length unit; null for none or another kind of unit.</summary>
    private static double? Unit(string? name) => name switch
    {
        "m" => PointsPerCentimetre * 100,
        "cm" => PointsPerCentimetre,
        "mm" => PointsPerCentimetre / 10,
        "in" => 72,
        "pt" => 1,
        "pc" => 12,
        _ => null,
    };

    // ───────────────────────── Brushes ─────────────────────────

    /// <param name="unit">Points (1/72 inch) in a length without a unit.</param>
    private InkBrush BrushOf(XElement? element, float unit)
    {
        if (element is null)
            return new InkBrush(SKColors.Black, DefaultTip, DefaultTip, false, false, false, false);
        if (_brushes.TryGetValue((element, unit), out var known))
            return known;
        // A brush's own properties go before those of the brush it is based on.
        var properties = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var brush = element;
        for (var i = 0; i < MaxDepth && brush is not null; i++, brush = Reference(brush, "brushRef"))
        {
            foreach (var property in brush.Elements().Take(MaxChildren).Where(e => e.Name == _ink + "brushProperty"))
            {
                if ((string?)property.Attribute("name") is { } name)
                    properties.TryAdd(name, property);
            }
        }
        string? Text(string name) => (string?)properties.GetValueOrDefault(name)?.Attribute("value");
        float? Length(string name) => properties.GetValueOrDefault(name) is { } property && Decimal(property.Attribute("value")) is > 0 and var value
            ? (float)Math.Clamp(value * (Unit((string?)property.Attribute("units")) ?? unit), MinTip, MaxTip) : null;
        bool Flag(string name) => Text(name) is "1" or "true";
        var color = Text("color") is ['#', .. { Length: 6 } hex] && uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? new SKColor(0xFF000000 | rgb) : SKColors.Black;
        var clear = Math.Clamp(Decimal(properties.GetValueOrDefault("transparency")?.Attribute("value")) ?? 0, 0, 255);
        var width = Length("width") ?? DefaultTip;
        return _brushes[(element, unit)] = new InkBrush(color.WithAlpha((byte)(255 - clear)), width, Length("height") ?? width,
            Text("tip") == "rectangle", Text("rasterOp") == "maskPen", Flag("fitToCurve"), Flag("ignorePressure"));
    }
}
