// Mermaid classDiagram: classes with members, UML inheritance / composition / aggregation / association / dependency
// edges, manual "Class : member" lines, and a simple layered layout.

using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Mermaid;

internal static class MermaidClass
{
    internal sealed class ClassBox
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public List<string> Members { get; } = [];
        public double X, Y, W, H;
        public int Rank;
    }

    internal sealed record Relation(string From, string To, string Kind, string Label, bool Reverse);

    internal sealed class Diagram
    {
        internal required IReadOnlyList<ClassBox> Classes { get; init; }
        internal required IReadOnlyList<Relation> Relations { get; init; }
        public required bool Horizontal { get; init; }
        public double Width { get; set; }
        public double Height { get; set; }

        public void Draw(MermaidCanvas canvas)
        {
            var byId = Classes.ToDictionary(c => c.Id, StringComparer.Ordinal);
            foreach (var r in Relations)
            {
                if (!byId.TryGetValue(r.From, out var a) || !byId.TryGetValue(r.To, out var b))
                    continue;
                (double X, double Y) p1 = r.Reverse ? (a.X + a.W / 2, a.Y) : (a.X + a.W / 2, a.Y + a.H);
                (double X, double Y) p2 = r.Reverse ? (b.X + b.W / 2, b.Y + b.H) : (b.X + b.W / 2, b.Y);
                if (Horizontal)
                {
                    p1 = r.Reverse ? (a.X, a.Y + a.H / 2) : (a.X + a.W, a.Y + a.H / 2);
                    p2 = r.Reverse ? (b.X + b.W, b.Y + b.H / 2) : (b.X, b.Y + b.H / 2);
                }
                var points = Horizontal
                    ? new List<(double X, double Y)> { p1, ((p1.X + p2.X) / 2, p1.Y), ((p1.X + p2.X) / 2, p2.Y), p2 }
                    : new List<(double X, double Y)> { p1, (p1.X, (p1.Y + p2.Y) / 2), (p2.X, (p1.Y + p2.Y) / 2), p2 };
                (double X, double Y) mid = points[^2];
                var dashed = r.Kind.Contains("..", StringComparison.Ordinal);
                canvas.Arrow(points, MermaidPalette.Line, 1.6, dashed,
                    endArrow: r.Kind.Contains('>'), startArrow: r.Kind.Contains('<'));
                if (r.Kind.Contains('*', StringComparison.Ordinal) || r.Kind.Contains('o', StringComparison.Ordinal))
                {
                    var cx = r.Kind.Contains('*', StringComparison.Ordinal) ? p1.X : p2.X;
                    var cy = r.Kind.Contains('*', StringComparison.Ordinal) ? p1.Y : p2.Y;
                    canvas.Ellipse(cx, cy, 5, 5, r.Kind.Contains('*') ? MermaidPalette.Line : "#ffffff", MermaidPalette.Line);
                }
                if (r.Label.Length > 0)
                    canvas.LabelBox(mid.X, mid.Y, r.Label);
            }
            foreach (var c in Classes)
            {
                canvas.Rect(c.X, c.Y, c.W, c.H, "#ffffff", MermaidPalette.PrimaryStroke, radius: 2);
                canvas.Rect(c.X, c.Y, c.W, 32, MermaidPalette.PrimaryFill, MermaidPalette.PrimaryStroke, radius: 2);
                canvas.Text(c.X + c.W / 2, c.Y + 6, c.Label, MermaidText.FontSize, bold: true);
                for (var i = 0; i < c.Members.Count; i++)
                    canvas.Text(c.X + 10, c.Y + 36 + i * 18, c.Members[i], MermaidText.SmallSize,
                        color: MermaidPalette.Text, align: "start");
            }
        }
    }

    public static Diagram Build(MermaidSource source, CancellationToken ct)
    {
        var classes = new Dictionary<string, ClassBox>(StringComparer.Ordinal);
        var relations = new List<Relation>();
        var inBlock = false;
        ClassBox? current = null;

        foreach (var raw in source.Lines)
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (inBlock)
            {
                if (line == "}")
                {
                    inBlock = false;
                    current = null;
                }
                else if (current is not null && line.Length > 0)
                    current.Members.Add(MermaidText.Decode(line));
                continue;
            }
            if (line.StartsWith("class ", StringComparison.OrdinalIgnoreCase))
            {
                var rest = line["class ".Length..].Trim();
                var open = rest.IndexOf('{');
                var name = (open >= 0 ? rest[..open] : rest).Trim();
                var label = name;
                var bracket = name.IndexOf('[');
                if (bracket > 0 && name.EndsWith(']'))
                {
                    label = MermaidText.Label(name[(bracket + 1)..^1]);
                    name = name[..bracket].Trim();
                }
                var box = Ensure(classes, name, label);
                if (open >= 0)
                {
                    inBlock = !rest[open..].Contains('}');
                    current = box;
                }
                continue;
            }
            if (line.StartsWith("click ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("cssClass ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("link ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("direction ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("note ", StringComparison.OrdinalIgnoreCase))
                continue;
            var colon = line.IndexOf(':');
            if (colon > 0)
            {
                var lhs = line[..colon].Trim();
                var rhs = MermaidText.Decode(line[(colon + 1)..]);
                if (classes.ContainsKey(lhs) || !HasRelation(line))
                {
                    Ensure(classes, lhs, lhs).Members.Add(rhs);
                    continue;
                }
            }
            if (TryRelation(line, out var rel))
                relations.Add(rel!);
        }

        if (classes.Count == 0)
            throw new ConversionRefusedException("error.mermaid_empty");

        var horizontal = source.Direction is "lr" or "rl";
        var reversed = source.Direction is "rl" or "bt";
        Layout(classes.Values, relations, horizontal, reversed);
        return new Diagram
        {
            Classes = classes.Values.ToList(),
            Relations = relations,
            Horizontal = horizontal,
            Width = classes.Values.Max(c => c.X + c.W) + MermaidCanvas.Margin,
            Height = classes.Values.Max(c => c.Y + c.H) + MermaidCanvas.Margin,
        };
    }

    private static bool HasRelation(string line) => RelationOps.Any(line.Contains);

    private static readonly string[] RelationOps =
    [
        "<|--", "<|..", "*--", "o--", "}o--", "||--", "-->", "..>", "--", "..",
    ];

    private static bool TryRelation(string line, out Relation? relation)
    {
        relation = null;
        string? op = null;
        var at = -1;
        foreach (var candidate in RelationOps)
        {
            var index = line.IndexOf(candidate, StringComparison.Ordinal);
            if (index > 0 && (at < 0 || index < at))
            {
                at = index;
                op = candidate;
            }
        }
        if (op is null || at < 0)
            return false;
        var left = StripCardinality(line[..at]);
        var rightPart = line[(at + op.Length)..];
        var label = "";
        var colon = rightPart.IndexOf(':');
        if (colon >= 0)
        {
            label = MermaidText.Decode(rightPart[(colon + 1)..]);
            rightPart = rightPart[..colon];
        }
        var right = StripCardinality(rightPart);
        if (left.Length == 0 || right.Length == 0)
            return false;
        relation = new Relation(left, right, op, label, op.StartsWith('<'));
        return true;
    }

    private static string StripCardinality(string text)
    {
        var s = text.Trim();
        // Remove quoted cardinalities, then any trailing cardinality punctuation.
        while (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            if (end < 0)
                break;
            s = s[(end + 1)..].Trim();
        }
        var id = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return id.Trim('}', '|', 'o', '*', '"');
    }

    private static ClassBox Ensure(Dictionary<string, ClassBox> classes, string id, string label)
    {
        if (!classes.TryGetValue(id, out var box))
        {
            box = new ClassBox { Id = id, Label = label };
            classes[id] = box;
        }
        return box;
    }

    private static void Layout(IEnumerable<ClassBox> classes, IReadOnlyList<Relation> relations,
        bool horizontal, bool reversed)
    {
        var list = classes.ToList();
        foreach (var c in list)
        {
            c.W = Math.Max(140, Math.Max(MermaidText.Width(c.Label, MermaidText.FontSize, bold: true) + 32,
                c.Members.Count > 0 ? c.Members.Max(m => MermaidText.Width(m, MermaidText.SmallSize)) + 24 : 0));
            c.H = 38 + c.Members.Count * 18 + 6;
        }
        // Rank by relation direction: the left-hand class sits above / left of the right-hand one.
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var c in list)
            rank[c.Id] = 0;
        for (var pass = 0; pass < list.Count; pass++)
        {
            var changed = false;
            foreach (var r in relations)
            {
                var parent = r.From;
                var child = r.To;
                if (rank.TryGetValue(parent, out var pr) && rank.TryGetValue(child, out var cr)
                    && cr <= pr && pr < list.Count)
                {
                    rank[child] = pr + 1;
                    changed = true;
                }
            }
            if (!changed)
                break;
        }
        foreach (var c in list)
            c.Rank = rank[c.Id];
        var groups = list.GroupBy(c => c.Rank).OrderBy(g => g.Key).ToList();
        var main = 0.0;
        foreach (var group in groups)
        {
            var cross = 0.0;
            foreach (var c in group.OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                if (horizontal)
                {
                    c.X = main + MermaidCanvas.Margin;
                    c.Y = cross + MermaidCanvas.Margin;
                    cross += c.H + 34;
                }
                else
                {
                    c.X = cross + MermaidCanvas.Margin;
                    c.Y = main + MermaidCanvas.Margin;
                    cross += c.W + 36;
                }
            }
            main += (horizontal ? group.Max(c => c.W) : group.Max(c => c.H)) + 86;
        }
        if (reversed)
        {
            var maxX = list.Max(c => c.X + c.W);
            var maxY = list.Max(c => c.Y + c.H);
            foreach (var c in list)
            {
                if (horizontal)
                    c.X = maxX - (c.X + c.W);
                else
                    c.Y = maxY - (c.Y + c.H);
            }
        }
    }
}
