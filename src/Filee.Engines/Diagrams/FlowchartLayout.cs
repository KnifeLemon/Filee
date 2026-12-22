// Places a flowchart whose nodes and labels are measured. Each subgraph is laid out on its own and is then one box in
// what is around it, so a box never overlaps a node outside it. One level goes like this:
//
// 1. Ranks: edges that close a circle are turned round; each node goes one rank (or the arrow's length) below the last
//    one before it, then as near to what follows it as its edges allow.
// 2. An edge over several ranks gets a place in every rank between, one of them as large as its label; so labels and
//    lines take room of their own and go around the nodes.
// 3. Order in each rank: sweeps down and up that sort each rank by where its neighbours are, then swaps of two that
//    stand side by side; the order with the fewest crossings wins.
// 4. Places: sweeps that move every part as near to its neighbours as the order and the distances allow (the exact
//    least-squares answer for one rank), long edges pulled straight first.
// 5. Edges leave a node spread along its side, cross a rank straight up or down in their own place, and turn only in the
//    gap between two ranks, where nothing stands.
//
// An edge into a subgraph is laid out in parts: inside, from its node to a place on the subgraph's border, and outside
// from there. Such a subgraph runs the way of what is around it (as Mermaid does); one no edge enters keeps its own
// direction. Levels are computed as if they ran down, across × along, and turned at the end.

using SkiaSharp;

namespace Filee.Engines.Diagrams;

internal sealed class FlowchartLayout
{
    /// <summary>Nodes and places of edges in ranks at most, over the whole chart.</summary>
    public const int MaxParts = 20_000;

    /// <summary>Space around a subgraph's content, above its title and around the whole chart.</summary>
    public const float GroupPad = 14;
    public const float TitlePad = 6;
    private const float Margin = 6;

    private const float NodeGap = 30;
    private const float LineGap = 14;
    private const float RankGap = 40;
    private const float LoopWidth = 20;

    /// <summary>How far a line runs straight before a node, so its arrowhead stands on a straight bit.</summary>
    private const float Lead = 9;

    private sealed class Overflow : Exception;

    /// <summary>A node, a subgraph, an edge's place in a rank, or a place on the level's border.</summary>
    private sealed class Part
    {
        public FlowItem? Item { get; init; }

        /// <summary>Half the room it takes across, to the left and to the right, and the whole along.</summary>
        public float Left { get; set; }
        public float Right { get; set; }
        public float Along { get; set; }

        public int Rank { get; set; }
        public int Place { get; set; }

        /// <summary>Its middle, across.</summary>
        public float At { get; set; }
        public List<Link> Before { get; } = [];
        public List<Link> After { get; } = [];
        public List<FlowEdge> Loops { get; } = [];
        public bool IsLine => Item is null;
    }

    /// <summary>A line between two neighbouring ranks, with where it meets each part, from the part's middle.</summary>
    private sealed class Link(Part upper, Part lower)
    {
        public Part Upper { get; } = upper;
        public Part Lower { get; } = lower;
        public float UpperAt { get; set; }
        public float LowerAt { get; set; }
        public float Weight { get; set; } = 1;
    }

    /// <summary>A part of an edge in one level.</summary>
    private sealed class Segment(FlowEdge edge, Part from, Part to, int length)
    {
        public FlowEdge Edge { get; } = edge;
        public Part From { get; } = from;
        public Part To { get; } = to;
        public int Length { get; set; } = length;

        /// <summary>It runs up: its end stands above its start.</summary>
        public bool Turned { get; set; }
        public Part Upper => Turned ? To : From;
        public Part Lower => Turned ? From : To;
        public List<Link> Links { get; } = [];
        public Part? Label { get; set; }

        /// <summary>Where the segment comes in the edge, from its start (negative inside the first subgraphs, 0 outside).</summary>
        public int Order { get; init; }

        /// <summary>The border place this segment leads to; null for a segment between two items.</summary>
        public Port? Border { get; init; }
    }

    /// <summary>Where an edge crosses the border of a subgraph.</summary>
    /// <param name="Item">The item of that subgraph the edge goes on to.</param>
    /// <param name="Leaves">The edge starts inside.</param>
    /// <param name="AtTop">It crosses the side the ranks start at.</param>
    private sealed record Port(FlowEdge Edge, FlowItem Item, bool Leaves, bool AtTop, int Order)
    {
        /// <summary>The place on the border, from the box's corner.</summary>
        public SKPoint Point { get; set; }
    }

    private sealed record Piece(FlowEdge Edge, FlowGroup? Level, int Order, List<SKPoint> Points);

    private readonly CancellationToken _cancellationToken;
    private readonly Dictionary<(FlowGroup? Level, bool Root), List<(FlowEdge Edge, FlowItem From, FlowItem To)>> _edges = [];
    private readonly List<Piece> _pieces = [];
    private readonly HashSet<FlowGroup> _entered = [];
    private int _parts;

    private FlowchartLayout(CancellationToken cancellationToken) => _cancellationToken = cancellationToken;

    /// <summary>
    /// Places every node, subgraph and edge of <paramref name="chart"/>. False when it needs more than
    /// <see cref="MaxParts"/> parts.
    /// </summary>
    public static bool Place(Flowchart chart, CancellationToken cancellationToken)
    {
        var layout = new FlowchartLayout(cancellationToken);
        try
        {
            layout.Run(chart);
            return true;
        }
        catch (Overflow)
        {
            return false;
        }
    }

    private void Run(Flowchart chart)
    {
        foreach (var edge in chart.Edges)
        {
            var (level, from, to) = Common(edge.From, edge.To);
            var key = (level, level is null);
            if (!_edges.TryGetValue(key, out var list))
                _edges[key] = list = [];
            list.Add((edge, from, to));
            for (var group = edge.From.Parent; group != level; group = group!.Parent)
                _entered.Add(group!);
            for (var group = edge.To.Parent; group != level; group = group!.Parent)
                _entered.Add(group!);
        }
        var size = Level(null, chart.Items, chart.Direction, []);
        chart.Size = new SKSize(size.Width + 2 * Margin, size.Height + 2 * Margin);
        foreach (var item in chart.Items)
            Move(item, new SKPoint(Margin, Margin));
        foreach (var edge in _pieces.GroupBy(p => p.Edge))
        {
            foreach (var piece in edge.OrderBy(p => p.Order))
            {
                var corner = piece.Level is { } level ? level.Box.Location : new SKPoint(Margin, Margin);
                foreach (var point in piece.Points.Skip(edge.Key.Path.Count == 0 ? 0 : 1))
                    edge.Key.Path.Add(point + corner);
            }
        }
        foreach (var edge in chart.Edges)
        {
            var (level, _, _) = Common(edge.From, edge.To);
            edge.LabelAt += level is null ? new SKPoint(Margin, Margin) : level.Box.Location;
        }
    }

    /// <summary>From places in the parent's box to places on the page, the subgraphs' content with them.</summary>
    private static void Move(FlowItem item, SKPoint by)
    {
        var work = new Stack<(FlowItem Item, SKPoint By)>([(item, by)]);
        while (work.TryPop(out var next))
        {
            var box = next.Item.Box;
            box.Offset(next.By);
            next.Item.Box = box;
            if (next.Item is FlowGroup group)
                foreach (var inner in group.Items)
                    work.Push((inner, box.Location));
        }
    }

    /// <summary>The innermost level both ends are in (null: the top), and the items of it that hold them.</summary>
    private static (FlowGroup? Level, FlowItem From, FlowItem To) Common(FlowItem from, FlowItem to)
    {
        var above = new Dictionary<FlowGroup, FlowItem>();
        FlowItem a = from;
        for (; a.Parent is { } parent; a = parent)
            above[parent] = a;
        FlowItem b = to;
        for (; b.Parent is { } parent; b = parent)
            if (above.TryGetValue(parent, out var held))
                return (parent, held, b);
        return (null, a, b);
    }

    // ───────────────────────── One level ─────────────────────────

    /// <summary>Lays out <paramref name="items"/> from (0, 0), sets the places of <paramref name="ports"/>, and returns the size.</summary>
    private SKSize Level(FlowGroup? level, List<FlowItem> items, FlowDirection direction, List<Port> ports)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var across = direction is FlowDirection.Down or FlowDirection.Up;
        var parts = items.Select(item => new Part { Item = item }).ToList();
        var byItem = parts.ToDictionary(p => p.Item!);
        var segments = new List<Segment>();
        foreach (var (edge, from, to) in _edges.GetValueOrDefault((level, level is null), []))
        {
            if (from == to)
                byItem[from].Loops.Add(edge);
            else
                segments.Add(new Segment(edge, byItem[from], byItem[to], edge.Length));
        }
        Turn(parts, segments);
        var labelled = segments.Any(s => s.Edge.Label.Count > 0);
        if (labelled)
            segments.ForEach(s => s.Length *= 2); // a rank between any two, for the labels
        foreach (var port in ports)
        {
            var place = new Part();
            var inner = byItem[port.Item];
            segments.Add(new Segment(port.Edge, port.Leaves ? inner : place, port.Leaves ? place : inner, 1)
            {
                Turned = port.Leaves == port.AtTop,
                Order = port.Order,
                Border = port,
            });
        }
        var last = Ranks(parts, segments, ports.Any(p => p.AtTop));

        // What is inside the subgraphs, now that the sides their edges leave at are known.
        var portsOf = new Dictionary<(Segment, bool Start), Port>();
        foreach (var part in parts)
        {
            if (part.Item is not FlowGroup group)
                continue;
            var inside = new List<Port>();
            foreach (var segment in segments)
            {
                foreach (var start in new[] { true, false })
                {
                    if ((start ? segment.From : segment.To) != part || (start ? segment.Edge.From : segment.Edge.To) == group)
                        continue;
                    var end = start ? segment.Edge.From : segment.Edge.To;
                    while (end.Parent != group)
                        end = end.Parent!;
                    var order = start ? segment.Order - 1 : segment.Order + 1;
                    var port = new Port(segment.Edge, end, start, (start ? segment.From : segment.To) == segment.Lower, order);
                    inside.Add(port);
                    portsOf[(segment, start)] = port;
                }
            }
            Group(group, _entered.Contains(group) ? direction : group.Direction ?? direction, inside);
        }

        foreach (var part in parts)
        {
            var size = part.Item!.Box.Size;
            part.Left = part.Right = (across ? size.Width : size.Height) / 2;
            part.Along = across ? size.Height : size.Width;
            foreach (var loop in part.Loops)
                part.Right += LoopWidth + (loop.Label.Count > 0 ? 6 + (across ? loop.LabelSize.Width : loop.LabelSize.Height) : 0);
        }
        var ranks = Lines(parts, segments, last, across);
        foreach (var segment in segments)
        {
            // A subgraph is met where the line inside it came out.
            foreach (var start in new[] { true, false })
            {
                if (!portsOf.TryGetValue((segment, start), out var port))
                    continue;
                var box = port.Item.Parent!.Box;
                var at = across ? port.Point.X - box.Width / 2 : port.Point.Y - box.Height / 2;
                if (start == segment.Turned)
                    segment.Links[^1].LowerAt = at;
                else
                    segment.Links[0].UpperAt = at;
            }
        }
        Order(ranks);
        Places(ranks);
        Straighten(ranks, segments);
        Spread(parts, portsOf, segments, across);

        // Where the ranks begin: a gap that many lines cross far to the side is higher.
        var tops = new float[ranks.Count];
        var heights = ranks.Select(r => r.Count == 0 ? 0 : r.Max(p => p.Along)).ToArray();
        for (var i = 1; i < ranks.Count; i++)
        {
            var far = ranks[i - 1].SelectMany(p => p.After).Select(l => Math.Abs(l.Upper.At + l.UpperAt - l.Lower.At - l.LowerAt)).DefaultIfEmpty(0).Max();
            tops[i] = tops[i - 1] + heights[i - 1] + (labelled ? RankGap * 0.7f : RankGap) + Math.Min(36, far * 0.08f);
        }
        var width = ranks.SelectMany(r => r).Select(p => p.At + p.Right).DefaultIfEmpty(0).Max();
        var length = ranks.Count == 0 ? 0 : tops[^1] + heights[^1];
        var content = across ? new SKSize(width, length) : new SKSize(length, width);
        SKPoint Real(float x, float y) => direction switch
        {
            FlowDirection.Down => new SKPoint(x, y),
            FlowDirection.Up => new SKPoint(x, length - y),
            FlowDirection.Right => new SKPoint(y, x),
            _ => new SKPoint(length - y, x),
        };
        float Middle(Part part) => tops[part.Rank] + heights[part.Rank] / 2;

        // A subgraph's content goes below its title, in the middle of its box.
        var corner = SKPoint.Empty;
        var outer = content;
        if (level is not null)
        {
            var title = level.Label.Count > 0 ? level.LabelSize.Height + TitlePad : 0;
            outer = new SKSize(Math.Max(content.Width, level.LabelSize.Width) + 2 * GroupPad, Math.Max(content.Height, items.Count == 0 ? 16 : 0) + 2 * GroupPad + title);
            corner = new SKPoint((outer.Width - content.Width) / 2, GroupPad + title);
        }
        foreach (var part in parts)
        {
            var size = part.Item!.Box.Size;
            var middle = Real(part.At, Middle(part)) + corner;
            part.Item.Box = SKRect.Create(middle.X - size.Width / 2, middle.Y - size.Height / 2, size.Width, size.Height);
        }
        foreach (var segment in segments)
        {
            var points = Route(segment, tops, heights, across, direction, Middle).Select(p => Real(p.X, p.Y) + corner).ToList();
            if (segment.Turned)
                points.Reverse();
            if (segment.Border is { } border)
            {
                // On through the subgraph's margin to its border.
                var inner = border.Leaves ? points[^1] : points[0];
                var start = border.AtTop;
                var edge = direction switch
                {
                    FlowDirection.Down => new SKPoint(inner.X, start ? 0 : outer.Height),
                    FlowDirection.Up => new SKPoint(inner.X, start ? outer.Height : 0),
                    FlowDirection.Right => new SKPoint(start ? 0 : outer.Width, inner.Y),
                    _ => new SKPoint(start ? outer.Width : 0, inner.Y),
                };
                border.Point = edge;
                if (border.Leaves)
                    Straight(points, edge);
                else
                    points = [edge, .. Straight([edge], inner).Skip(1), .. points.Skip(1)];
            }
            if (segment.Edge.Line != FlowLine.Invisible)
                _pieces.Add(new Piece(segment.Edge, level, segment.Order, points));
            if (segment.Label is { } label)
                segment.Edge.LabelAt = Real(label.At, Middle(label)) + corner;
        }
        foreach (var part in parts)
            Loops(part, level, Middle(part), across, Real, corner);
        return outer;
    }

    private void Group(FlowGroup group, FlowDirection direction, List<Port> ports)
    {
        var size = Level(group, group.Items, direction, ports);
        group.Box = SKRect.Create(size);
    }

    // ───────────────────────── Ranks ─────────────────────────

    /// <summary>Turns round the edges that lead back to where the way to them came from.</summary>
    private static void Turn(List<Part> parts, List<Segment> segments)
    {
        var leaving = segments.ToLookup(s => s.From);
        var state = new Dictionary<Part, int>(); // 1 on the way, 2 done
        var entered = segments.Select(s => s.To).ToHashSet();
        // Starting points first, then what only circles reach, in the order the text names them.
        foreach (var root in parts.OrderBy(p => entered.Contains(p)))
        {
            if (state.ContainsKey(root))
                continue;
            var way = new Stack<(Part Part, IEnumerator<Segment> Next)>();
            state[root] = 1;
            way.Push((root, leaving[root].GetEnumerator()));
            while (way.TryPeek(out var top))
            {
                if (!top.Next.MoveNext())
                {
                    state[top.Part] = 2;
                    way.Pop();
                    continue;
                }
                var segment = top.Next.Current;
                var seen = state.GetValueOrDefault(segment.To);
                if (seen == 1)
                {
                    segment.Turned = true;
                }
                else if (seen == 0)
                {
                    state[segment.To] = 1;
                    way.Push((segment.To, leaving[segment.To].GetEnumerator()));
                }
            }
        }
    }

    /// <summary>Gives every part its rank; returns the last one. Border places stand in the first and the last.</summary>
    private static int Ranks(List<Part> parts, List<Segment> segments, bool bordered)
    {
        var first = bordered ? 1 : 0;
        var inner = segments.Where(s => s.Border is null).ToList();
        var down = inner.ToLookup(s => s.Upper);
        var up = inner.ToLookup(s => s.Lower);
        var waiting = parts.ToDictionary(p => p, p => up[p].Count());
        var order = new List<Part>();
        var ready = new Queue<Part>(parts.Where(p => waiting[p] == 0));
        while (ready.TryDequeue(out var part))
        {
            order.Add(part);
            part.Rank = Math.Max(first, up[part].Select(s => s.Upper.Rank + s.Length).DefaultIfEmpty(first).Max());
            foreach (var segment in down[part])
                if (--waiting[segment.Lower] == 0)
                    ready.Enqueue(segment.Lower);
        }
        // What has more edges below it than above goes down to them.
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var part = order[i];
            if (down[part].Any() && down[part].Count() > up[part].Count())
                part.Rank = Math.Max(part.Rank, down[part].Min(s => s.Lower.Rank - s.Length));
        }
        var last = parts.Count == 0 ? first : parts.Max(p => p.Rank);
        if (segments.Any(s => s.Border is { AtTop: false }))
            last++;
        foreach (var segment in segments)
        {
            if (segment.Border is { } border)
                (border.Leaves ? segment.To : segment.From).Rank = border.AtTop ? 0 : last;
        }
        return last;
    }

    /// <summary>Puts the edges' places into the ranks they pass and joins neighbours; returns the parts by rank.</summary>
    private List<List<Part>> Lines(List<Part> parts, List<Segment> segments, int last, bool across)
    {
        foreach (var segment in segments)
        {
            var from = segment.Upper;
            var middle = (segment.Upper.Rank + segment.Lower.Rank) / 2;
            for (var rank = segment.Upper.Rank + 1; rank <= segment.Lower.Rank; rank++)
            {
                var to = segment.Lower;
                if (rank < segment.Lower.Rank)
                {
                    to = new Part { Rank = rank, Left = 1, Right = 1 };
                    if (rank == middle && segment.Border is null && segment.Edge.Label.Count > 0)
                    {
                        var size = segment.Edge.LabelSize;
                        to.Left = to.Right = (across ? size.Width : size.Height) / 2;
                        to.Along = across ? size.Height : size.Width;
                        segment.Label = to;
                    }
                }
                if (++_parts > MaxParts)
                    throw new Overflow();
                var link = new Link(from, to) { Weight = from.IsLine && to.IsLine ? 8 : from.IsLine || to.IsLine ? 2 : 1 };
                from.After.Add(link);
                to.Before.Add(link);
                segment.Links.Add(link);
                from = to;
            }
        }
        // Each rank in the order a walk from the first part finds its parts: what belongs together stands together.
        var ranks = Enumerable.Range(0, last + 1).Select(_ => new List<Part>()).ToList();
        var seen = new HashSet<Part>();
        var borders = segments.Where(s => s.Border is not null).Select(s => s.Border!.Leaves ? s.To : s.From);
        var work = new Stack<Part>(parts.OrderBy(p => p.Rank).Concat(borders).Reverse());
        while (work.TryPop(out var part))
        {
            if (!seen.Add(part))
                continue;
            part.Place = ranks[part.Rank].Count;
            ranks[part.Rank].Add(part);
            for (var i = part.After.Count - 1; i >= 0; i--)
                work.Push(part.After[i].Lower);
        }
        return ranks;
    }

    // ───────────────────────── Order ─────────────────────────

    private void Order(List<List<Part>> ranks)
    {
        var best = ranks.Select(r => r.ToList()).ToList();
        var fewest = Crossings(ranks);
        for (var round = 0; round < 24 && fewest > 0; round++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var down = round % 2 == 0;
            for (var i = 1; i < ranks.Count; i++)
            {
                var rank = ranks[down ? i : ranks.Count - 1 - i];
                var sorted = rank.Select(part => (Part: part, Key: Neighbours(part, down))).ToList();
                // Parts without neighbours on that side stay where they are among the others.
                var movable = sorted.Where(s => s.Key is not null).OrderBy(s => s.Key).Select(s => s.Part).ToList();
                var next = 0;
                for (var j = 0; j < rank.Count; j++)
                {
                    rank[j] = sorted[j].Key is null ? sorted[j].Part : movable[next++];
                    rank[j].Place = j;
                }
            }
            Swap(ranks);
            var crossings = Crossings(ranks);
            if (crossings >= fewest)
                continue;
            fewest = crossings;
            best = [.. ranks.Select(r => r.ToList())];
        }
        for (var i = 0; i < ranks.Count; i++)
        {
            ranks[i].Clear();
            ranks[i].AddRange(best[i]);
            for (var j = 0; j < ranks[i].Count; j++)
                ranks[i][j].Place = j;
        }
    }

    /// <summary>The middle of a part's neighbours in the rank above (or below), by their places; null without any.</summary>
    private static double? Neighbours(Part part, bool above)
    {
        var links = above ? part.Before : part.After;
        if (links.Count == 0)
            return null;
        double sum = 0;
        foreach (var link in links)
            sum += above ? Spot(link.Upper, link.UpperAt) : Spot(link.Lower, link.LowerAt);
        return sum / links.Count;
    }

    /// <summary>A place in the rank with the part of the box the line meets as a fraction.</summary>
    private static double Spot(Part part, float at) => part.Place + (part.Left + part.Right > 0 ? Math.Clamp(at / (part.Left + part.Right), -0.49, 0.49) : 0);

    /// <summary>Swaps two that stand side by side while that takes crossings away.</summary>
    private static void Swap(List<List<Part>> ranks)
    {
        for (var round = 0; round < 4; round++)
        {
            var better = false;
            foreach (var rank in ranks)
            {
                for (var i = 0; i + 1 < rank.Count; i++)
                {
                    var (a, b) = (rank[i], rank[i + 1]);
                    if ((long)(a.Before.Count + a.After.Count) * (b.Before.Count + b.After.Count) > 10_000)
                        continue;
                    var (now, swapped) = (Between(a, b), Between(b, a));
                    if (swapped >= now)
                        continue;
                    (rank[i], rank[i + 1]) = (b, a);
                    (a.Place, b.Place) = (i + 1, i);
                    better = true;
                }
            }
            if (!better)
                return;
        }
    }

    /// <summary>The crossings of the lines of two parts when <paramref name="left"/> stands before <paramref name="right"/>.</summary>
    private static int Between(Part left, Part right)
    {
        var count = 0;
        foreach (var a in left.Before)
            foreach (var b in right.Before)
                if (Spot(a.Upper, a.UpperAt) > Spot(b.Upper, b.UpperAt))
                    count++;
        foreach (var a in left.After)
            foreach (var b in right.After)
                if (Spot(a.Lower, a.LowerAt) > Spot(b.Lower, b.LowerAt))
                    count++;
        return count;
    }

    private static long Crossings(List<List<Part>> ranks)
    {
        long count = 0;
        foreach (var rank in ranks)
        {
            var ends = rank.SelectMany(p => p.After).Select(l => (Upper: Spot(l.Upper, l.UpperAt), Lower: Spot(l.Lower, l.LowerAt)))
                .OrderBy(l => l.Upper).ThenBy(l => l.Lower).Select(l => l.Lower).ToArray();
            count += Inversions(ends, new double[ends.Length]);
        }
        return count;
    }

    /// <summary>Pairs out of order, counted while merging sorted runs of growing length.</summary>
    private static long Inversions(double[] values, double[] merged)
    {
        long count = 0;
        for (var run = 1; run < values.Length; run *= 2)
        {
            for (var start = 0; start < values.Length; start += 2 * run)
            {
                var (i, middle, end) = (start, Math.Min(start + run, values.Length), Math.Min(start + 2 * run, values.Length));
                var j = middle;
                for (var k = start; k < end; k++)
                {
                    if (i < middle && (j >= end || values[i] <= values[j]))
                    {
                        merged[k] = values[i++];
                    }
                    else
                    {
                        count += middle - i;
                        merged[k] = values[j++];
                    }
                }
            }
            (values, merged) = (merged, values);
        }
        return count;
    }

    // ───────────────────────── Places ─────────────────────────

    private void Places(List<List<Part>> ranks)
    {
        foreach (var rank in ranks)
        {
            float at = 0;
            for (var i = 0; i < rank.Count; i++)
            {
                at += i == 0 ? rank[i].Left : Apart(rank[i - 1], rank[i]);
                rank[i].At = at;
            }
        }
        // A small chart settles to the point; a large one gets as many rounds as its size allows.
        var rounds = Math.Clamp(60_000 / Math.Max(1, ranks.Sum(r => r.Count)), 24, 240);
        for (var round = 0; round < rounds; round++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var both = round >= rounds / 3;
            for (var i = 0; i < ranks.Count; i++)
                Settle(ranks[i], before: true, after: both);
            for (var i = ranks.Count - 1; i >= 0; i--)
                Settle(ranks[i], before: both, after: true);
        }
        ToTheLeft(ranks);
    }

    private static void ToTheLeft(List<List<Part>> ranks)
    {
        var left = ranks.SelectMany(r => r).Select(p => p.At - p.Left).DefaultIfEmpty(0).Min();
        foreach (var part in ranks.SelectMany(r => r))
            part.At -= left;
    }

    /// <summary>
    /// Pulls the places of a long edge into one line as far as what stands beside them allows, in line with one of its
    /// ends where that fits.
    /// </summary>
    private static void Straighten(List<List<Part>> ranks, List<Segment> segments)
    {
        foreach (var segment in segments)
        {
            var links = segment.Links;
            float[] ends = [links[0].Upper.At + links[0].UpperAt, links[^1].Lower.At + links[^1].LowerAt];
            var run = new List<Part>();
            float low = float.MinValue, high = float.MaxValue;
            void Pull()
            {
                if (run.Count == 0)
                    return;
                var mean = run.Average(p => p.At);
                var at = ends.Where(e => e >= low && e <= high).Select(e => (float?)e).MinBy(e => Math.Abs(e!.Value - mean)) ?? Math.Clamp(mean, low, high);
                run.ForEach(p => p.At = at);
                run.Clear();
                (low, high) = (float.MinValue, float.MaxValue);
            }
            foreach (var line in links.Skip(1).Select(l => l.Upper))
            {
                var rank = ranks[line.Rank];
                var from = line.Place > 0 ? rank[line.Place - 1].At + Apart(rank[line.Place - 1], line) : float.MinValue;
                var to = line.Place + 1 < rank.Count ? rank[line.Place + 1].At - Apart(line, rank[line.Place + 1]) : float.MaxValue;
                // Rounding may leave a place a hair too narrow.
                to = Math.Max(from, to);
                if (Math.Max(low, from) > Math.Min(high, to))
                    Pull();
                (low, high) = (Math.Max(low, from), Math.Min(high, to));
                run.Add(line);
            }
            Pull();
        }
        ToTheLeft(ranks);
    }

    private static float Apart(Part left, Part right) => left.Right + (left.IsLine || right.IsLine ? LineGap : NodeGap) + right.Left;

    /// <summary>Moves the parts of a rank to their neighbours, in their order and apart from each other.</summary>
    private static void Settle(List<Part> rank, bool before, bool after)
    {
        if (rank.Count == 0)
            return;
        var wanted = new double[rank.Count];
        var weights = new double[rank.Count];
        var shift = new double[rank.Count];
        for (var i = 0; i < rank.Count; i++)
        {
            var part = rank[i];
            double sum = 0, weight = 0;
            if (before)
                foreach (var link in part.Before)
                    (sum, weight) = (sum + link.Weight * (link.Upper.At + link.UpperAt - link.LowerAt), weight + link.Weight);
            if (after)
                foreach (var link in part.After)
                    (sum, weight) = (sum + link.Weight * (link.Lower.At + link.LowerAt - link.UpperAt), weight + link.Weight);
            shift[i] = i == 0 ? 0 : shift[i - 1] + Apart(rank[i - 1], part);
            wanted[i] = (weight > 0 ? sum / weight : part.At) - shift[i];
            weights[i] = weight > 0 ? weight : 0.01;
        }
        var places = Ascending(wanted, weights);
        for (var i = 0; i < rank.Count; i++)
            rank[i].At = (float)(places[i] + shift[i]);
    }

    /// <summary>
    /// The numbers nearest to <paramref name="wanted"/> (least squares) that never go down: neighbours out of order
    /// are pooled to their mean until none are.
    /// </summary>
    private static double[] Ascending(double[] wanted, double[] weights)
    {
        var pools = new List<(double Mean, double Weight, int Count)>();
        for (var i = 0; i < wanted.Length; i++)
        {
            var pool = (Mean: wanted[i], Weight: weights[i], Count: 1);
            while (pools.Count > 0 && pools[^1].Mean > pool.Mean)
            {
                var other = pools[^1];
                pools.RemoveAt(pools.Count - 1);
                var weight = other.Weight + pool.Weight;
                pool = ((other.Mean * other.Weight + pool.Mean * pool.Weight) / weight, weight, other.Count + pool.Count);
            }
            pools.Add(pool);
        }
        return [.. pools.SelectMany(p => Enumerable.Repeat(p.Mean, p.Count))];
    }

    /// <summary>Several lines at one side of a node meet it apart, each as near to where it comes from as fits.</summary>
    private static void Spread(List<Part> parts, Dictionary<(Segment, bool), Port> ports, List<Segment> segments, bool across)
    {
        var atPorts = new HashSet<(Link, bool Lower)>();
        foreach (var segment in segments)
        {
            foreach (var start in new[] { true, false })
                if (ports.ContainsKey((segment, start)))
                    atPorts.Add(start == segment.Turned ? (segment.Links[^1], true) : (segment.Links[0], false));
        }
        foreach (var part in parts)
        {
            var size = part.Item!.Box.Size;
            var half = (across ? size.Width : size.Height) / 2;
            var reach = half * (part.Item is FlowNode { Shape: FlowShape.Diamond or FlowShape.Circle or FlowShape.DoubleCircle or FlowShape.Ellipse } ? 0.45f : 0.6f);
            foreach (var above in new[] { true, false })
            {
                var links = (above ? part.Before : part.After).Where(l => !atPorts.Contains((l, above)))
                    .OrderBy(l => above ? l.Upper.At + l.UpperAt : l.Lower.At + l.LowerAt).ToList();
                if (links is [var only])
                {
                    // A single line meets the middle, or a little beside it when that makes it straight.
                    var aside = (above ? only.Upper.At + only.UpperAt : only.Lower.At + only.LowerAt) - part.At;
                    if (Math.Abs(aside) <= Math.Min(reach, 8))
                        (only.LowerAt, only.UpperAt) = above ? (aside, only.UpperAt) : (only.LowerAt, aside);
                }
                if (links.Count < 2)
                    continue;
                var apart = Math.Min(14, 2 * reach / (links.Count - 1));
                var wanted = links.Select((l, i) => (double)(Math.Clamp((above ? l.Upper.At + l.UpperAt : l.Lower.At + l.LowerAt) - part.At, -reach, reach) - i * apart)).ToArray();
                var places = Ascending(wanted, [.. wanted.Select(_ => 1.0)]);
                for (var i = 0; i < links.Count; i++)
                {
                    var at = (float)Math.Clamp(places[i] + i * apart, -reach, reach);
                    if (above)
                        links[i].LowerAt = at;
                    else
                        links[i].UpperAt = at;
                }
            }
        }
    }

    // ───────────────────────── Lines ─────────────────────────

    /// <summary>
    /// The way of a segment from its upper to its lower end: a start and cubic curves of three points. In a rank it runs
    /// straight in its own place; between ranks it bends to the next one.
    /// </summary>
    private static List<SKPoint> Route(Segment segment, float[] tops, float[] heights, bool across, FlowDirection direction, Func<Part, float> middle)
    {
        float Edge(Part part, float at, bool lower)
        {
            if (part.Item is null)
                return lower ? tops[part.Rank] + heights[part.Rank] : tops[part.Rank];
            var side = (direction, lower) switch
            {
                (FlowDirection.Down, true) or (FlowDirection.Up, false) => FlowSide.Bottom,
                (FlowDirection.Down, false) or (FlowDirection.Up, true) => FlowSide.Top,
                (FlowDirection.Right, true) or (FlowDirection.Left, false) => FlowSide.Right,
                _ => FlowSide.Left,
            };
            var reach = part.Item is FlowNode node ? FlowchartShapes.Reach(node.Shape, node.Box.Size, side, at) : part.Along / 2;
            return middle(part) + (lower ? reach : -reach);
        }
        var links = segment.Links;
        var points = new List<SKPoint> { new(links[0].Upper.At + links[0].UpperAt, Edge(links[0].Upper, links[0].UpperAt, lower: true)) };
        foreach (var link in links)
        {
            var from = points[^1];
            var below = tops[link.Upper.Rank] + heights[link.Upper.Rank];
            if (below - from.Y > 0.5f)
                from = Straight(points, new SKPoint(from.X, below))[^1];
            var to = new SKPoint(link.Lower.At + link.LowerAt, tops[link.Lower.Rank]);
            if (Math.Abs(to.X - from.X) >= 0.05f)
            {
                if (link.Upper.Item is not null)
                    from = Straight(points, new SKPoint(from.X, from.Y + Lead))[^1];
                if (link.Lower.Item is not null)
                    to.Y -= Lead;
            }
            var bend = (to.Y - from.Y) / 2;
            if (Math.Abs(to.X - from.X) < 0.05f)
                Straight(points, to);
            else
                points.AddRange([new SKPoint(from.X, from.Y + bend), new SKPoint(to.X, to.Y - bend), to]);
            var end = link.Lower.Item is null ? tops[link.Lower.Rank] + heights[link.Lower.Rank] : Edge(link.Lower, link.LowerAt, lower: false);
            if (Math.Abs(end - to.Y) > 0.5f && (link.Lower.Item is not null || link != links[^1]))
                Straight(points, new SKPoint(to.X, end));
        }
        return points;
    }

    /// <summary>Adds a straight line to <paramref name="to"/> as a curve.</summary>
    private static List<SKPoint> Straight(List<SKPoint> points, SKPoint to)
    {
        var from = points[^1];
        points.Add(new SKPoint(from.X + (to.X - from.X) / 3, from.Y + (to.Y - from.Y) / 3));
        points.Add(new SKPoint(from.X + (to.X - from.X) * 2 / 3, from.Y + (to.Y - from.Y) * 2 / 3));
        points.Add(to);
        return points;
    }

    /// <summary>Edges from a node to itself: loops beside it, each label beside its loop.</summary>
    private void Loops(Part part, FlowGroup? level, float middle, bool across, Func<float, float, SKPoint> real, SKPoint corner)
    {
        if (part.Loops.Count == 0)
            return;
        var size = part.Item!.Box.Size;
        var half = (across ? size.Width : size.Height) / 2;
        var tall = Math.Min(part.Along / 4, 12);
        var room = part.At + half;
        foreach (var edge in part.Loops)
        {
            float Side(float at) => part.At + (part.Item is FlowNode node
                ? FlowchartShapes.Reach(node.Shape, node.Box.Size, across ? FlowSide.Right : FlowSide.Bottom, at) : half);
            var out_ = room + LoopWidth;
            if (edge.Line != FlowLine.Invisible)
            {
                _pieces.Add(new Piece(edge, level, 0,
                    [.. new[] { new SKPoint(Side(-tall), middle - tall), new SKPoint(out_, middle - tall * 1.4f), new SKPoint(out_, middle + tall * 1.4f), new SKPoint(Side(tall), middle + tall) }
                        .Select(p => real(p.X, p.Y) + corner)]));
            }
            var label = edge.Label.Count > 0 ? 6 + (across ? edge.LabelSize.Width : edge.LabelSize.Height) : 0;
            edge.LabelAt = real(out_ - 2 + label / 2, middle) + corner;
            room = out_ + label;
            tall = Math.Min(part.Along / 2.5f, tall + 4);
        }
    }
}
