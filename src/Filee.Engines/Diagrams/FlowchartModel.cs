// A flowchart as Mermaid's text describes it (FlowchartParser), before it is laid out (FlowchartLayout) and drawn
// (FlowchartDrawing): nodes with a shape and a label, edges with their line, ends and label, subgraphs that hold nodes
// and other subgraphs, and the colours the text gives them.

using SkiaSharp;

namespace Filee.Engines.Diagrams;

/// <summary>Which way a flowchart runs.</summary>
internal enum FlowDirection
{
    Down,
    Up,
    Right,
    Left,
}

internal enum FlowShape
{
    Rectangle,
    Rounded,
    Stadium,
    Subroutine,
    Cylinder,
    Circle,
    DoubleCircle,
    Ellipse,

    /// <summary>A flag: a rectangle with a notch in its left side (<c>&gt;text]</c>).</summary>
    Flag,
    Diamond,
    Hexagon,
    LeanRight,
    LeanLeft,
    Trapezoid,
    InvertedTrapezoid,
}

internal enum FlowLine
{
    Solid,
    Thick,
    Dotted,

    /// <summary>Only holds its nodes apart (<c>~~~</c>).</summary>
    Invisible,
}

internal enum FlowEnd
{
    None,
    Arrow,
    Circle,
    Cross,
}

/// <summary>A run of label text; a line break is a run of "\n".</summary>
internal readonly record struct FlowText(string Text, bool Bold = false, bool Italic = false, bool Underline = false, bool Strike = false);

/// <summary>Colours and lines the text sets (classDef, style, linkStyle); null where it sets nothing.</summary>
internal sealed record FlowStyle
{
    public static readonly FlowStyle Empty = new();

    public SKColor? Fill { get; init; }
    public SKColor? Stroke { get; init; }
    public SKColor? Color { get; init; }

    /// <summary>In points.</summary>
    public float? StrokeWidth { get; init; }

    /// <summary>Dash and gap lengths in points.</summary>
    public float[]? Dash { get; init; }
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }

    /// <summary>In points.</summary>
    public float? FontSize { get; init; }

    /// <summary>This style with what <paramref name="over"/> sets on top.</summary>
    public FlowStyle With(FlowStyle over) => new()
    {
        Fill = over.Fill ?? Fill,
        Stroke = over.Stroke ?? Stroke,
        Color = over.Color ?? Color,
        StrokeWidth = over.StrokeWidth ?? StrokeWidth,
        Dash = over.Dash ?? Dash,
        Bold = over.Bold ?? Bold,
        Italic = over.Italic ?? Italic,
        FontSize = over.FontSize ?? FontSize,
    };
}

/// <summary>What a flowchart is made of: a node, or a subgraph as a box around others.</summary>
internal abstract class FlowItem(string id)
{
    public string Id { get; } = id;
    public IReadOnlyList<FlowText> Label { get; set; } = [];
    public List<string> Classes { get; } = [];

    /// <summary>What a <c>style</c> line sets for it alone.</summary>
    public FlowStyle Own { get; set; } = FlowStyle.Empty;

    /// <summary>Its look, from the classes and its own style.</summary>
    public FlowStyle Style { get; set; } = FlowStyle.Empty;

    /// <summary>The subgraph it is in; null at the top.</summary>
    public FlowGroup? Parent { get; set; }

    // Laid out, in points.

    /// <summary>The label's lines as measured.</summary>
    public SKSize LabelSize { get; set; }
    public SKRect Box { get; set; }
}

internal sealed class FlowNode(string id) : FlowItem(id)
{
    public FlowShape Shape { get; set; } = FlowShape.Rectangle;
}

internal sealed class FlowGroup(string id) : FlowItem(id)
{
    /// <summary>Its own direction; null takes the one around it.</summary>
    public FlowDirection? Direction { get; set; }
    public List<FlowItem> Items { get; } = [];
}

internal sealed class FlowEdge(FlowItem from, FlowItem to)
{
    public FlowItem From { get; } = from;
    public FlowItem To { get; } = to;
    public FlowLine Line { get; set; }
    public FlowEnd Start { get; set; }
    public FlowEnd End { get; set; }

    /// <summary>How many ranks it asks to span (longer arrows: <c>----&gt;</c>).</summary>
    public int Length { get; set; } = 1;
    public IReadOnlyList<FlowText> Label { get; set; } = [];
    public FlowStyle Style { get; set; } = FlowStyle.Empty;

    // Laid out.
    public SKSize LabelSize { get; set; }

    /// <summary>Where the middle of the label goes.</summary>
    public SKPoint LabelAt { get; set; }

    /// <summary>
    /// The way from <see cref="From"/> to <see cref="To"/>: a start, then cubic curves of three points each. Empty for an
    /// invisible edge.
    /// </summary>
    public List<SKPoint> Path { get; } = [];
}

internal sealed class Flowchart
{
    public string? Title { get; set; }
    public FlowDirection Direction { get; set; }

    /// <summary>Nodes and subgraphs outside any subgraph, in the order the text names them.</summary>
    public List<FlowItem> Items { get; } = [];
    public List<FlowEdge> Edges { get; } = [];

    /// <summary>Every node and subgraph.</summary>
    public List<FlowNode> Nodes { get; } = [];
    public List<FlowGroup> Groups { get; } = [];

    /// <summary>The drawing's size once laid out.</summary>
    public SKSize Size { get; set; }
}
