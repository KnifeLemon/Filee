// Reads the text of a Mermaid flowchart (https://mermaid.js.org/syntax/flowchart.html), the language of ```mermaid blocks
// in Markdown, into a Flowchart. Read: "graph" / "flowchart" with a direction (TB, TD, BT, LR, RL and the older < > ^ v),
// nodes in every bracket shape and as id@{ shape, label }, chains of edges with several nodes at an end (A & B --> C),
// solid, thick, dotted and invisible lines of any length with arrow, circle, cross or no ends, labels in both ways
// (-->|text| and -- text -->), subgraphs (nested, with a direction of their own, as an edge's end), classDef, class,
// :::class, style and linkStyle, comments, directives and the front matter's title. Labels take <br>, bold, italic,
// underline and strikethrough tags, Markdown strings, and entity codes (#35; and &amp;).
//
// Passed over: links and callbacks (click), accessibility texts, themes and other settings, icons (fa:fa-…).
// Text that isn't a flowchart, or that this doesn't read to its end, gives null: the caller keeps the code as code.

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Filee.Engines.Hwp.Hwpx;
using SkiaSharp;

namespace Filee.Engines.Diagrams;

internal sealed partial class FlowchartParser
{
    /// <summary>Characters, nodes, edges and subgraphs inside each other read at most; a larger chart stays code.</summary>
    public const int MaxCharacters = 50_000;
    public const int MaxNodes = 500;
    public const int MaxEdges = 1_000;
    public const int MaxDepth = 12;

    private static readonly (string Open, string Close, FlowShape Shape)[] Brackets =
    [
        ("(((", ")))", FlowShape.DoubleCircle), ("((", "))", FlowShape.Circle), ("([", "])", FlowShape.Stadium), ("(-", "-)", FlowShape.Ellipse),
        ("(", ")", FlowShape.Rounded), ("[[", "]]", FlowShape.Subroutine), ("[(", ")]", FlowShape.Cylinder), ("[/", "/]", FlowShape.LeanRight),
        ("[/", "\\]", FlowShape.Trapezoid), ("[\\", "\\]", FlowShape.LeanLeft), ("[\\", "/]", FlowShape.InvertedTrapezoid), ("[", "]", FlowShape.Rectangle),
        ("{{", "}}", FlowShape.Hexagon), ("{", "}", FlowShape.Diamond), (">", "]", FlowShape.Flag),
    ];

    /// <summary>The names of <c>@{ shape: … }</c> for the shapes there are; any other name is a rectangle.</summary>
    private static readonly Dictionary<string, FlowShape> ShapeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["rounded"] = FlowShape.Rounded,
        ["event"] = FlowShape.Rounded,
        ["stadium"] = FlowShape.Stadium,
        ["pill"] = FlowShape.Stadium,
        ["terminal"] = FlowShape.Stadium,
        ["fr-rect"] = FlowShape.Subroutine,
        ["framed-rectangle"] = FlowShape.Subroutine,
        ["subproc"] = FlowShape.Subroutine,
        ["subprocess"] = FlowShape.Subroutine,
        ["subroutine"] = FlowShape.Subroutine,
        ["cyl"] = FlowShape.Cylinder,
        ["cylinder"] = FlowShape.Cylinder,
        ["database"] = FlowShape.Cylinder,
        ["db"] = FlowShape.Cylinder,
        ["circle"] = FlowShape.Circle,
        ["circ"] = FlowShape.Circle,
        ["dbl-circ"] = FlowShape.DoubleCircle,
        ["double-circle"] = FlowShape.DoubleCircle,
        ["diam"] = FlowShape.Diamond,
        ["diamond"] = FlowShape.Diamond,
        ["decision"] = FlowShape.Diamond,
        ["question"] = FlowShape.Diamond,
        ["hex"] = FlowShape.Hexagon,
        ["hexagon"] = FlowShape.Hexagon,
        ["prepare"] = FlowShape.Hexagon,
        ["lean-r"] = FlowShape.LeanRight,
        ["lean-right"] = FlowShape.LeanRight,
        ["in-out"] = FlowShape.LeanRight,
        ["lean-l"] = FlowShape.LeanLeft,
        ["lean-left"] = FlowShape.LeanLeft,
        ["out-in"] = FlowShape.LeanLeft,
        ["trap-b"] = FlowShape.Trapezoid,
        ["trapezoid"] = FlowShape.Trapezoid,
        ["trapezoid-bottom"] = FlowShape.Trapezoid,
        ["priority"] = FlowShape.Trapezoid,
        ["trap-t"] = FlowShape.InvertedTrapezoid,
        ["inv-trapezoid"] = FlowShape.InvertedTrapezoid,
        ["trapezoid-top"] = FlowShape.InvertedTrapezoid,
        ["manual"] = FlowShape.InvertedTrapezoid,
        ["odd"] = FlowShape.Flag,
    };

    /// <summary>What isn't read: the chart stays code.</summary>
    private sealed class NotReadException(string message) : Exception(message);

    /// <summary>A subgraph with the ids its lines name, in order, until every subgraph is known.</summary>
    private sealed class OpenGroup(FlowGroup group, int order)
    {
        public FlowGroup Group { get; } = group;
        public int Order { get; } = order;
        public List<string> Mentions { get; } = [];
    }

    private readonly string _text;
    private int _at;
    private int _order;
    private readonly Flowchart _chart = new();
    private readonly Dictionary<string, (FlowNode Node, int Order)> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FlowGroup> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<FlowGroup, int> _groupOrder = [];
    private readonly List<OpenGroup> _closed = [];
    private readonly Stack<OpenGroup> _open = new();
    private readonly List<(string From, string To, FlowEdge Look)> _edges = [];
    private readonly HashSet<string> _edgeIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FlowStyle> _classes = new(StringComparer.Ordinal);
    private readonly List<(string Id, string Class)> _classed = [];
    private readonly List<(string Id, FlowStyle Style)> _styled = [];
    private readonly List<(int Edge, FlowStyle Style)> _lines = [];
    private FlowStyle _defaultLine = FlowStyle.Empty;

    private FlowchartParser(string text) => _text = text;

    /// <summary>The flowchart in <paramref name="code"/>; null when it is another diagram, too large, or not read to its end.</summary>
    public static Flowchart? Parse(string code)
    {
        if (code.Length > MaxCharacters)
            return null;
        try
        {
            var text = code.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            string? title = null;
            if (FrontMatter().Match(text) is { Success: true } matter)
            {
                title = FrontMatterTitle().Match(matter.Groups[1].Value) is { Success: true } named ? named.Groups[1].Value.Trim().Trim('"', '\'') : null;
                text = text[matter.Length..];
            }
            text = Comment().Replace(Directive().Replace(text, ""), "");
            var parser = new FlowchartParser(text);
            var chart = parser.Read();
            chart.Title = string.IsNullOrWhiteSpace(title) ? null : title;
            return chart;
        }
        catch (NotReadException)
        {
            return null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    // ───────────────────────── Statements ─────────────────────────

    private Flowchart Read()
    {
        Separators();
        if (Take(Header()) is not { } header)
            throw new NotReadException("no flowchart");
        _chart.Direction = Direction(header.Groups[1].Value) ?? FlowDirection.Down;
        while (true)
        {
            Separators();
            if (_at >= _text.Length)
                break;
            Statement();
        }
        if (_open.Count > 0)
            throw new NotReadException("a subgraph has no end");
        return Finish();
    }

    private void Statement()
    {
        switch (Take(Keyword())?.Groups[1].Value)
        {
            case "subgraph":
                Subgraph(Line());
                break;
            case "end":
                if (!_open.TryPop(out var closed))
                    throw new NotReadException("an end without its subgraph");
                _closed.Add(closed);
                break;
            case "direction":
                var direction = Direction(Line()) ?? throw new NotReadException("unknown direction");
                if (_open.TryPeek(out var open))
                    open.Group.Direction = direction;
                else
                    _chart.Direction = direction;
                break;
            case "classDef":
                {
                    var (names, style) = Two(Line());
                    var parsed = Style(style);
                    foreach (var name in Names(names))
                        _classes[name] = _classes.GetValueOrDefault(name, FlowStyle.Empty).With(parsed);
                    break;
                }
            case "class":
                {
                    var (ids, name) = Two(Line());
                    foreach (var id in Names(ids))
                        _classed.Add((id, name.Trim()));
                    break;
                }
            case "style":
                {
                    var (ids, style) = Two(Line());
                    var parsed = Style(style);
                    foreach (var id in Names(ids))
                        _styled.Add((id, parsed));
                    break;
                }
            case "linkStyle":
                LinkStyle(Line());
                break;
            case "click":
                Rest();
                break;
            case "accTitle" or "accDescr":
                Spaces();
                if (_at < _text.Length && _text[_at] == '{')
                    _at = _text.IndexOf('}', _at) is >= 0 and var close ? close + 1 : throw new NotReadException("an open accDescr");
                else
                    Rest();
                break;
            default:
                Chain();
                break;
        }
        Spaces();
        if (_at < _text.Length && _text[_at] is not ('\n' or ';'))
            throw new NotReadException($"unexpected text at {_at}");
    }

    private void Subgraph(string header)
    {
        if (_open.Count >= MaxDepth || _groups.Count >= MaxNodes)
            throw new NotReadException("too many subgraphs");
        string id, title;
        if (GroupHeader().Match(header) is { Success: true } named)
            (id, title) = (named.Groups[1].Value, named.Groups[2].Value);
        else
            (id, title) = (header.Trim('"', ' '), header);
        if (id.Length == 0 || _groups.ContainsKey(id))
            id = $"subgraph {_groups.Count + 1}";
        var group = new FlowGroup(id) { Label = Label(title) };
        _groups[id] = group;
        _groupOrder[group] = _order++;
        if (_open.TryPeek(out var around))
            group.Parent = around.Group;
        _open.Push(new OpenGroup(group, _order));
    }

    private void LinkStyle(string line)
    {
        var (which, style) = Two(line);
        // "linkStyle 0 interpolate basis stroke:…": the curve is the drawing's own.
        style = Interpolation().Replace(style, "");
        var parsed = Style(style);
        if (which == "default")
        {
            _defaultLine = _defaultLine.With(parsed);
            return;
        }
        foreach (var name in Names(which))
            _lines.Add((int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : throw new NotReadException("linkStyle"), parsed));
    }

    // ───────────────────────── Nodes and edges ─────────────────────────

    private void Chain()
    {
        var from = NodeList();
        while (Edge() is { } look)
        {
            var to = NodeList();
            foreach (var a in from)
            {
                foreach (var b in to)
                {
                    if (_edges.Count >= MaxEdges)
                        throw new NotReadException("too many edges");
                    _edges.Add((a, b, look));
                }
            }
            from = to;
        }
    }

    private List<string> NodeList()
    {
        var ids = new List<string>();
        do
        {
            Spaces();
            if (Node() is { } id)
                ids.Add(id);
            Spaces();
        }
        while (Take("&"));
        return ids;
    }

    private string? Node()
    {
        var id = Take(NodeId())?.Value ?? throw new NotReadException($"no node at {_at}");
        if (Take("@{"))
        {
            var fields = Fields();
            if (_edgeIds.Contains(id))
                return null; // the settings of an edge (its animation)
            var described = Mention(id);
            if (fields.TryGetValue("shape", out var shape))
                described.Shape = ShapeNames.GetValueOrDefault(shape, FlowShape.Rectangle);
            if (fields.TryGetValue("label", out var label))
                described.Label = Label(label);
        }
        else
        {
            var node = Mention(id);
            if (Bracket() is var (text, shape))
                (node.Label, node.Shape) = (Label(text), shape);
        }
        while (Take(":::"))
            _classed.Add((id, Take(ClassName())?.Value ?? throw new NotReadException("no class")));
        return id;
    }

    private FlowNode Mention(string id)
    {
        if (!_nodes.TryGetValue(id, out var known))
        {
            if (_nodes.Count >= MaxNodes)
                throw new NotReadException("too many nodes");
            _nodes[id] = known = (new FlowNode(id) { Label = [new FlowText(id)] }, _order++);
        }
        if (_open.TryPeek(out var open))
            open.Mentions.Add(id);
        return known.Node;
    }

    /// <summary>A node's text and shape from the brackets after its id; null for none.</summary>
    private (string Text, FlowShape Shape)? Bracket()
    {
        (string Text, FlowShape Shape, int End)? best = null;
        var opened = 0;
        foreach (var (open, close, shape) in Brackets)
        {
            // The longest opening bracket whose closing one is there; of the slanted shapes the one that closes first.
            if (open.Length < opened || string.CompareOrdinal(_text, _at, open, 0, open.Length) != 0)
                continue;
            var start = _at + open.Length;
            var (text, end) = Enclosed(start, close);
            if (text is null || (best is { } other && other.End <= end))
                continue;
            best = (text, shape, end);
            opened = open.Length;
        }
        if (best is not { } found)
            return _at < _text.Length && _text[_at] is '[' or '(' or '{' ? throw new NotReadException("an open bracket") : null;
        _at = found.End;
        return (found.Text, found.Shape);
    }

    /// <summary>The text from <paramref name="start"/> to <paramref name="close"/>, quoted or not, and the place after it.</summary>
    private (string? Text, int End) Enclosed(int start, string close)
    {
        var at = start;
        while (at < _text.Length && char.IsWhiteSpace(_text[at]))
            at++;
        if (at < _text.Length && _text[at] == '"')
        {
            var quote = _text.IndexOf('"', at + 1);
            if (quote < 0)
                return (null, 0);
            var after = quote + 1;
            while (after < _text.Length && char.IsWhiteSpace(_text[after]))
                after++;
            return string.CompareOrdinal(_text, after, close, 0, close.Length) == 0 ? (_text[at..(quote + 1)], after + close.Length) : (null, 0);
        }
        var end = _text.IndexOf(close, start, StringComparison.Ordinal);
        return end < 0 ? (null, 0) : (_text[start..end], end + close.Length);
    }

    /// <summary>The fields of <c>@{ shape: rect, label: "…" }</c>, after its opening brace.</summary>
    private Dictionary<string, string> Fields()
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            while (_at < _text.Length && (char.IsWhiteSpace(_text[_at]) || _text[_at] == ','))
                _at++;
            if (Take("}"))
                return fields;
            if (Take(Field()) is not { } field)
                throw new NotReadException("@{ }");
            fields[field.Groups[1].Value] = field.Groups[2].Value.Trim();
        }
    }

    /// <summary>The edge from here to the next node, its label read; null when there is none.</summary>
    private FlowEdge? Edge()
    {
        var start = _at;
        Spaces();
        if (Take(EdgeId()) is { } named)
            _edgeIds.Add(named.Groups[1].Value);
        var look = new FlowEdge(null!, null!);
        if (Take(WholeEdge()) is { } whole)
        {
            Look(look, whole.Groups[1].Value, whole.Groups[2].Value);
            Spaces();
            if (Take("|"))
            {
                var (text, end) = Enclosed(_at, "|");
                look.Label = Label(text ?? throw new NotReadException("an open edge label"));
                _at = end;
            }
            return look;
        }
        if (Take(EdgeStart()) is { } opened)
        {
            var close = opened.Groups[2].Value switch { "--" => SolidEnd(), "==" => ThickEnd(), _ => DottedEnd() };
            Spaces();
            var from = _at;
            if (_at < _text.Length && _text[_at] == '"')
                _at = _text.IndexOf('"', _at + 1) is >= 0 and var quote ? quote + 1 : throw new NotReadException("an open quote");
            var match = close.Match(_text, _at);
            if (!match.Success || _text.AsSpan(_at, match.Index - _at).Contains('\n'))
                throw new NotReadException("an edge label without its arrow");
            look.Label = Label(_text[from..match.Index].Trim());
            Look(look, opened.Groups[1].Value, match.Value);
            _at = match.Index + match.Length;
            return look;
        }
        _at = start;
        return null;
    }

    private static void Look(FlowEdge edge, string start, string line)
    {
        FlowEnd End(char mark) => mark switch { '>' or '<' => FlowEnd.Arrow, 'o' => FlowEnd.Circle, 'x' => FlowEnd.Cross, _ => FlowEnd.None };
        edge.Start = start.Length == 0 ? FlowEnd.None : End(start[0]);
        edge.End = End(line[^1]);
        if (line[0] == '~')
        {
            edge.Line = FlowLine.Invisible;
            edge.Length = Math.Clamp(line.Length - 2, 1, 10);
        }
        else if (line.Contains('.'))
        {
            edge.Line = FlowLine.Dotted;
            edge.Length = Math.Clamp(line.Count(c => c == '.'), 1, 10);
        }
        else
        {
            edge.Line = line[0] == '=' ? FlowLine.Thick : FlowLine.Solid;
            edge.Length = Math.Clamp(line.Length - 2, 1, 10);
        }
    }

    // ───────────────────────── The whole chart ─────────────────────────

    private Flowchart Finish()
    {
        // A node is in the first subgraph to close that names it; an id that is a subgraph's is no node.
        foreach (var open in _closed)
        {
            foreach (var id in open.Mentions)
                if (!_groups.ContainsKey(id) && _nodes[id].Node.Parent is null)
                    _nodes[id].Node.Parent = open.Group;
        }
        var items = _nodes.Values.Where(n => !_groups.ContainsKey(n.Node.Id)).Select(n => (Item: (FlowItem)n.Node, n.Order))
            .Concat(_groupOrder.Select(g => (Item: (FlowItem)g.Key, Order: g.Value))).OrderBy(i => i.Order).Select(i => i.Item).ToList();
        foreach (var item in items)
        {
            (item.Parent?.Items ?? _chart.Items).Add(item);
            if (item is FlowNode node)
                _chart.Nodes.Add(node);
            else
                _chart.Groups.Add((FlowGroup)item);
        }
        if (_chart.Nodes.Count == 0 && _chart.Groups.Count == 0)
            throw new NotReadException("nothing to draw");

        FlowItem? Find(string id) => _groups.TryGetValue(id, out var group) ? group : _nodes.TryGetValue(id, out var node) ? node.Node : null;
        foreach (var (from, to, look) in _edges)
        {
            var (a, b) = (Find(from)!, Find(to)!);
            for (var around = a.Parent; around is not null; around = around.Parent)
                if (around == b)
                    throw new NotReadException("an edge between a subgraph and what is in it");
            for (var around = b.Parent; around is not null; around = around.Parent)
                if (around == a)
                    throw new NotReadException("an edge between a subgraph and what is in it");
            _chart.Edges.Add(new FlowEdge(a, b)
            {
                Line = look.Line,
                Start = look.Start,
                End = look.End,
                Length = look.Length,
                Label = look.Label,
                Style = _defaultLine,
            });
        }
        foreach (var (index, style) in _lines)
            if (index < _chart.Edges.Count)
                _chart.Edges[index].Style = _chart.Edges[index].Style.With(style);
        foreach (var (id, name) in _classed)
            foreach (var one in Names(name))
                Find(id)?.Classes.Add(one);
        foreach (var (id, style) in _styled)
            if (Find(id) is { } item)
                item.Own = item.Own.With(style);
        foreach (var item in items)
        {
            var look = item is FlowNode ? _classes.GetValueOrDefault("default", FlowStyle.Empty) : FlowStyle.Empty;
            foreach (var name in item.Classes)
                look = look.With(_classes.GetValueOrDefault(name, FlowStyle.Empty));
            item.Style = look.With(item.Own);
        }
        return _chart;
    }

    // ───────────────────────── Words ─────────────────────────

    private void Spaces()
    {
        while (_at < _text.Length && _text[_at] != '\n' && char.IsWhiteSpace(_text[_at]))
            _at++;
    }

    private void Separators()
    {
        while (_at < _text.Length && (char.IsWhiteSpace(_text[_at]) || _text[_at] == ';'))
            _at++;
    }

    private bool Take(string word)
    {
        if (string.CompareOrdinal(_text, _at, word, 0, word.Length) != 0)
            return false;
        _at += word.Length;
        return true;
    }

    /// <summary>What <paramref name="pattern"/> (which starts with \G) matches here, passed over; null when it doesn't.</summary>
    private Match? Take(Regex pattern)
    {
        var match = pattern.Match(_text, _at);
        if (!match.Success)
            return null;
        _at += match.Length;
        return match;
    }

    /// <summary>The rest of the statement: to the end of the line or a semicolon.</summary>
    private string Line()
    {
        var end = _text.AsSpan(_at).IndexOfAny('\n', ';');
        var line = end < 0 ? _text[_at..] : _text.Substring(_at, end);
        _at += line.Length;
        return line.Trim();
    }

    /// <summary>Passes over the rest of the line, semicolons in it included (an address may hold one).</summary>
    private void Rest() => _at = _text.IndexOf('\n', _at) is >= 0 and var end ? end : _text.Length;

    private static (string First, string Then) Two(string line)
    {
        // "A, B, C name": spaces after commas belong to the list.
        var match = FirstWord().Match(line);
        if (!match.Success)
            throw new NotReadException("a line is incomplete");
        return (match.Groups[1].Value, match.Groups[2].Value);
    }

    private static string[] Names(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static FlowDirection? Direction(string word) => word.Trim() switch
    {
        "TB" or "TD" or "v" => FlowDirection.Down,
        "BT" or "^" => FlowDirection.Up,
        "LR" or ">" => FlowDirection.Right,
        "RL" or "<" => FlowDirection.Left,
        _ => null,
    };

    // ───────────────────────── Styles and labels ─────────────────────────

    private static FlowStyle Style(string css)
    {
        var style = FlowStyle.Empty;
        foreach (var part in Declarations(css))
        {
            var colon = part.IndexOf(':');
            if (colon < 0)
                continue;
            var value = part[(colon + 1)..].Replace("!important", "", StringComparison.OrdinalIgnoreCase).Trim();
            style = part[..colon].Trim().ToLowerInvariant() switch
            {
                "fill" or "background" or "background-color" => style with { Fill = Color(value) ?? style.Fill },
                "stroke" or "border-color" => style with { Stroke = Color(value) ?? style.Stroke },
                "color" => style with { Color = Color(value) ?? style.Color },
                "stroke-width" => style with { StrokeWidth = Points(value) is { } width ? Math.Min(width, 12) : style.StrokeWidth },
                "stroke-dasharray" => style with { Dash = Dashes(value) },
                "font-weight" => style with { Bold = value is "bold" or "bolder" || (int.TryParse(value, out var weight) && weight >= 600) },
                "font-style" => style with { Italic = value is "italic" or "oblique" },
                "font-size" => style with { FontSize = Points(value) is { } size ? Math.Clamp(size, 5, 48) : style.FontSize },
                _ => style,
            };
        }
        return style;
    }

    /// <summary>Declarations are apart by commas; one in rgb(…) or after a backslash is part of the value.</summary>
    private static List<string> Declarations(string css)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        var depth = 0;
        for (var i = 0; i < css.Length; i++)
        {
            var c = css[i];
            if (c == '\\' && i + 1 < css.Length && css[i + 1] == ',')
            {
                part.Append(',');
                i++;
                continue;
            }
            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            if (c == ',' && depth <= 0)
            {
                parts.Add(part.ToString());
                part.Clear();
                continue;
            }
            part.Append(c);
        }
        parts.Add(part.ToString());
        return parts;
    }

    private static SKColor? Color(string value) =>
        value is "none" or "transparent" ? SKColors.Transparent
        : CssValues.Color(value) is { } hex && SKColor.TryParse(hex, out var color) ? color : null;

    /// <summary>"2px", "2" (pixels) or "2pt" in points.</summary>
    private static float? Points(string value)
    {
        var points = value.EndsWith("pt", StringComparison.OrdinalIgnoreCase);
        var number = value.TrimEnd('p', 'x', 't', 'P', 'X', 'T', ' ');
        return float.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var length) && length is >= 0 and <= 1_000 ? points ? length : length * 0.75f : null;
    }

    private static float[]? Dashes(string value)
    {
        var lengths = value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Take(8).Select(v => Points(v) ?? 0).ToList();
        if (lengths.Count == 0 || lengths.Sum() <= 0.5f)
            return null;
        return lengths.Count % 2 == 0 ? [.. lengths] : [.. lengths, .. lengths];
    }

    /// <summary>A label's runs from its text as written, with its quotes.</summary>
    private static List<FlowText> Label(string raw)
    {
        var text = raw.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
            text = text[1..^1];
        text = text.Trim();
        var markdown = text.Length >= 2 && text[0] == '`' && text[^1] == '`';
        if (markdown)
            text = MarkdownMarks(text[1..^1]);
        else
            text = text.Replace('\n', ' ').Replace("\\n", "\n", StringComparison.Ordinal);
        text = Icon().Replace(text, "");

        var runs = new List<FlowText>();
        var (bold, italic, underline, strike) = (0, 0, 0, 0);
        void Add(string piece)
        {
            piece = Entity().Replace(piece, m => WebUtility.HtmlDecode(char.IsAsciiDigit(m.Groups[1].Value[0]) ? $"&#{m.Groups[1].Value};" : $"&{m.Groups[1].Value};"));
            piece = WebUtility.HtmlDecode(piece);
            var lines = piece.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                    runs.Add(new FlowText("\n"));
                var clean = Controls().Replace(lines[i], " ");
                if (clean.Length > 0)
                    runs.Add(new FlowText(clean, bold > 0, italic > 0, underline > 0, strike > 0));
            }
        }
        var at = 0;
        foreach (Match tag in Tag().Matches(text))
        {
            Add(text[at..tag.Index]);
            at = tag.Index + tag.Length;
            var step = tag.Groups[1].Length > 0 ? -1 : 1;
            switch (tag.Groups[2].Value.ToLowerInvariant())
            {
                case "br" or "p" or "div" or "li" when step > 0 || tag.Groups[2].Value.Equals("br", StringComparison.OrdinalIgnoreCase):
                    if (runs.Count > 0)
                        runs.Add(new FlowText("\n"));
                    break;
                case "b" or "strong":
                    bold = Math.Max(0, bold + step);
                    break;
                case "i" or "em":
                    italic = Math.Max(0, italic + step);
                    break;
                case "u":
                    underline = Math.Max(0, underline + step);
                    break;
                case "s" or "del" or "strike":
                    strike = Math.Max(0, strike + step);
                    break;
            }
        }
        Add(text[at..]);
        while (runs.Count > 0 && string.IsNullOrWhiteSpace(runs[^1].Text))
            runs.RemoveAt(runs.Count - 1);
        while (runs.Count > 0 && string.IsNullOrWhiteSpace(runs[0].Text))
            runs.RemoveAt(0);
        return runs;
    }

    /// <summary>The marks of a Markdown string (**bold**, *italic*) as the tags they stand for.</summary>
    private static string MarkdownMarks(string text)
    {
        text = string.Join('\n', text.Split('\n').Select(line => line.Trim()));
        text = BoldMark().Replace(text, "<b>$2</b>");
        return ItalicMark().Replace(text, "<i>$2</i>");
    }

    private const RegexOptions Plain = RegexOptions.CultureInvariant;
    private const int Timeout = 1_000;

    [GeneratedRegex(@"\A\s*---[ \t]*\n(.*?)\n[ \t]*---[ \t]*(?=\n|\z)", Plain | RegexOptions.Singleline, Timeout)]
    private static partial Regex FrontMatter();

    [GeneratedRegex(@"^title:[ \t]*(.+)$", Plain | RegexOptions.Multiline, Timeout)]
    private static partial Regex FrontMatterTitle();

    [GeneratedRegex(@"%%\{.*?\}%%", Plain | RegexOptions.Singleline, Timeout)]
    private static partial Regex Directive();

    [GeneratedRegex(@"^[ \t]*%%[^\n]*$", Plain | RegexOptions.Multiline, Timeout)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\G(?:graph|flowchart(?:-elk)?)(?:[ \t]+(TB|TD|BT|LR|RL|[<>^v])(?=[ \t;\n]|\z)|(?=[ \t]*(?:[;\n]|\z)))", Plain, Timeout)]
    private static partial Regex Header();

    [GeneratedRegex(@"\G(?:(subgraph|direction|classDef|class|style|linkStyle|click)(?=[ \t])|(?<1>subgraph|end)(?=[ \t]*(?:[;\n]|\z))|(?<1>accTitle|accDescr)[ \t]*(?=[:{]))", Plain, Timeout)]
    private static partial Regex Keyword();

    /// <summary>A node's id: letters of any language, digits and signs; a dash only where no arrow can start.</summary>
    [GeneratedRegex(@"\G(?:[\p{L}\p{M}\p{N}_#$+!*?./\\']|-(?![->.xo]|\z))(?:[\p{L}\p{M}\p{N}_#$+!*?/\\']|\.(?!-)|-(?![->.]|\z))*", Plain, Timeout)]
    private static partial Regex NodeId();

    [GeneratedRegex(@"\G[\p{L}\p{N}_-]+(?:,[\p{L}\p{N}_-]+)*", Plain, Timeout)]
    private static partial Regex ClassName();

    [GeneratedRegex(@"\G([\p{L}\p{N}_-]+)@(?=[xo<]?(?:--|==|-\.|~~~))", Plain, Timeout)]
    private static partial Regex EdgeId();

    [GeneratedRegex(@"\G([xo<]?)(--+[-xo>]|==+[=xo>]|-?\.+-[xo>]?|~~~+)", Plain, Timeout)]
    private static partial Regex WholeEdge();

    [GeneratedRegex(@"\G([xo<]?)(--|==|-\.)", Plain, Timeout)]
    private static partial Regex EdgeStart();

    [GeneratedRegex(@"--+[-xo>]", Plain, Timeout)]
    private static partial Regex SolidEnd();

    [GeneratedRegex(@"==+[=xo>]", Plain, Timeout)]
    private static partial Regex ThickEnd();

    [GeneratedRegex(@"\.+-[xo>]?", Plain, Timeout)]
    private static partial Regex DottedEnd();

    [GeneratedRegex(@"\G([A-Za-z-]+)[ \t]*:[ \t]*(?:""([^""]*)""|(?<2>[^,}\n]*))", Plain, Timeout)]
    private static partial Regex Field();

    [GeneratedRegex(@"\A(\S+?)[ \t]*\[(.*)\]\z", Plain, Timeout)]
    private static partial Regex GroupHeader();

    [GeneratedRegex(@"\A(\S+(?:(?<=,)[ \t]*\S+)*)[ \t]+(\S.*)\z", Plain, Timeout)]
    private static partial Regex FirstWord();

    [GeneratedRegex(@"\Ainterpolate[ \t]+\S+[ \t]*", Plain, Timeout)]
    private static partial Regex Interpolation();

    [GeneratedRegex(@"\bfa[bklrsd]?:fa-[a-z0-9-]+[ \t]?", Plain, Timeout)]
    private static partial Regex Icon();

    [GeneratedRegex(@"#([0-9]{1,7}|[A-Za-z][A-Za-z0-9]{1,31});", Plain, Timeout)]
    private static partial Regex Entity();

    [GeneratedRegex(@"<(/?)([A-Za-z][A-Za-z0-9]*)(?:[ \t][^<>]*)?/?>", Plain, Timeout)]
    private static partial Regex Tag();

    [GeneratedRegex(@"[\p{Cc}\p{Zl}\p{Zp}]", Plain, Timeout)]
    private static partial Regex Controls();

    [GeneratedRegex(@"(\*\*|__)(?=\S)(.+?)(?<=\S)\1", Plain, Timeout)]
    private static partial Regex BoldMark();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])([*_])(?=\S)(.+?)(?<=\S)\1(?![\p{L}\p{N}])", Plain, Timeout)]
    private static partial Regex ItalicMark();
}
