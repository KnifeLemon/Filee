// Mermaid flowchart / graph: node shapes, link types and labels, subgraphs, classDef / class / style colours, and a
// layered layout with cycle-safe ranking and orthogonal edge routing.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Mermaid;

internal static class MermaidFlowchart
{
    /// <summary>Largest flowchart laid out in one diagram (the built-in Markdown diagram budget).</summary>
    public const int MaxNodes = 500;
    public const int MaxEdges = 1000;

    internal sealed class Diagram
    {
        internal required IReadOnlyCollection<Node> Nodes { get; init; }
        internal required IReadOnlyList<Edge> Edges { get; init; }
        internal required IReadOnlyList<Cluster> Clusters { get; init; }
        public required bool Horizontal { get; init; }
        public double Width { get; set; }
        public double Height { get; set; }

        public void Draw(MermaidCanvas canvas)
        {
            foreach (var cluster in Clusters)
            {
                var members = Nodes.Where(n => n.Cluster == cluster.Id).ToList();
                if (members.Count == 0)
                    continue;
                var x = members.Min(n => n.X) - 14;
                var y = members.Min(n => n.Y) - 24;
                var w = members.Max(n => n.X + n.W) - x + 14;
                var h = members.Max(n => n.Y + n.H) - y + 14;
                canvas.Frame(x, y, w, h, cluster.Title, MermaidPalette.ClusterFill, MermaidPalette.ClusterStroke);
            }
            DrawNodes(canvas, Nodes);
            foreach (var edge in Edges)
                DrawEdge(canvas, edge, Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal), Horizontal);
        }
    }

    internal sealed class Node
    {
        public required string Id { get; init; }
        public required string Label { get; set; }
        public string Shape { get; set; } = "rect";
        public string? Fill { get; set; }
        public string? Stroke { get; set; }
        public string? TextColor { get; set; }
        public string? Cluster { get; set; }
        public string? ClassName { get; set; }
        public double X, Y, W, H;
        public int Rank;
        public int Order;
        public List<string> Lines = [];
    }

    internal sealed record Edge(string From, string To, string Label, string Style, bool BackEdge = false);

    internal sealed class Cluster
    {
        public required string Id { get; init; }
        public string Title { get; init; } = "";
    }

    public static Diagram Build(MermaidSource source, CancellationToken ct)
    {
        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        var edges = new List<Edge>();
        var clusters = new List<Cluster>();
        var styles = new Dictionary<string, (string? Fill, string? Stroke, string? Color)>(StringComparer.OrdinalIgnoreCase);
        var clusterStack = new Stack<string>();
        var horizontal = source.Direction is "lr" or "rl";
        var reversed = source.Direction is "bt" or "rl";

        foreach (var raw in source.Lines)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var statement in Statements(raw))
            {
                var line = statement.Trim();
                if (line.Length == 0)
                    continue;
                if (line.StartsWith("subgraph", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = line["subgraph".Length..].Trim();
                    var parts = rest.Split('[');
                    var id = parts[0].Trim().Length > 0 ? parts[0].Trim() : $"cluster{clusters.Count + 1}";
                    var title = parts.Length > 1 && parts[1].EndsWith(']')
                        ? MermaidText.Label(parts[1][..^1]) : MermaidText.Decode(rest);
                    clusters.Add(new Cluster { Id = id, Title = title });
                    clusterStack.Push(id);
                    continue;
                }
                if (line.Equals("end", StringComparison.OrdinalIgnoreCase))
                {
                    if (clusterStack.Count > 0)
                        clusterStack.Pop();
                    continue;
                }
                if (line.StartsWith("direction ", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (line.StartsWith("classDef ", StringComparison.OrdinalIgnoreCase))
                {
                    ParseClassDef(line["classDef ".Length..], styles);
                    continue;
                }
                if (line.StartsWith("class ", StringComparison.OrdinalIgnoreCase))
                {
                    ParseClass(line["class ".Length..], nodes, styles);
                    continue;
                }
                if (line.StartsWith("style ", StringComparison.OrdinalIgnoreCase))
                {
                    ParseStyle(line["style ".Length..], nodes);
                    continue;
                }
                if (line.StartsWith("linkStyle ", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("click ", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("%%", StringComparison.Ordinal))
                    continue;

                ParseChain(line, nodes, edges, clusterStack.Count > 0 ? clusterStack.Peek() : null);
            }
        }

        if (nodes.Count == 0)
            throw new ConversionRefusedException("error.mermaid_empty");
        if (nodes.Count > MaxNodes || edges.Count > MaxEdges)
            throw new ConversionRefusedException("error.mermaid_too_large", $"{MaxNodes} nodes / {MaxEdges} links");

        foreach (var node in nodes.Values.Where(n => n.ClassName is not null))
        {
            if (!styles.TryGetValue(node.ClassName!, out var style))
                continue;
            node.Fill ??= style.Fill;
            node.Stroke ??= style.Stroke;
            node.TextColor ??= style.Color;
        }

        var diagram = new Diagram
        {
            Nodes = nodes.Values,
            Edges = edges,
            Clusters = clusters,
            Horizontal = horizontal,
        };
        Layout(diagram, nodes, edges, horizontal, reversed, ct);
        return diagram;
    }

    private static IEnumerable<string> Statements(string line)
    {
        var quoted = false;
        var start = 0;
        var depth = 0;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"' && (i == 0 || line[i - 1] != '\\'))
                quoted = !quoted;
            if (quoted)
                continue;
            if (c is '[' or '(' or '{')
                depth++;
            else if (c is ']' or ')' or '}')
                depth = Math.Max(0, depth - 1);
            else if (c == ';' && depth == 0)
            {
                yield return line[start..i];
                start = i + 1;
            }
        }
        yield return line[start..];
    }

    private static void ParseClassDef(string raw, Dictionary<string, (string? Fill, string? Stroke, string? Color)> styles)
    {
        var parts = raw.Split(',');
        if (parts.Length == 0)
            return;
        var name = parts[0].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (name is null)
            return;
        string? fill = null, stroke = null, color = null;
        foreach (var part in raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1))
        {
            var kv = part.Split(':', 2);
            if (kv.Length != 2)
                continue;
            var value = kv[1].Trim();
            switch (kv[0].Trim().ToLowerInvariant())
            {
                case "fill": fill = value; break;
                case "stroke": stroke = value; break;
                case "color": color = value; break;
            }
        }
        styles[name] = (fill, stroke, color);
    }

    private static void ParseClass(string raw, Dictionary<string, Node> nodes,
        Dictionary<string, (string? Fill, string? Stroke, string? Color)> styles)
    {
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return;
        var className = parts[^1];
        if (!styles.TryGetValue(className, out var style))
            return;
        foreach (var id in string.Join(' ', parts[..^1]).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (nodes.TryGetValue(id, out var node))
            {
                node.Fill ??= style.Fill;
                node.Stroke ??= style.Stroke;
                node.TextColor ??= style.Color;
            }
        }
    }

    private static void ParseStyle(string raw, Dictionary<string, Node> nodes)
    {
        var parts = raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return;
        var id = parts[0];
        if (!nodes.TryGetValue(id, out var node))
            return;
        foreach (var part in parts.Skip(1))
        {
            var kv = part.Split(':', 2);
            if (kv.Length != 2)
                continue;
            var value = kv[1].Trim();
            switch (kv[0].Trim().ToLowerInvariant())
            {
                case "fill": node.Fill = value; break;
                case "stroke": node.Stroke = value; break;
                case "color": node.TextColor = value; break;
            }
        }
    }

    private static void ParseChain(string line, Dictionary<string, Node> nodes, List<Edge> edges, string? cluster)
    {
        var segments = SplitChain(line);
        if (segments.Count == 0)
            return;
        var fromIds = Expand(segments[0].Text, nodes, cluster);
        for (var i = 1; i < segments.Count; i++)
        {
            var segment = segments[i];
            var toIds = Expand(segment.Text, nodes, cluster);
            if (segment.Arrow.Length == 0)
                continue;
            var style = segment.Arrow switch
            {
                var a when a.Contains("-.", StringComparison.Ordinal) || a.Contains('~') => "dotted",
                var a when a.Contains("==", StringComparison.Ordinal) => "thick",
                _ => "solid",
            };
            var arrow = segment.Arrow.Contains("---", StringComparison.Ordinal)
                        || segment.Arrow.Contains("===", StringComparison.Ordinal)
                        || segment.Arrow.Contains("-.", StringComparison.Ordinal) && !segment.Arrow.EndsWith('>')
                        || segment.Arrow == "==" || segment.Arrow == "~~"
                        || segment.Arrow.StartsWith("<--", StringComparison.Ordinal) && !segment.Arrow.EndsWith('>')
                        || segment.Arrow.StartsWith("x--", StringComparison.Ordinal)
                        || segment.Arrow.StartsWith("o--", StringComparison.Ordinal)
                ? "none"
                : segment.Arrow.StartsWith('<') ? "both" : "end";
            var label = MermaidText.Label(segment.Label);
            foreach (var from in fromIds)
                foreach (var to in toIds)
                    edges.Add(new Edge(from, to, label, style + ":" + arrow));
            fromIds = toIds;
        }
    }

    private static List<string> Expand(string token, Dictionary<string, Node> nodes, string? cluster)
    {
        var parts = SplitAmpersand(token);
        if (parts.Count == 0)
            return [EnsureNode(token, nodes, cluster)];
        return parts.Select(p => EnsureNode(p, nodes, cluster)).ToList();
    }

    private static List<string> SplitAmpersand(string text)
    {
        var result = new List<string>();
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
                quoted = !quoted;
            if (quoted)
                continue;
            if (c is '[' or '(' or '{')
                depth++;
            else if (c is ']' or ')' or '}')
                depth = Math.Max(0, depth - 1);
            else if (c == '&' && depth == 0)
            {
                var piece = text[start..i].Trim();
                if (piece.Length > 0)
                    result.Add(piece);
                start = i + 1;
            }
        }
        var last = text[start..].Trim();
        if (last.Length > 0)
            result.Add(last);
        return result;
    }

    internal sealed record Segment(string Text, string Arrow = "", string Label = "");

    /// <summary>Splits a chain like A[One] --&gt;|yes| B(Two) into its node and arrow segments.</summary>
    private static List<Segment> SplitChain(string line)
    {
        var result = new List<Segment>();
        var current = new StringBuilder();
        var pendingArrow = "";
        var pendingLabel = "";
        var quoted = false;
        var i = 0;
        while (i < line.Length)
        {
            var c = line[i];
            if (c == '"' && (i == 0 || line[i - 1] != '\\'))
            {
                quoted = !quoted;
                current.Append(c);
                i++;
                continue;
            }
            if (!quoted && InBracket(current.ToString()))
            {
                current.Append(c);
                i++;
                continue;
            }
            if (!quoted && (c == '|' || c == '-' || c == '=' || c == '~'))
            {
                if (c == '|' && pendingArrow.Length > 0)
                {
                    var end = line.IndexOf('|', i + 1);
                    if (end > i)
                    {
                        pendingLabel = line[(i + 1)..end];
                        i = end + 1;
                        continue;
                    }
                }
                var arrow = MatchArrow(line, i);
                if (arrow.Length > 0)
                {
                    result.Add(new Segment(current.ToString().Trim(), pendingArrow, pendingLabel));
                    current.Clear();
                    pendingArrow = arrow;
                    pendingLabel = "";
                    i += arrow.Length;
                    // Inline label form: -- text -->
                    if (i < line.Length && line[i] == ' ')
                    {
                        var nextArrow = FindNextArrow(line, i + 1);
                        if (nextArrow > i + 1 && !line[i..nextArrow].Contains('|'))
                        {
                            pendingLabel = line[(i + 1)..nextArrow].Trim();
                            i = nextArrow;
                        }
                    }
                    continue;
                }
            }
            current.Append(c);
            i++;
        }
        result.Add(new Segment(current.ToString().Trim(), pendingArrow, pendingLabel));
        return result;
    }

    private static bool InBracket(string s)
    {
        var depth = 0;
        var quoted = false;
        foreach (var c in s)
        {
            if (c == '"' && !quoted) { quoted = true; continue; }
            if (c == '"' && quoted) { quoted = false; continue; }
            if (quoted)
                continue;
            if (c is '[' or '(' or '{')
                depth++;
            else if (c is ']' or ')' or '}')
                depth = Math.Max(0, depth - 1);
        }
        return depth > 0;
    }

    private static readonly string[] Arrows =
    [
        "<-->", "--->", "---", "-->", "-.->", "-.-", "<==>", "==>", "===", "==",
        "--o", "--x", "<-.->", "~>", "~~", "--",
    ];

    private static string MatchArrow(string line, int i)
    {
        foreach (var arrow in Arrows)
            if (i + arrow.Length <= line.Length && string.CompareOrdinal(line, i, arrow, 0, arrow.Length) == 0)
                return arrow;
        return "";
    }

    private static int FindNextArrow(string line, int from)
    {
        for (var i = from; i < line.Length; i++)
        {
            var arrow = MatchArrow(line, i);
            if (arrow.Length > 0)
                return i;
        }
        return -1;
    }

    private static string EnsureNode(string token, Dictionary<string, Node> nodes, string? cluster)
    {
        token = token.Trim();
        if (token.Length == 0)
            return "node";
        var (id, label, shape, className) = ParseNode(token);
        if (!nodes.TryGetValue(id, out var node))
        {
            node = new Node { Id = id, Label = label, Shape = shape, Cluster = cluster, ClassName = className };
            var maxWidth = shape is "circle" or "doublecircle" ? 110 : 170;
            node.Lines = MermaidText.Wrap(label, maxWidth, MermaidText.FontSize, maxLines: 8);
            var textWidth = node.Lines.Count > 0 ? node.Lines.Max(l => MermaidText.Width(l)) : 30;
            node.W = Math.Max(shape is "circle" or "doublecircle" ? 64 : 56, Math.Min(maxWidth + 24, textWidth + 28));
            node.H = Math.Max(shape is "circle" or "doublecircle" ? node.W : 38, node.Lines.Count * 19 + 16);
            nodes[id] = node;
        }
        else
        {
            if (cluster is not null)
                node.Cluster ??= cluster;
            if (node.Label == node.Id && label != id)
            {
                // An edge named the node before its shape / label was defined.
                var maxWidth = node.Shape is "circle" or "doublecircle" ? 110 : 170;
                node.Lines = MermaidText.Wrap(label, maxWidth, MermaidText.FontSize, maxLines: 8);
                var textWidth = node.Lines.Count > 0 ? node.Lines.Max(l => MermaidText.Width(l)) : 30;
                node.W = Math.Max(shape is "circle" or "doublecircle" ? 64 : 56, Math.Min(maxWidth + 24, textWidth + 28));
                node.H = Math.Max(shape is "circle" or "doublecircle" ? node.W : 38, node.Lines.Count * 19 + 16);
                node.Label = label;
                node.Shape = shape;
            }
        }
        return id;
    }

    private static (string Id, string Label, string Shape, string? ClassName) ParseNode(string token)
    {
        string? className = null;
        var classAt = token.LastIndexOf(":::", StringComparison.Ordinal);
        if (classAt > 0)
        {
            var suffix = token[(classAt + 3)..];
            if (suffix.Length > 0 && suffix.All(c => char.IsLetterOrDigit(c) || c is '_' or '-'))
            {
                className = suffix;
                token = token[..classAt].TrimEnd();
            }
        }
        if (token.Length >= 2 && token[0] == '-' && token[^1] == '-' && char.IsLetter(token[1]))
            return ($"ellipse{token.GetHashCode(StringComparison.Ordinal) & 0xffff:x}", MermaidText.Decode(token[1..^1]), "ellipse", className);
        var i = 0;
        while (i < token.Length && (char.IsLetterOrDigit(token[i]) || token[i] is '_' or '.' or '$'
            || token[i] == '-' && i + 1 < token.Length && char.IsLetterOrDigit(token[i + 1])))
            i++;
        // A bare id may have spaces before a shape delimiter; only keep the id when it isn't a label-only statement.
        var rawId = token[..i].Trim();
        if (i == token.Length || i == 0)
            return (rawId.Length > 0 ? rawId : token, MermaidText.Decode(rawId.Length > 0 ? rawId : token), "rect", className);

        var id = rawId.Length > 0 ? rawId : $"n{token.GetHashCode(StringComparison.Ordinal) & 0xffff:x}";
        var rest = token[i..].TrimStart();
        (string Shape, string Inner)? found = null;
        (string Open, string Close, string Shape)[] pairs =
        [
            ("(((", ")))", "doublecircle"), ("[[", "]]", "subroutine"), ("[(", ")]", "cylinder"),
            ("([", "])", "stadium"), ("((", "))", "circle"), ("{{", "}}", "hexagon"),
            ("[/", "/]", "parallelogram"), ("[\\", "\\]", "parallelogram-alt"),
            ("[", "]", "rect"), ("(", ")", "round"), ("{", "}", "diamond"), (">", "]", "asym"),
        ];
        foreach (var (open, close, shape) in pairs)
        {
            if (rest.StartsWith(open, StringComparison.Ordinal) && rest.EndsWith(close, StringComparison.Ordinal)
                && rest.Length >= open.Length + close.Length)
            {
                found = (shape, rest[open.Length..^close.Length]);
                break;
            }
        }
        if (found is null && rest.Length >= 2 && rest[0] == '-' && rest[^1] == '-')
            found = ("ellipse", rest[1..^1]);
        if (found is null)
            return (id, MermaidText.Decode(token), "rect", className);

        var inner = found.Value.Inner;
        // Mermaid vertex properties: [|key:value|Label|]
        if (inner.StartsWith('|'))
        {
            var next = inner.IndexOf('|', 1);
            if (next >= 0 && inner.EndsWith('|'))
                inner = inner[(next + 1)..^1];
        }
        return (id, MermaidText.Label(inner), found.Value.Shape, className);
    }

    private static void Layout(Diagram diagram, Dictionary<string, Node> nodes, List<Edge> edges,
        bool horizontal, bool reversed, CancellationToken ct)
    {
        var byRank = Rank(nodes, edges);
        ct.ThrowIfCancellationRequested();
        Order(nodes, edges, byRank);
        ct.ThrowIfCancellationRequested();

        var rankGap = horizontal ? 72 : 56;
        var nodeGap = horizontal ? 30 : 40;
        var cross = 0.0;
        foreach (var rank in byRank)
        {
            // Extra room for subgraph frames drawn around nodes of this rank.
            var clusterPad = rank.Any(n => n.Cluster is not null) ? 24 : 0;
            var main = horizontal ? rank.Max(n => n.W) : rank.Max(n => n.H);
            var total = rank.Sum(n => horizontal ? n.H : n.W) + nodeGap * Math.Max(0, rank.Count - 1);
            var start = cross + (main + clusterPad * 2 - total) / 2;
            var cursor = start;
            foreach (var node in rank)
            {
                if (horizontal)
                {
                    node.X = cross + clusterPad;
                    node.Y = cursor;
                    cursor += node.H + nodeGap;
                }
                else
                {
                    node.X = cursor;
                    node.Y = cross + clusterPad;
                    cursor += node.W + nodeGap;
                }
            }
            cross += main + rankGap + clusterPad * 2;
        }
        if (reversed && horizontal)
        {
            var span = Math.Max(200, nodes.Values.Max(n => n.X + n.W)) + 40;
            foreach (var n in nodes.Values)
                n.X = span - (n.X + n.W);
        }
        else if (reversed)
        {
            var span = Math.Max(200, nodes.Values.Max(n => n.Y + n.H)) + 40;
            foreach (var n in nodes.Values)
                n.Y = span - (n.Y + n.H);
        }
        // Shift everything into the canvas with room for cluster frames and edge routes.
        var minX = nodes.Values.Min(n => n.X);
        var minY = nodes.Values.Min(n => n.Y);
        var maxX = nodes.Values.Max(n => n.X + n.W);
        var maxY = nodes.Values.Max(n => n.Y + n.H);
        var shiftX = Math.Max(0, MermaidCanvas.Margin + 24 - minX);
        var shiftY = Math.Max(0, MermaidCanvas.Margin + 24 - minY);
        foreach (var n in nodes.Values)
        {
            n.X += shiftX;
            n.Y += shiftY;
        }
        var hasOuterEdge = edges.Any(e => e.BackEdge
            || nodes.TryGetValue(e.From, out var a) && nodes.TryGetValue(e.To, out var b) && b.Rank > a.Rank + 1);
        var width = maxX + shiftX + MermaidCanvas.Margin + (hasOuterEdge ? 42 : 40);
        var height = maxY + shiftY + MermaidCanvas.Margin + (hasOuterEdge ? 42 : 40);
        foreach (var cluster in diagram.Clusters)
        {
            var members = nodes.Values.Where(n => n.Cluster == cluster.Id).ToList();
            if (members.Count == 0)
                continue;
            width = Math.Max(width, members.Max(n => n.X + n.W) + MermaidCanvas.Margin + 14);
            height = Math.Max(height, members.Max(n => n.Y + n.H) + MermaidCanvas.Margin + 14);
        }
        diagram.Width = width;
        diagram.Height = height;
    }

    private static List<List<Node>> Rank(Dictionary<string, Node> nodes, List<Edge> edges)
    {
        // Break cycles with a DFS before ranking so every node has a rank from the remaining DAG.
        var adjacency = nodes.Keys.ToDictionary(k => k, _ => new List<Edge>(), StringComparer.Ordinal);
        foreach (var edge in edges)
            if (adjacency.ContainsKey(edge.From) && nodes.ContainsKey(edge.To))
                adjacency[edge.From].Add(edge);
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var backEdges = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
        void Visit(string id)
        {
            state[id] = 1;
            foreach (var edge in adjacency[id])
            {
                if (state.GetValueOrDefault(edge.To) == 1)
                    backEdges.Add(edge);
                else if (state.GetValueOrDefault(edge.To) == 0)
                    Visit(edge.To);
            }
            state[id] = 2;
        }
        foreach (var id in nodes.Keys)
            if (state.GetValueOrDefault(id) == 0)
                Visit(id);
        for (var i = 0; i < edges.Count; i++)
            if (backEdges.Contains(edges[i]))
                edges[i] = edges[i] with { BackEdge = true };

        var outgoing = nodes.Keys.ToDictionary(k => k, _ => new List<string>(), StringComparer.Ordinal);
        var indegree = nodes.Keys.ToDictionary(k => k, _ => 0, StringComparer.Ordinal);
        foreach (var edge in edges.Where(e => !e.BackEdge))
        {
            outgoing[edge.From].Add(edge.To);
            indegree[edge.To]++;
        }
        var queue = new Queue<string>(indegree.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        var done = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!done.Add(id))
                continue;
            foreach (var next in outgoing[id])
            {
                nodes[next].Rank = Math.Max(nodes[next].Rank, nodes[id].Rank + 1);
                if (--indegree[next] == 0)
                    queue.Enqueue(next);
            }
        }
        return nodes.Values.GroupBy(n => n.Rank).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
    }

    private static void Order(Dictionary<string, Node> nodes, List<Edge> edges, List<List<Node>> ranks)
    {
        for (var rank = 1; rank < ranks.Count; rank++)
        {
            foreach (var node in ranks[rank])
            {
                var parents = edges.Where(e => e.To == node.Id && nodes[e.From].Rank < node.Rank)
                    .Select(e => nodes[e.From].Order).ToList();
                node.Order = parents.Count > 0 ? (int)Math.Round(parents.Average()) : node.Order;
            }
            var i = 0;
            foreach (var node in ranks[rank].OrderBy(n => n.Order))
                node.Order = i++;
        }
        for (var rank = ranks.Count - 2; rank >= 0; rank--)
        {
            foreach (var node in ranks[rank])
            {
                var children = edges.Where(e => e.From == node.Id && nodes[e.To].Rank > node.Rank)
                    .Select(e => nodes[e.To].Order).ToList();
                if (children.Count > 0)
                    node.Order = (int)Math.Round(children.Average());
            }
            var i = 0;
            foreach (var node in ranks[rank].OrderBy(n => n.Order))
                node.Order = i++;
        }
        foreach (var rank in ranks)
            rank.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    private static void DrawNodes(MermaidCanvas canvas, IEnumerable<Node> nodes)
    {
        foreach (var node in nodes)
        {
            var fill = ValidColour(node.Fill) ?? MermaidPalette.PrimaryFill;
            var stroke = ValidColour(node.Stroke) ?? MermaidPalette.PrimaryStroke;
            var color = ValidColour(node.TextColor) ?? MermaidPalette.Text;
            var (x, y, w, h) = (node.X, node.Y, node.W, node.H);
            switch (node.Shape)
            {
                case "round": canvas.Rect(x, y, w, h, fill, stroke, radius: 8); break;
                case "stadium": canvas.Rect(x, y, w, h, fill, stroke, radius: Math.Min(w, h) / 2); break;
                case "subroutine":
                    canvas.Rect(x, y, w, h, fill, stroke);
                    canvas.Line(x + 8, y, x + 8, y + h, stroke);
                    canvas.Line(x + w - 8, y, x + w - 8, y + h, stroke);
                    break;
                case "cylinder":
                    canvas.Path($"M {N(x)} {N(y + 10)} A {N(w / 2)} 10 0 0 1 {N(x + w)} {N(y + 10)} L {N(x + w)} {N(y + h - 10)} A {N(w / 2)} 10 0 0 1 {N(x)} {N(y + h - 10)} Z",
                        stroke, 1.2, fill: fill);
                    canvas.Ellipse(x + w / 2, y + 10, w / 2, 10, fill, stroke);
                    break;
                case "circle":
                case "doublecircle":
                    var r = Math.Min(w, h) / 2;
                    canvas.Ellipse(x + w / 2, y + h / 2, r, r, fill, stroke);
                    if (node.Shape == "doublecircle")
                        canvas.Ellipse(x + w / 2, y + h / 2, Math.Max(2, r - 5), Math.Max(2, r - 5), "none", stroke);
                    break;
                case "ellipse": canvas.Ellipse(x + w / 2, y + h / 2, w / 2, h / 2, fill, stroke); break;
                case "diamond":
                    canvas.Polygon([(x + w / 2, y), (x + w, y + h / 2), (x + w / 2, y + h), (x, y + h / 2)], fill, stroke);
                    break;
                case "hexagon":
                    canvas.Polygon([(x + 14, y), (x + w - 14, y), (x + w, y + h / 2), (x + w - 14, y + h),
                        (x + 14, y + h), (x, y + h / 2)], fill, stroke);
                    break;
                case "asym":
                    canvas.Polygon([(x, y), (x + w - 16, y), (x + w, y + h), (x, y + h)], fill, stroke);
                    break;
                case "parallelogram":
                    canvas.Polygon([(x + 16, y), (x + w, y), (x + w - 16, y + h), (x, y + h)], fill, stroke);
                    break;
                case "parallelogram-alt":
                    canvas.Polygon([(x, y), (x + w - 16, y), (x + w, y + h), (x + 16, y + h)], fill, stroke);
                    break;
                default: canvas.Rect(x, y, w, h, fill, stroke); break;
            }
            var top = y + (h - node.Lines.Count * 19) / 2;
            canvas.CenteredLines(x + w / 2, top, node.Lines, MermaidText.FontSize, color: color);
        }
    }

    private static void DrawEdge(MermaidCanvas canvas, Edge edge, Dictionary<string, Node> nodes, bool horizontal)
    {
        if (!nodes.TryGetValue(edge.From, out var a) || !nodes.TryGetValue(edge.To, out var b))
            return;
        var parts = edge.Style.Split(':');
        var dashed = parts[0] == "dotted";
        var arrow = parts.Length > 1 ? parts[1] : "end";
        var color = MermaidPalette.Line;
        var width = parts[0] == "thick" ? 3 : 1.6;
        var points = Route(a, b, horizontal, nodes.Values, edge.BackEdge);
        var head = parts[0] == "thick" ? 11 : 9;
        canvas.Arrow(points, color, width, dashed, endArrow: arrow is "end" or "both",
            startArrow: arrow == "both", head: head);
        if (edge.Label.Length > 0 && points.Count >= 3)
        {
            (double X, double Y) mid = ((points[1].X + points[2].X) / 2, (points[1].Y + points[2].Y) / 2);
            canvas.LabelBox(mid.X, mid.Y, edge.Label);
        }
    }

    private static List<(double X, double Y)> Route(Node a, Node b, bool horizontal, IEnumerable<Node> all, bool backEdge)
    {
        (double X, double Y) ac = (a.X + a.W / 2, a.Y + a.H / 2);
        (double X, double Y) bc = (b.X + b.W / 2, b.Y + b.H / 2);
        if (a.Rank < b.Rank && b.Rank > a.Rank + 1)
        {
            // An edge skipping a whole rank would cross the boxes between; take it around the outside.
            if (horizontal)
            {
                var y = all.Max(n => n.Y + n.H) + 14;
                return [(ac.X, a.Y + a.H), (ac.X, y), (bc.X, y), (bc.X, b.Y + b.H)];
            }
            var x = all.Max(n => n.X + n.W) + 14;
            return [(a.X + a.W, ac.Y), (x, ac.Y), (x, bc.Y), (b.X + b.W, bc.Y)];
        }
        if (a.Rank < b.Rank)
        {
            if (horizontal)
            {
                (double X, double Y) start = (a.X + a.W, ac.Y);
                (double X, double Y) end = (b.X, bc.Y);
                (double X, double Y) mid = ((start.X + end.X) / 2, start.Y);
                return [start, mid, (mid.X, end.Y), end];
            }
            (double X, double Y) s = (ac.X, a.Y + a.H);
            (double X, double Y) e = (bc.X, b.Y);
            (double X, double Y) m = (s.X, (s.Y + e.Y) / 2);
            return [s, m, (e.X, m.Y), e];
        }
        if (backEdge || a.Rank > b.Rank)
        {
            // Back edge: route around the outside of the whole drawing, never through boxes.
            if (horizontal)
            {
                var y = all.Max(n => n.Y + n.H) + 14;
                return [(ac.X, a.Y + a.H), (ac.X, y), (bc.X, y), (bc.X, b.Y + b.H)];
            }
            var x = all.Max(n => n.X + n.W) + 14;
            return [(a.X + a.W, ac.Y), (x, ac.Y), (x, bc.Y), (b.X + b.W, bc.Y)];
        }
        // Same rank: go round the outside.
        if (horizontal)
        {
            var y = Math.Min(a.Y, b.Y) - 14;
            return [(ac.X, a.Y), (ac.X, y), (bc.X, y), (bc.X, b.Y)];
        }
        var x2 = Math.Min(a.X, b.X) - 14;
        return [(a.X, ac.Y), (x2, ac.Y), (x2, bc.Y), (b.X, bc.Y)];
    }

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string? ValidColour(string? raw) =>
        raw is not null && (raw.StartsWith('#') || !raw.Contains(';') && !raw.Contains('"'))
            ? raw : null;
}
