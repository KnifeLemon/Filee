// Mermaid sequenceDiagram: participants and actors, numbered messages, solid / dashed / open arrows, activations,
// notes, and loop / alt / opt / par / rect frames.

using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Mermaid;

internal static class MermaidSequence
{
    internal sealed class Participant
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public bool Actor { get; init; }
        public double X;
    }

    internal sealed record Message(string From, string To, string Label, string Arrow, bool Activate, bool Deactivate,
        double Y, string? Note = null, string? NotePlacement = null, string? FrameStart = null, string? FrameEnd = null);

    internal sealed class Diagram
    {
        internal required IReadOnlyList<Participant> Participants { get; init; }
        internal required IReadOnlyList<Message> Messages { get; init; }
        public bool Autonumber { get; init; }
        public double Width { get; set; }
        public double Height { get; set; }

        public void Draw(MermaidCanvas canvas)
        {
            // Frames are drawn behind the lifelines and messages.
            var frameStack = new Stack<(double X, double Y, string Label)>();
            foreach (var m in Messages)
            {
                if (m.FrameStart is { } start)
                    frameStack.Push((MermaidCanvas.Margin, m.Y - 10, start));
                if (m.FrameEnd is not null && frameStack.Count > 0)
                {
                    var f = frameStack.Pop();
                    canvas.Frame(f.X, f.Y, Width - 2 * MermaidCanvas.Margin, m.Y - f.Y + 6, f.Label,
                        "#f9f9fb", "#999999");
                }
            }

            var boxes = new Dictionary<string, (double X, double W)>(StringComparer.Ordinal);
            var headerY = MermaidCanvas.Margin + 8;
            var boxH = 40;
            foreach (var p in Participants)
            {
                var w = Math.Max(80, MermaidText.Width(p.Label, MermaidText.FontSize) + 28);
                boxes[p.Id] = (p.X - w / 2, w);
                if (p.Actor)
                {
                    canvas.Ellipse(p.X, headerY + 6, 11, 11, MermaidPalette.ActorFill, MermaidPalette.ActorStroke);
                    canvas.Line(p.X - 7, headerY + 18, p.X - 11, headerY + 30, MermaidPalette.ActorStroke);
                    canvas.Line(p.X + 7, headerY + 18, p.X + 11, headerY + 30, MermaidPalette.ActorStroke);
                    canvas.Line(p.X - 11, headerY + 30, p.X + 11, headerY + 30, MermaidPalette.ActorStroke);
                    canvas.Line(p.X, headerY + 18, p.X, headerY + boxH, MermaidPalette.ActorStroke);
                    canvas.Text(p.X, headerY + boxH + 12, p.Label);
                }
                else
                {
                    canvas.Rect(p.X - w / 2, headerY, w, boxH, MermaidPalette.ActorFill, MermaidPalette.ActorStroke, radius: 4);
                    canvas.Text(p.X, headerY + 10, p.Label);
                }
                canvas.Line(p.X, headerY + boxH, p.X, Height - MermaidCanvas.Margin, "#999999", 1, dashed: true);
            }

            var number = 0;
            var active = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var m in Messages)
            {
                if (m.Note is { } note)
                {
                    var (x, ny, w, h) = NoteBox(m, boxes, note);
                    canvas.Rect(x, ny, w, h, MermaidPalette.NoteFill, MermaidPalette.NoteStroke);
                    var lines = MermaidText.Wrap(note, w - 16, MermaidText.SmallSize, maxLines: 6);
                    canvas.CenteredLines(x + w / 2, ny + 4, lines, MermaidText.SmallSize);
                    continue;
                }
                if (!boxes.TryGetValue(m.From, out var from) || !boxes.TryGetValue(m.To, out var to))
                    continue;
                var x1 = from.X + from.W / 2;
                var x2 = to.X - to.W / 2;
                var y = m.Y;
                var label = Autonumber ? $"{++number}: {m.Label}" : m.Label;
                var dashed = m.Arrow.Contains("--", StringComparison.Ordinal);
                var open = m.Arrow.EndsWith(')');
                var cross = m.Arrow.EndsWith('x');
                if (m.From == m.To)
                {
                    var sx = from.X + from.W / 2;
                    canvas.Arrow([(sx, y - 8), (sx + 34, y - 8), (sx + 34, y + 8), (sx, y + 8)],
                        MermaidPalette.Line, 1.6, dashed);
                }
                else if (x2 > x1)
                {
                    canvas.Arrow([(x1, y), (x2, y)], MermaidPalette.Line, 1.6, dashed,
                        endArrow: !cross && !open);
                    if (open)
                        canvas.Ellipse(x2 + 4, y, 4, 4, "#ffffff", MermaidPalette.Line);
                    if (cross)
                    {
                        canvas.Line(x2 - 5, y - 5, x2 + 5, y + 5, MermaidPalette.Line, 1.6);
                        canvas.Line(x2 - 5, y + 5, x2 + 5, y - 5, MermaidPalette.Line, 1.6);
                    }
                }
                else
                {
                    var left = to.X - to.W / 2;
                    var right = from.X + from.W / 2;
                    canvas.Arrow([(right, y), (left, y)], MermaidPalette.Line, 1.6, dashed,
                        endArrow: !cross && !open);
                    if (open)
                        canvas.Ellipse(left - 4, y, 4, 4, "#ffffff", MermaidPalette.Line);
                    if (cross)
                    {
                        canvas.Line(left - 5, y - 5, left + 5, y + 5, MermaidPalette.Line, 1.6);
                        canvas.Line(left - 5, y + 5, left + 5, y - 5, MermaidPalette.Line, 1.6);
                    }
                }
                if (label.Length > 0)
                    canvas.LabelBox((x1 + x2) / 2, y - 12, label, MermaidText.SmallSize);

                if (m.Activate)
                    active[m.To] = active.GetValueOrDefault(m.To) + 1;
                if (m.Deactivate && active.ContainsKey(m.To))
                    active[m.To] = Math.Max(0, active[m.To] - 1);
                foreach (var (id, count) in active)
                {
                    if (count == 0 || !boxes.TryGetValue(id, out var box))
                        continue;
                    var nextY = Messages.FirstOrDefault(a => a.Y > y)?.Y ?? Height - MermaidCanvas.Margin;
                    canvas.Rect(box.X + box.W / 2 - 5, y, 10, Math.Max(6, nextY - y), "#d5e8d4", "#82b366");
                }
            }
        }

        private static (double X, double Y, double W, double H) NoteBox(Message m,
            Dictionary<string, (double X, double W)> boxes, string note)
        {
            var lines = MermaidText.Wrap(note, 190, MermaidText.SmallSize, maxLines: 6);
            var w = Math.Max(110, lines.Max(l => MermaidText.Width(l, MermaidText.SmallSize)) + 20);
            var h = lines.Count * (MermaidText.SmallSize * 1.35) + 12;
            var parts = (m.NotePlacement ?? "").Split(',');
            if (m.NotePlacement == "left" && boxes.TryGetValue(parts[0], out var left))
                return (left.X - w - 12, m.Y - h / 2, w, h);
            if (m.NotePlacement == "right" && boxes.TryGetValue(parts[0], out var right))
                return (right.X + right.W + 12, m.Y - h / 2, w, h);
            var a = boxes.TryGetValue(parts[0], out var pa) ? pa.X : 0;
            var b = parts.Length > 1 && boxes.TryGetValue(parts[1], out var pb) ? pb.X + pb.W : a + 100;
            return ((a + b - w) / 2, m.Y - h / 2, Math.Max(w, b - a), h);
        }
    }

    public static Diagram Build(MermaidSource source, CancellationToken ct)
    {
        var participants = new Dictionary<string, Participant>(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var messages = new List<Message>();
        var autonumber = false;
        var frameStack = new Stack<string>();
        var y = MermaidCanvas.Margin + 76;

        foreach (var raw in source.Lines)
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.Equals("autonumber", StringComparison.OrdinalIgnoreCase))
            {
                autonumber = true;
                continue;
            }
            if (line.StartsWith("participant ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("actor ", StringComparison.OrdinalIgnoreCase))
            {
                var actor = line.StartsWith("actor ", StringComparison.OrdinalIgnoreCase);
                var rest = line[(actor ? "actor ".Length : "participant ".Length)..].Trim();
                var asParts = rest.Split(" as ", 2, StringSplitOptions.TrimEntries);
                var id = asParts[0];
                var displayName = asParts.Length > 1 ? MermaidText.Decode(asParts[1]) : id;
                participants[id] = new Participant { Id = id, Label = displayName, Actor = actor };
                aliases[id] = displayName;
                continue;
            }
            if (line.StartsWith("activate ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("deactivate ", StringComparison.OrdinalIgnoreCase))
                continue;
            if (line.StartsWith("Note ", StringComparison.OrdinalIgnoreCase))
            {
                var colon = line.IndexOf(':');
                if (colon < 0)
                    continue;
                var placement = line[5..colon].Trim();
                var text = MermaidText.Decode(line[(colon + 1)..]);
                var first = placement.StartsWith("over ", StringComparison.OrdinalIgnoreCase)
                    ? placement[5..].Split(',', StringSplitOptions.TrimEntries)[0]
                    : placement.Split(" of ", 2, StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
                messages.Add(new Message(first, first, "", "->>", false, false, y,
                    Note: text, NotePlacement: placement));
                y += Math.Max(62, MermaidText.Wrap(text, 190, MermaidText.SmallSize, maxLines: 6).Count * 16 + 24);
                continue;
            }
            if (line is "end" or "End" && frameStack.Count > 0)
            {
                messages.Add(new Message("", "", "", "", false, false, y, FrameEnd: frameStack.Pop()));
                continue;
            }
            var frame = FrameLabel(line);
            if (frame is not null)
            {
                messages.Add(new Message("", "", "", "", false, false, y, FrameStart: frame));
                frameStack.Push(frame);
                y += 10;
                continue;
            }
            var parsed = ParseMessage(line);
            if (parsed is null)
                continue;
            var (from, to, arrow, label, activate, deactivate) = parsed.Value;
            EnsureParticipant(participants, aliases, from);
            EnsureParticipant(participants, aliases, to);
            messages.Add(new Message(from, to, label, arrow, activate, deactivate, y));
            y += 42 + (label.Length > 60 ? 12 : 0);
        }

        if (participants.Count == 0 || messages.Count == 0)
            throw new ConversionRefusedException("error.mermaid_empty");

        var ordered = participants.Values.ToList();
        var x = MermaidCanvas.Margin + 80;
        foreach (var p in ordered)
        {
            p.X = x;
            x += Math.Max(180, MermaidText.Width(p.Label, MermaidText.FontSize) + 90);
        }
        var right = ordered[^1].X + 140;
        var width = Math.Max(x + 40, right + MermaidCanvas.Margin);
        var height = y + MermaidCanvas.Margin + 12;
        return new Diagram { Participants = ordered, Messages = messages, Autonumber = autonumber, Width = width, Height = height };
    }

    private static void EnsureParticipant(Dictionary<string, Participant> participants,
        Dictionary<string, string> aliases, string id)
    {
        if (!participants.ContainsKey(id))
        {
            participants[id] = new Participant { Id = id, Label = aliases.GetValueOrDefault(id, id) };
            aliases[id] = id;
        }
    }

    private static string? FrameLabel(string line)
    {
        foreach (var kind in new[] { "loop", "alt", "opt", "par", "rect", "critical", "break" })
        {
            if (line.StartsWith(kind + " ", StringComparison.OrdinalIgnoreCase) ||
                line.Equals(kind, StringComparison.OrdinalIgnoreCase))
                return kind + (line.Length > kind.Length ? " " + MermaidText.Decode(line[(kind.Length + 1)..]) : "");
        }
        return null;
    }

    private static (string From, string To, string Arrow, string Label, bool Activate, bool Deactivate)? ParseMessage(string line)
    {
        // Arrow patterns: ->>, -->>, ->, -->, -x, -), --x, --), ~>, ->-, -->>-
        var i = 0;
        while (i < line.Length && line[i] != ':' && line[i] != '-' && line[i] != '~')
            i++;
        if (i >= line.Length)
            return null;
        var from = line[..i].Trim();
        var rest = line[i..];
        var arrow = "";
        foreach (var candidate in new[] { "-->>", "->>", "-->", "->", "--x", "--)", "-x", "-)", "~>", "-", "--" })
        {
            if (rest.StartsWith(candidate, StringComparison.Ordinal))
            {
                arrow = candidate;
                break;
            }
        }
        if (arrow.Length == 0)
            return null;
        rest = rest[arrow.Length..];
        var deactivate = false;
        if (rest.StartsWith('-'))
        {
            deactivate = true;
            rest = rest[1..];
        }
        var toEnd = rest.IndexOf(':');
        var to = (toEnd >= 0 ? rest[..toEnd] : rest).Trim();
        var activate = false;
        if (to.StartsWith('+'))
        {
            activate = true;
            to = to[1..].Trim();
        }
        to = to.TrimStart('+').TrimEnd('-').Trim();
        var label = toEnd >= 0 ? MermaidText.Decode(rest[(toEnd + 1)..]) : "";
        if (from.Length == 0 || to.Length == 0)
            return null;
        return (from, to, arrow, label, activate, deactivate);
    }
}
