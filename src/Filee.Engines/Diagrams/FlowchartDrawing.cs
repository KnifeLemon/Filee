// A Mermaid flowchart drawn: its labels are measured with the layout engine, FlowchartLayout places everything, and the
// result comes out as one slide of the slide model (vectors, and text as text, for the renderer and for pictures) or as
// an SVG for a web page. Subgraphs lie at the back, then the lines with their ends, the nodes, and the labels of lines and
// subgraphs on top.
//
// Colours are Filee's own unless the text sets them; text without a colour of its own is black or white, whichever reads
// better on the node's fill.

using System.Globalization;
using System.Net;
using System.Text;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Slides;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Diagrams;

internal sealed class FlowchartDrawing
{
    /// <summary>How long one chart may take; a larger puzzle stays code.</summary>
    internal static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(10);

    private const float FontSize = 10.5f;
    private const float NodeTextWidth = 170;
    private const float LineTextWidth = 130;
    private const float ArrowLength = 7.5f;
    private const float ArrowWidth = 6.5f;
    private const float EndRadius = 3;

    private static readonly SKColor NodeFill = new(0xEA, 0xF1, 0xFB);
    private static readonly SKColor NodeStroke = new(0x4A, 0x6F, 0xA5);
    private static readonly SKColor GroupFill = new(0xF7, 0xF8, 0xFA);
    private static readonly SKColor GroupStroke = new(0xB4, 0xBD, 0xCA);
    private static readonly SKColor LineColor = new(0x4B, 0x55, 0x63);
    private static readonly SKColor DarkText = new(0x1F, 0x29, 0x37);

    private static readonly HParaFormat Centered = new(Align: HAlign.Center, Before: 0, After: 0,
        LineSpacing: new HLineSpacing(HLineSpacingKind.Percent, 120), Layout: new HParaLayout(LineHeight: new HLineHeight(HLineHeightRule.Multiple, 240)));

    /// <summary>A shape on the page: outline, fill and line.</summary>
    private sealed record Ink(SKPath Path, SKColor? Fill, SKColor? Stroke, float Width = 1, float[]? Dash = null);

    /// <summary>Text on the page, its lines centred in <paramref name="Area"/>.</summary>
    private sealed record Words(SKRect Area, Text Text);

    /// <summary>A label as a paragraph, with where its lines end.</summary>
    private sealed record Text(HParagraph Paragraph, IReadOnlyList<FlowText> Runs, IReadOnlyList<(int Start, int End, float Height, float Baseline)> Lines, SKSize Size, SKColor Color, float FontSize);

    private readonly Flowchart _chart;
    private readonly List<object> _marks = [];
    private readonly Dictionary<object, Text> _texts = [];

    private FlowchartDrawing(Flowchart chart) => _chart = chart;

    /// <summary>The size of the drawing in points.</summary>
    public SKSize Size => _chart.Size;

    /// <summary>
    /// Reads and lays out <paramref name="code"/>; null when it isn't a flowchart Filee reads, is too large, or takes too
    /// long.
    /// </summary>
    public static FlowchartDrawing? Of(string code, CancellationToken cancellationToken = default)
    {
        if (FlowchartParser.Parse(code) is not { } chart)
            return null;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(MaxTime);
        try
        {
            using var shaper = new Shaper();
            var drawing = new FlowchartDrawing(chart);
            return drawing.Draw(new ParagraphLayouter(new FontResolver(), shaper, storedLines: false), time.Token) ? drawing : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private bool Draw(ParagraphLayouter layouter, CancellationToken cancellationToken)
    {
        foreach (var node in _chart.Nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fill = node.Style.Fill ?? NodeFill;
            node.LabelSize = Measure(layouter, node, node.Label, NodeTextWidth, node.Style, node.Style.Color ?? Readable(fill), false);
            node.Box = SKRect.Create(FlowchartShapes.Around(node.Shape, node.LabelSize));
        }
        foreach (var group in _chart.Groups)
            group.LabelSize = Measure(layouter, group, group.Label, 260, group.Style, group.Style.Color ?? Readable(group.Style.Fill ?? GroupFill), true);
        foreach (var edge in _chart.Edges.Where(e => e.Label.Count > 0))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var size = Measure(layouter, edge, edge.Label, LineTextWidth, edge.Style with { FontSize = edge.Style.FontSize ?? FontSize - 1 }, edge.Style.Color ?? DarkText, false);
            edge.LabelSize = new SKSize(size.Width + 8, size.Height + 4);
        }
        if (!FlowchartLayout.Place(_chart, cancellationToken))
            return false;

        // An outer subgraph comes before those in it.
        foreach (var group in _chart.Groups.OrderBy(Depth))
        {
            var box = new SKPath();
            box.AddRoundRect(group.Box, 4, 4);
            _marks.Add(new Ink(box, group.Style.Fill ?? GroupFill, group.Style.Stroke ?? GroupStroke, group.Style.StrokeWidth ?? 1, group.Style.Dash));
        }
        foreach (var edge in _chart.Edges.Where(e => e.Line != FlowLine.Invisible && e.Path.Count >= 4))
            Line(edge);
        foreach (var node in _chart.Nodes)
        {
            var (outline, marks) = FlowchartShapes.Outline(node.Shape, node.Box.Size);
            var stroke = node.Style.Stroke ?? NodeStroke;
            var width = node.Style.StrokeWidth ?? 1;
            var place = SKMatrix.CreateTranslation(node.Box.Left, node.Box.Top);
            outline.Transform(place);
            _marks.Add(new Ink(outline, node.Style.Fill ?? NodeFill, width > 0 ? stroke : null, width, node.Style.Dash));
            if (marks is not null)
            {
                marks.Transform(place);
                _marks.Add(new Ink(marks, null, stroke, Math.Max(width, 0.75f)));
            }
            var middle = new SKPoint(node.Box.MidX, node.Box.MidY) + FlowchartShapes.TextMiddle(node.Shape, node.Box.Size);
            Say(node, middle);
        }
        foreach (var group in _chart.Groups)
            Say(group, new SKPoint(group.Box.MidX, group.Box.Top + FlowchartLayout.TitlePad + group.LabelSize.Height / 2));
        foreach (var edge in _chart.Edges.Where(e => e.Label.Count > 0))
        {
            // The line goes behind its label, not through it.
            var plate = new SKPath();
            plate.AddRoundRect(SKRect.Create(edge.LabelAt.X - edge.LabelSize.Width / 2, edge.LabelAt.Y - edge.LabelSize.Height / 2, edge.LabelSize.Width, edge.LabelSize.Height), 3, 3);
            if (edge.Line != FlowLine.Invisible)
                _marks.Add(new Ink(plate, Behind(edge), null));
            Say(edge, edge.LabelAt);
        }
        return true;
    }

    private static int Depth(FlowGroup group)
    {
        var depth = 0;
        for (var parent = group.Parent; parent is not null; parent = parent.Parent)
            depth++;
        return depth;
    }

    /// <summary>What an edge's label lies on: the fill of the subgraph around both ends, or the page's white.</summary>
    private static SKColor Behind(FlowEdge edge)
    {
        var around = new HashSet<FlowGroup>();
        for (var group = edge.From.Parent; group is not null; group = group.Parent)
            around.Add(group);
        for (var group = edge.To.Parent; group is not null; group = group.Parent)
            if (around.Contains(group))
                return group.Style.Fill is { Alpha: 0 } ? SKColors.White : group.Style.Fill ?? GroupFill;
        return SKColors.White;
    }

    private static SKColor Readable(SKColor fill)
    {
        if (fill.Alpha < 0x80)
            return DarkText;
        var hex = $"#{fill.Red:X2}{fill.Green:X2}{fill.Blue:X2}";
        return CssValues.Contrast(hex, "#1F2937") >= CssValues.Contrast(hex, "#FFFFFF") ? DarkText : SKColors.White;
    }

    // ───────────────────────── Text ─────────────────────────

    /// <summary>Lays out a label, keeps it for <paramref name="owner"/>, and returns its size.</summary>
    private SKSize Measure(ParagraphLayouter layouter, object owner, IReadOnlyList<FlowText> runs, float maxWidth, FlowStyle style, SKColor color, bool bold)
    {
        if (runs.Count == 0)
            return SKSize.Empty;
        var size = style.FontSize ?? FontSize;
        var format = new HCharFormat(Size: (int)MathF.Round(size * 100), Font: "Arial", Color: $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}");
        var paragraph = new HParagraph { Format = Centered, MarkFormat = format };
        var kept = new List<FlowText>();
        foreach (var run in runs)
        {
            var shown = run with { Bold = run.Bold || (style.Bold ?? bold), Italic = run.Italic || style.Italic == true };
            kept.Add(shown);
            if (run.Text == "\n")
            {
                paragraph.Inlines.Add(new HLineBreak(format));
                continue;
            }
            paragraph.Inlines.Add(new HText(run.Text, format with
            {
                Bold = shown.Bold ? true : null,
                Italic = shown.Italic ? true : null,
                Underline = run.Underline ? true : null,
                Strike = run.Strike ? true : null,
            }));
        }
        var box = layouter.Layout(paragraph, 100_000);
        if (box.Lines.Count > 0 && box.Lines.Max(l => l.Width) > maxWidth)
            box = layouter.Layout(paragraph, maxWidth);
        var width = box.Lines.Count == 0 ? 0 : Math.Min(box.Lines.Max(l => l.Width) + 1, maxWidth + 1);
        var measured = new SKSize(width, box.Lines.Sum(l => l.Height));
        _texts[owner] = new Text(paragraph, kept, [.. box.Lines.Select(l => (l.Start, l.End, l.Height, l.Baseline))], measured, color, size);
        return measured;
    }

    private void Say(object owner, SKPoint middle)
    {
        if (_texts.TryGetValue(owner, out var text))
            _marks.Add(new Words(SKRect.Create(middle.X - text.Size.Width / 2, middle.Y - text.Size.Height / 2, text.Size.Width, text.Size.Height), text));
    }

    // ───────────────────────── Lines ─────────────────────────

    private void Line(FlowEdge edge)
    {
        var color = edge.Style.Stroke ?? LineColor;
        var width = edge.Style.StrokeWidth ?? (edge.Line == FlowLine.Thick ? 2.4f : 1.1f);
        var grown = 1 + Math.Max(0, width - 1.5f) * 0.25f;
        var points = edge.Path;
        var ends = new List<Ink>();
        // An end is drawn on the line's last bit, which stops where the end begins.
        var start = End(edge.Start, points[0], points[1], color, grown, ends);
        var stop = End(edge.End, points[^1], points[^2], color, grown, ends);
        var path = new SKPath();
        path.MoveTo(start);
        for (var i = 1; i + 2 < points.Count; i += 3)
            path.CubicTo(points[i], points[i + 1], i + 3 < points.Count ? points[i + 2] : stop);
        var dash = edge.Style.Dash ?? (edge.Line == FlowLine.Dotted ? [3, 3] : null);
        _marks.Add(new Ink(path, null, color, width, dash));
        _marks.AddRange(ends);
    }

    /// <summary>Draws the end of a line at <paramref name="tip"/>, coming from <paramref name="before"/>; returns where the line stops.</summary>
    private static SKPoint End(FlowEnd end, SKPoint tip, SKPoint before, SKColor color, float grown, List<Ink> ends)
    {
        if (end == FlowEnd.None)
            return tip;
        var way = tip - before;
        var length = way.Length;
        way = length > 0.01f ? new SKPoint(way.X / length, way.Y / length) : new SKPoint(0, 1);
        var side = new SKPoint(-way.Y, way.X);
        SKPoint At(float back, float aside) => new(tip.X - way.X * back + side.X * aside, tip.Y - way.Y * back + side.Y * aside);
        var path = new SKPath();
        switch (end)
        {
            case FlowEnd.Arrow:
                path.AddPoly([tip, At(ArrowLength * grown, ArrowWidth / 2 * grown), At(ArrowLength * grown, -ArrowWidth / 2 * grown)]);
                ends.Add(new Ink(path, color, null));
                return At(ArrowLength * grown * 0.9f, 0);
            case FlowEnd.Circle:
                var middle = At(EndRadius * grown + 1, 0);
                path.AddCircle(middle.X, middle.Y, EndRadius * grown);
                ends.Add(new Ink(path, color, null));
                return At(2 * EndRadius * grown, 0);
            default:
                var arm = EndRadius * grown;
                path.MoveTo(At(1, arm));
                path.LineTo(At(1 + 2 * arm, -arm));
                path.MoveTo(At(1, -arm));
                path.LineTo(At(1 + 2 * arm, arm));
                ends.Add(new Ink(path, null, color, 1.4f * grown));
                return At(1 + arm, 0);
        }
    }

    // ───────────────────────── Out ─────────────────────────

    /// <summary>The drawing as a deck of one slide its size.</summary>
    public SlideDeck Deck()
    {
        var deck = new SlideDeck { Width = Size.Width, Height = Size.Height, Title = _chart.Title };
        var slide = new Slide();
        foreach (var mark in _marks)
        {
            if (mark is Words(var area, var text))
            {
                var frame = new SlideTextFrame { InsetLeft = 0, InsetTop = 0, InsetRight = 0, InsetBottom = 0, Anchor = TextAnchor.Middle };
                frame.Paragraphs.Add(text.Paragraph);
                slide.Elements.Add(new SlideShape { Bounds = area, Text = frame });
                continue;
            }
            var ink = (Ink)mark;
            var path = new SKPath(ink.Path);
            slide.Elements.Add(new SlideShape
            {
                Bounds = new SKRect(0, 0, Size.Width, Size.Height),
                Paths = [new SlidePath(path, ink.Fill is { Alpha: > 0 } ? PathFill.Normal : PathFill.None, ink.Stroke is not null)],
                Fill = ink.Fill is { Alpha: > 0 } fill ? new SolidFill(fill) : null,
                Line = ink.Stroke is { Alpha: > 0 } stroke && ink.Width > 0
                    ? new SlideLine(new SolidFill(stroke), ink.Width, ink.Dash?.Select(d => d / ink.Width).ToArray())
                    : null,
            });
        }
        deck.Slides.Add(slide);
        return deck;
    }

    /// <summary>
    /// The drawing as an SVG element for a web page: text as text, sized in the page's pixels and no wider than its
    /// column. It holds nothing but shapes and text, so nothing in a label can run.
    /// </summary>
    public string Svg()
    {
        static string N(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        static string Hex(SKColor color) => $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
        var svg = new StringBuilder("<svg xmlns=\"http://www.w3.org/2000/svg\" role=\"img\"")
            .Append($" viewBox=\"0 0 {N(Size.Width)} {N(Size.Height)}\" width=\"{N(Size.Width * 4 / 3)}\" height=\"{N(Size.Height * 4 / 3)}\"")
            .Append(" style=\"max-width:100%;height:auto\" font-family=\"Arial,'Noto Sans KR','Malgun Gothic','Microsoft YaHei',sans-serif\">");
        if (_chart.Title is { } title)
            svg.Append($"<title>{WebUtility.HtmlEncode(title)}</title>");
        foreach (var mark in _marks)
        {
            if (mark is Words(var area, var text))
            {
                Write(svg, area, text);
                continue;
            }
            var ink = (Ink)mark;
            svg.Append($"<path d=\"{ink.Path.ToSvgPathData()}\" fill=\"{(ink.Fill is { Alpha: > 0 } fill ? Hex(fill) : "none")}\"");
            if (ink.Stroke is { Alpha: > 0 } stroke && ink.Width > 0)
            {
                svg.Append($" stroke=\"{Hex(stroke)}\" stroke-width=\"{N(ink.Width)}\"");
                if (ink.Dash is { } dash)
                    svg.Append($" stroke-dasharray=\"{string.Join(' ', dash.Select(N))}\"");
            }
            svg.Append("/>");
        }
        return svg.Append("</svg>").ToString();

        static void Write(StringBuilder svg, SKRect area, Text text)
        {
            var top = area.Top;
            foreach (var (start, end, height, baseline) in text.Lines)
            {
                svg.Append($"<text x=\"{N(area.MidX)}\" y=\"{N(top + baseline)}\" text-anchor=\"middle\" font-size=\"{N(text.FontSize)}\" fill=\"{Hex(text.Color)}\">");
                top += height;
                var at = 0;
                foreach (var run in text.Runs)
                {
                    var from = Math.Max(start, at);
                    var to = Math.Min(end, at + run.Text.Length);
                    var piece = to > from ? run.Text[(from - at)..(to - at)].Replace("\n", "", StringComparison.Ordinal) : "";
                    at += run.Text.Length;
                    if (piece.Length == 0)
                        continue;
                    var looks = (run.Bold ? " font-weight=\"bold\"" : "") + (run.Italic ? " font-style=\"italic\"" : "")
                        + ((run.Underline, run.Strike) switch
                        {
                            (true, true) => " text-decoration=\"underline line-through\"",
                            (true, false) => " text-decoration=\"underline\"",
                            (false, true) => " text-decoration=\"line-through\"",
                            _ => "",
                        });
                    svg.Append($"<tspan{looks}>{WebUtility.HtmlEncode(piece)}</tspan>");
                }
                svg.Append("</text>");
            }
        }
    }
}
