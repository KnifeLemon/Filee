// Mermaid erDiagram: entities with typed attributes (keys and comments), and cardinality-labelled relationships.

using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Mermaid;

internal static class MermaidEr
{
    internal sealed class Entity
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public List<(string Type, string Name, string Keys, string Comment)> Attributes { get; } = [];
        public double X, Y, W, H;
    }

    internal sealed record Link(string Left, string Right, string Cardinality, string Label);

    internal sealed class Diagram
    {
        internal required IReadOnlyList<Entity> Entities { get; init; }
        internal required IReadOnlyList<Link> Links { get; init; }
        public double Width { get; set; }
        public double Height { get; set; }

        public void Draw(MermaidCanvas canvas)
        {
            var byId = Entities.ToDictionary(e => e.Id, StringComparer.Ordinal);
            foreach (var link in Links)
            {
                if (!byId.TryGetValue(link.Left, out var a) || !byId.TryGetValue(link.Right, out var b))
                    continue;
                var horizontal = Math.Abs((b.Y + b.H / 2) - (a.Y + a.H / 2))
                    < Math.Abs((b.X + b.W / 2) - (a.X + a.W / 2));
                (double X, double Y) start = horizontal
                    ? (b.X > a.X ? a.X + a.W : a.X, a.Y + a.H / 2)
                    : (a.X + a.W / 2, b.Y > a.Y ? a.Y + a.H : a.Y);
                (double X, double Y) end = horizontal
                    ? (b.X > a.X ? b.X : b.X + b.W, b.Y + b.H / 2)
                    : (b.X + b.W / 2, b.Y > a.Y ? b.Y : b.Y + b.H);
                (double X, double Y) mid = ((start.X + end.X) / 2, (start.Y + end.Y) / 2);
                canvas.Arrow([start, mid, end], MermaidPalette.Line, 1.5);
                if (link.Label.Length > 0)
                    canvas.LabelBox(mid.X, mid.Y, link.Label);
                if (link.Cardinality.Length > 0)
                {
                    canvas.LabelBox(start.X + (horizontal ? (b.X > a.X ? 18 : -18) : 0),
                        start.Y + (horizontal ? 0 : (b.Y > a.Y ? 14 : -14)), link.Cardinality);
                    canvas.LabelBox(end.X + (horizontal ? (b.X > a.X ? -18 : 18) : 0),
                        end.Y + (horizontal ? 0 : (b.Y > a.Y ? -14 : 14)), link.Cardinality);
                }
            }
            foreach (var e in Entities)
            {
                canvas.Rect(e.X, e.Y, e.W, e.H, "#ffffff", MermaidPalette.PrimaryStroke, radius: 2);
                canvas.Rect(e.X, e.Y, e.W, 30, MermaidPalette.PrimaryFill, MermaidPalette.PrimaryStroke, radius: 2);
                canvas.Text(e.X + e.W / 2, e.Y + 6, e.Label, MermaidText.FontSize, bold: true);
                var typeCol = e.Attributes.Count > 0
                    ? e.Attributes.Max(a => MermaidText.Width(a.Type, MermaidText.SmallSize)) + 16 : 52;
                var nameCol = e.Attributes.Count > 0
                    ? e.Attributes.Max(a => MermaidText.Width(a.Name + " " + a.Keys, MermaidText.SmallSize)) + 16 : 80;
                for (var i = 0; i < e.Attributes.Count; i++)
                {
                    var y = e.Y + 34 + i * 19;
                    var attr = e.Attributes[i];
                    canvas.Text(e.X + 10, y, attr.Type, MermaidText.SmallSize, color: MermaidPalette.Muted, align: "start");
                    canvas.Text(e.X + 10 + Math.Max(52, typeCol), y,
                        attr.Name + (attr.Keys.Length > 0 ? $" {attr.Keys}" : ""), MermaidText.SmallSize,
                        bold: attr.Keys.Contains("PK"), align: "start");
                    if (attr.Comment.Length > 0)
                        canvas.Text(e.X + 10 + Math.Max(52, typeCol) + nameCol, y, attr.Comment,
                            MermaidText.SmallSize - 1, color: MermaidPalette.Muted, align: "start");
                }
            }
        }
    }

    public static Diagram Build(MermaidSource source, CancellationToken ct)
    {
        var entities = new Dictionary<string, Entity>(StringComparer.Ordinal);
        var links = new List<Link>();
        Entity? current = null;
        foreach (var raw in source.Lines)
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line == "}")
            {
                current = null;
                continue;
            }
            if (current is not null)
            {
                var parts = TokenizeAttribute(line);
                if (parts.Count > 0)
                {
                    var comment = parts.Count > 3 ? MermaidText.Label(parts[^1]) : "";
                    current.Attributes.Add((parts[0], parts[1], parts.Count > 2 ? parts[2] : "", comment));
                }
                continue;
            }
            if (line.EndsWith('{'))
            {
                var name = line[..^1].Trim();
                current = Ensure(entities, name, name);
                continue;
            }
            var relIndex = IndexOfRelationship(line);
            if (relIndex > 0)
            {
                var left = line[..relIndex].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
                var rest = line[relIndex..];
                var colon = rest.IndexOf(':');
                var op = colon >= 0 ? rest[..colon].Trim() : rest.Trim();
                var label = colon >= 0 ? MermaidText.Decode(rest[(colon + 1)..]) : "";
                var opParts = op.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                var cardinality = opParts.Length > 0 ? opParts[0].Replace("--", "", StringComparison.Ordinal) : "";
                var right = opParts.Length > 1 ? opParts[1] : "";
                if (left.Length > 0 && right.Length > 0)
                {
                    Ensure(entities, left, left);
                    Ensure(entities, right, right);
                    links.Add(new Link(left, right, cardinality, label));
                }
            }
        }
        if (entities.Count == 0)
            throw new ConversionRefusedException("error.mermaid_empty");

        var list = entities.Values.ToList();
        foreach (var e in list)
        {
            var maxName = e.Attributes.Count > 0 ? e.Attributes.Max(a => MermaidText.Width(a.Name + " " + a.Keys, MermaidText.SmallSize)) : 0;
            var maxType = e.Attributes.Count > 0 ? e.Attributes.Max(a => MermaidText.Width(a.Type, MermaidText.SmallSize)) : 0;
            var maxComment = e.Attributes.Count > 0 ? e.Attributes.Max(a => MermaidText.Width(a.Comment, MermaidText.SmallSize - 1)) : 0;
            e.W = Math.Max(150, Math.Max(MermaidText.Width(e.Label, MermaidText.FontSize, bold: true) + 32,
                maxName + maxType + maxComment + 76));
            e.H = 34 + e.Attributes.Count * 19 + 8;
        }
        var columnWidth = list.Max(e => e.W) + 80;
        var y = MermaidCanvas.Margin;
        for (var i = 0; i < list.Count; i++)
        {
            var rowMax = 0.0;
            for (var j = 0; j < 2 && i + j < list.Count; j++)
            {
                var e = list[i + j];
                e.X = MermaidCanvas.Margin + j * columnWidth;
                e.Y = y;
                rowMax = Math.Max(rowMax, e.H);
            }
            y += rowMax + 64;
            i++;
        }
        return new Diagram
        {
            Entities = list,
            Links = links,
            Width = MermaidCanvas.Margin * 2 + columnWidth * 2 - 40,
            Height = y + MermaidCanvas.Margin,
        };
    }

    private static int IndexOfRelationship(string line)
    {
        var quoted = false;
        for (var i = 0; i + 1 < line.Length; i++)
        {
            if (line[i] == '"')
                quoted = !quoted;
            if (!quoted && line[i] == '-' && line[i + 1] == '-')
                return i;
        }
        return -1;
    }

    private static List<string> TokenizeAttribute(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"')
                quoted = !quoted;
            if (c == ' ' && !quoted)
            {
                if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); }
            }
            else
                current.Append(c);
        }
        if (current.Length > 0)
            result.Add(current.ToString());
        return result;
    }

    private static Entity Ensure(Dictionary<string, Entity> entities, string id, string label)
    {
        if (!entities.TryGetValue(id, out var e))
        {
            e = new Entity { Id = id, Label = label };
            entities[id] = e;
        }
        return e;
    }
}
