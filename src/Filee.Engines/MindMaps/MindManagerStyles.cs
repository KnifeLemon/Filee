// How a MindManager map (.mmap Document.xml, ap:StyleGroup) says its topics look: a topic's own elements (ap:Color,
// ap:Text's ap:Font, ap:SubTopicShape / ap:LabelFloatingTopicShape / ap:CalloutFloatingTopicShape, ap:TopicLayout,
// ap:SubTopicsShape), then the named style it uses (ap:NamedDefaultsId → ap:TopicNamedDefaultsGroup), then the defaults
// of its place in the map: the central topic, main topics and subtopics by level, floating topics, callouts, sticky notes
// and org charts each have a group, its elements the same ones named "Default...". An attribute missing in one place is
// taken from the next. Relationships and boundaries work the same way.
//
// Lengths in the file are millimetres, fonts and lines points, colours "aarrggbb". Not read: gradients, shadows, 3D
// looks, background pictures and conditional formatting rules (MindManager also writes their result into the topic).

using System.Globalization;
using System.Xml.Linq;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.MindMaps;

/// <summary>The place of a topic in a MindManager map, which decides its default look.</summary>
internal enum MindManagerPlace
{
    Central,

    /// <summary>A main topic (level 0) or a subtopic under it.</summary>
    Sub,

    /// <summary>A floating topic.</summary>
    Floating,
    FloatingSub,

    Callout,
    CalloutSub,
}

/// <summary>Resolves the looks of a MindManager map's topics, relationships and boundaries.</summary>
internal sealed class MindManagerStyles
{
    public const float PointsPerMm = 72 / 25.4f;

    private const string Urn = "urn:mindjet:";

    /// <summary>The narrowest width topic text wraps at.</summary>
    private const float MinTextWidth = 20 * PointsPerMm;

    /// <summary>The elements of a defaults group (or of a topic) by name, without "Default".</summary>
    private sealed record Parts(int Level, Dictionary<string, XElement> Elements)
    {
        public string? Get(string element, string attribute) => (string?)Elements.GetValueOrDefault(element)?.Attribute(attribute);

        public string? Font(string attribute) =>
            (string?)Elements.GetValueOrDefault("Text")?.Elements().FirstOrDefault(e => e.Name.LocalName == "Font")?.Attribute(attribute);
    }

    private readonly Dictionary<string, List<Parts>> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Parts> _named = new(StringComparer.Ordinal);
    private readonly float? _mainLine;
    private readonly bool _allLines;

    public MindManagerStyles(XElement? styleGroup)
    {
        foreach (var group in styleGroup?.Elements() ?? [])
        {
            var name = group.Name.LocalName;
            if (name == "Structure")
            {
                if (Number((string?)group.Attribute("MainTopicLineWidth")) is > 0 and var width)
                    _mainLine = Math.Min(width * PointsPerMm, 4);
                _allLines = Flag((string?)group.Attribute("UseLineWidthForAllTopics")) == true;
            }
            else if (name == "BackgroundFill")
            {
                if (Color((string?)group.Attribute("FillColor")) is { Alpha: > 0 } color)
                    Background = color;
            }
            else if (name.EndsWith("NamedDefaultsGroup", StringComparison.Ordinal))
            {
                if (((string?)group.Attribute("DefaultsId") ?? (string?)group.Elements().FirstOrDefault(e => e.Name.LocalName == "Id")?.Attribute("Guid")) is { } id)
                    _named.TryAdd(id, Read(group));
            }
            else if (name.EndsWith("DefaultsGroup", StringComparison.Ordinal))
            {
                if (!_groups.TryGetValue(name, out var levels))
                    _groups[name] = levels = [];
                levels.Add(Read(group));
            }
        }
        foreach (var levels in _groups.Values)
            levels.Sort((a, b) => a.Level.CompareTo(b.Level));
    }

    /// <summary>The map's background colour.</summary>
    public SKColor? Background { get; }

    /// <summary>How the subtopics of a topic go: their direction and the lines to them.</summary>
    /// <param name="Side">-1 all on the left, 1 all on the right, 0 the drawing's choice.</param>
    public readonly record struct Growth(bool Down, int Side, BranchLine Line);

    /// <summary>The look of <paramref name="topic"/> in <paramref name="place"/>.</summary>
    /// <param name="level">Levels below the central, floating or callout topic it hangs from: 0 for a main topic.</param>
    /// <param name="chart">It is a topic of an org chart.</param>
    /// <param name="line">The line from its parent (<see cref="Growth.Line"/> of the parent).</param>
    public MindStyle Topic(XElement topic, MindManagerPlace place, int level, bool chart, BranchLine line)
    {
        var sources = Sources(topic, place, level, chart);
        string? Get(string element, string attribute) => sources.Select(s => s.Get(element, attribute)).FirstOrDefault(v => v is not null);
        string? Font(string attribute) => sources.Select(s => s.Font(attribute)).FirstOrDefault(v => v is not null);

        var shapeElement = place switch
        {
            MindManagerPlace.Floating => "LabelFloatingTopicShape",
            MindManagerPlace.Callout => "CalloutFloatingTopicShape",
            _ => "SubTopicShape",
        };
        var shapeName = Name(Get(shapeElement, shapeElement));
        var shape = Shape(shapeName);
        var lineColor = Color(Get("Color", "LineColor"));
        // A topic without a shape shows neither fill nor border; a highlight is a fill alone.
        var fill = shapeName == "None" ? SKColors.Transparent : Color(Get("Color", "FillColor"));

        float Margin(string side) => Millimetres(Get(shapeElement, side + "Margin")) ?? 0;
        var padding = Millimetres(Get("TopicLayout", "Padding")) ?? 0;
        var width = Millimetres(Get("TopicLayout", "Width"));
        var control = Name(Get("TopicLayout", "TopicWidthControl"));
        SKSize? size = Flag(Get("TopicLayout", "IsUsingFixedSize")) == true
                       && Millimetres(Get("TopicLayout", "FixedWidth")) is > 1 and var fixedWidth && Millimetres(Get("TopicLayout", "FixedHeight")) is > 1 and var fixedHeight
            ? new SKSize(fixedWidth, fixedHeight)
            : null;

        return new MindStyle
        {
            Fill = fill,
            TextColor = Color(Font("Color")),
            BorderColor = lineColor,
            BorderWidth = 1,
            Shape = shape,
            FontSize = Number(Font("Size")) is >= 1 and <= 400 and var points ? points : null,
            Bold = Flag(Font("Bold")) ?? false,
            Italic = Flag(Font("Italic")),
            Underlined = Flag(Font("Underline")) is true ? true : null,
            Strike = Flag(Font("Strikethrough")) is true ? true : null,
            Font = MindStyle.FontName(Font("Name") ?? ""),
            LineColor = lineColor,
            LineWidth = place == MindManagerPlace.Sub && level == 0 || _allLines ? _mainLine : 1,
            Line = line,
            Box = new MindBox(
                control == "NoWrap" ? null : Math.Max(MinTextWidth, width ?? 61 * PointsPerMm),
                control == "FixedWidth",
                new SKRect(Margin("Left") + padding, Margin("Top") + padding, Margin("Right") + padding, Margin("Bottom") + padding),
                Millimetres(Get("TopicLayout", "MinimumHeight")) ?? 0,
                size,
                Name(Get("Text", "TextAlignment")) switch { "Left" => HAlign.Left, "Right" => HAlign.Right, _ => HAlign.Center },
                Name(Get("TopicLayout", "TopicTextAndImagePosition")) switch
                {
                    "TextLeftImageRight" => PicturePlace.Right,
                    "TextTopImageBottom" => PicturePlace.Below,
                    "TextBottomImageTop" => PicturePlace.Above,
                    _ => PicturePlace.Left,
                }),
        };
    }

    /// <summary>How the subtopics of <paramref name="topic"/> go (same arguments as <see cref="Topic"/>).</summary>
    public Growth Subtopics(XElement topic, MindManagerPlace place, int level, bool chart)
    {
        var sources = Sources(topic, place, level, chart);
        string? Get(string attribute) => Name(sources.Select(s => s.Get("SubTopicsShape", attribute)).FirstOrDefault(v => v is not null));
        return new Growth(Get("SubTopicsGrowth") == "Vertical",
            Get("SubTopicsGrowthDirection") switch { "Left" => -1, "Right" => 1, _ => 0 },
            Get("SubTopicsConnectionStyle") switch
            {
                "None" => BranchLine.None,
                "Straight" or "Angle" => BranchLine.Straight,
                "Elbow" or "RoundedElbow" or "ShearedElbow" => BranchLine.Elbow,
                "Arc" or "Curve" => BranchLine.Curve,
                _ => BranchLine.Default,
            });
    }

    /// <summary>The line of relationship <paramref name="relationship"/>, with its arrowheads, and how it runs.</summary>
    public (MindStyle Style, MindRouteShape Shape) Relationship(XElement relationship)
    {
        var sources = Sources(relationship, "RelationshipDefaultsGroup");
        string? Get(string element, string attribute) => sources.Select(s => s.Get(element, attribute)).FirstOrDefault(v => v is not null);
        var defaults = _groups.GetValueOrDefault("RelationshipDefaultsGroup")?.FirstOrDefault();

        LineEndKind? Arrow(int end)
        {
            var group = relationship.Elements().Where(e => e.Name.LocalName == "ConnectionGroup")
                .FirstOrDefault(e => (string?)e.Attribute("Index") == end.ToString(CultureInfo.InvariantCulture));
            var own = (string?)group?.Elements().FirstOrDefault(e => e.Name.LocalName == "ConnectionStyle")?.Attribute("ConnectionShape");
            return Name(own ?? defaults?.Get("ConnectionStyle" + end, "ConnectionShape")) switch
            {
                "NoArrow" => LineEndKind.None,
                "OpenArrow" => LineEndKind.Arrow,
                "StealthArrow" => LineEndKind.Stealth,
                "DiamondArrow" => LineEndKind.Diamond,
                "OvalArrow" => LineEndKind.Oval,
                "Arrow" => LineEndKind.Triangle,
                _ => end == 0 ? LineEndKind.None : LineEndKind.Triangle,
            };
        }

        return (new MindStyle
        {
            LineColor = Color(Get("Color", "LineColor")),
            LineWidth = Number(Get("LineStyle", "LineWidth")),
            Dashed = Name(Get("LineStyle", "LineDashStyle")) is { } dash && dash != "Solid",
            ArrowStart = Arrow(0),
            ArrowEnd = Arrow(1),
        }, Name(Get("RelationshipLineShape", "LineShape")) switch
        {
            "Straight" => MindRouteShape.Straight,
            "RightAngle" => MindRouteShape.RightAngle,
            "Angled" => MindRouteShape.Angled,
            _ => MindRouteShape.Curve,
        });
    }

    /// <summary>The look of a boundary; <c>Brace</c>: a summary's brace rather than a frame.</summary>
    public (MindStyle Style, bool Brace) Boundary(XElement boundary)
    {
        var sources = Sources(boundary, "BoundaryDefaultsGroup");
        string? Get(string element, string attribute) => sources.Select(s => s.Get(element, attribute)).FirstOrDefault(v => v is not null);
        return (new MindStyle
        {
            LineColor = Color(Get("Color", "LineColor")),
            Fill = Color(Get("Color", "FillColor")) ?? SKColors.Transparent,
            LineWidth = Number(Get("LineStyle", "LineWidth")),
            Dashed = Name(Get("LineStyle", "LineDashStyle")) is { } dash && dash != "Solid",
        }, Name(Get("BoundaryShape", "BoundaryShape"))?.StartsWith("Summary", StringComparison.Ordinal) == true);
    }

    /// <summary>The look of a shape behind the topics.</summary>
    public MindStyle Backdrop(XElement backdrop)
    {
        var sources = Sources(backdrop, "BackgroundObjectDefaultsGroup");
        string? Get(string element, string attribute) => sources.Select(s => s.Get(element, attribute)).FirstOrDefault(v => v is not null);
        string? Font(string attribute) => sources.Select(s => s.Font(attribute)).FirstOrDefault(v => v is not null);
        return new MindStyle
        {
            LineColor = Color(Get("Color", "LineColor")),
            Fill = Color(Get("Color", "FillColor")) ?? SKColors.Transparent,
            LineWidth = Number(Get("LineStyle", "LineWidth")),
            Dashed = Name(Get("LineStyle", "LineDashStyle")) is { } dash && dash != "Solid",
            TextColor = Color(Font("Color")),
            FontSize = Number(Font("Size")) is >= 1 and <= 400 and var points ? points : null,
            Bold = Flag(Font("Bold")),
            Italic = Flag(Font("Italic")),
            Font = MindStyle.FontName(Font("Name") ?? ""),
        };
    }

    // ───────────────────────── Where a value comes from ─────────────────────────

    private List<Parts> Sources(XElement topic, MindManagerPlace place, int level, bool chart)
    {
        var own = Read(topic);
        var sources = new List<Parts>(4) { own };
        Named(topic, sources);
        if (place == MindManagerPlace.Floating && Name(own.Get("LabelFloatingTopicShape", "LabelFloatingTopicType")) == "StickyNote")
            Add("LabelStickyNoteTopicDefaultsGroup", 0);
        switch (place)
        {
            case MindManagerPlace.Central:
                Add("RootTopicDefaultsGroup", 0);
                break;
            case MindManagerPlace.Floating:
                if (!Add("LabelTopicDefaultsGroup", 0))
                    Add("RootSubTopicDefaultsGroup", 0);
                break;
            case MindManagerPlace.Callout:
                Add("CalloutTopicDefaultsGroup", 0);
                break;
            default:
                if (chart && (level == 0 ? Add("OrgChartTopicDefaultsGroup", 0) : Add("OrgChartSubTopicDefaultsGroup", level - 1)))
                    break;
                if (place == MindManagerPlace.FloatingSub && Add("LabelSubTopicDefaultsGroup", level))
                    break;
                if (place == MindManagerPlace.CalloutSub && Add("CalloutSubTopicDefaultsGroup", level))
                    break;
                Add("RootSubTopicDefaultsGroup", place == MindManagerPlace.Sub ? level : level + 1);
                break;
        }
        return sources;

        bool Add(string group, int at)
        {
            // Levels past the last one given look like it.
            if (_groups.GetValueOrDefault(group) is not { Count: > 0 } levels)
                return false;
            sources.Add(levels.LastOrDefault(l => l.Level <= at) ?? levels[0]);
            return true;
        }
    }

    private List<Parts> Sources(XElement element, string group)
    {
        var sources = new List<Parts>(3) { Read(element) };
        Named(element, sources);
        if (_groups.GetValueOrDefault(group) is { Count: > 0 } levels)
            sources.Add(levels[0]);
        return sources;
    }

    private void Named(XElement element, List<Parts> sources)
    {
        if ((string?)element.Elements().FirstOrDefault(e => e.Name.LocalName == "NamedDefaultsId")?.Attribute("Guid") is { } id && _named.GetValueOrDefault(id) is { } named)
            sources.Add(named);
    }

    private static Parts Read(XElement group)
    {
        var elements = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in group.Elements())
        {
            var name = element.Name.LocalName;
            if (name.StartsWith("Default", StringComparison.Ordinal))
                name = name["Default".Length..];
            // A relationship's defaults have a connection style for each end.
            if (name == "ConnectionStyle")
                name += (string?)element.Attribute("Index");
            elements.TryAdd(name, element);
        }
        return new Parts((int)Math.Clamp(Number((string?)group.Attribute("Level")) ?? 0, 0, 1000), elements);
    }

    // ───────────────────────── Values ─────────────────────────

    /// <summary>The name in a "urn:mindjet:Name" value.</summary>
    public static string? Name(string? value) =>
        value is null ? null : value.StartsWith(Urn, StringComparison.Ordinal) ? value[Urn.Length..] : value;

    /// <summary>A finite number, or null.</summary>
    public static float? Number(string? text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && float.IsFinite(number) ? number : null;

    /// <summary>A length in points from one in millimetres (0 to 5 metres), or null.</summary>
    public static float? Millimetres(string? text) => Number(text) is { } number ? Math.Clamp(number, 0, 5000) * PointsPerMm : null;

    /// <summary>An offset in points from millimetres (50 metres either way at most), or null.</summary>
    public static float? Offset(string? text) => Number(text) is { } number ? Math.Clamp(number, -50_000, 50_000) * PointsPerMm : null;

    public static bool? Flag(string? text) => text?.Trim() switch { "true" or "1" => true, "false" or "0" => false, _ => null };

    /// <summary>A colour written "aarrggbb", or null.</summary>
    public static SKColor? Color(string? text)
    {
        text = text?.Trim();
        return text is { Length: 8 } && uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number)
            ? new SKColor((byte)(number >> 16), (byte)(number >> 8), (byte)number, (byte)(number >> 24))
            : null;
    }

    private static TopicShape Shape(string? name) => name switch
    {
        null => TopicShape.Default,
        "Rectangle" or "RectangleBalloon" => TopicShape.Rect,
        "RoundedRectangle" or "RoundedRectangleBalloon" => TopicShape.RoundedRect,
        "Oval" or "OvalBalloon" or "ThoughtBubble" => TopicShape.Ellipse,
        "Circle" => TopicShape.Circle,
        "Diamond" => TopicShape.Diamond,
        "Hexagon" => TopicShape.Hexagon,
        "Octagon" => TopicShape.Octagon,
        "Capsule" => TopicShape.Stadium,
        "Data" => TopicShape.Parallelogram,
        "Database" => TopicShape.Database,
        "PredefinedProcess" => TopicShape.PredefinedProcess,
        "Document" => TopicShape.Document,
        "Line" or "CalloutLine" => TopicShape.Underline,
        "None" or "Highlight" or "Image" => TopicShape.None,
        _ => TopicShape.Default,
    };
}
