// What a MindManager map (#2375) says about its drawing beyond the other maps, so that a flowchart of free topics looks as
// it does in the app: the size of a topic's box from its text width, margins and shape (Arrange), icons on the text's
// first line, arrows between free topics from the side the file names along its route (Route), the topics written on an
// arrow (WriteOn), and the shapes, swimlanes and tables behind the topics (Backdrop).
//
// - A diamond is 1.3 times as wide as high and just holds its content; a capsule is its height wider than its content.
//   Text wraps at the topic's own width, so a box can differ a little from the app's when a font is missing.
// - Arrows to or from the central topic's branches take the drawing's own curve: Filee lays those out itself, so the
//   route the file gives would cross other topics.
// - Right-angled arrows leave and reach the middle of the side their handle points to (or the point the file gives on
//   it) with the fewest and shortest pieces; they don't look for a way around other topics, as MindManager's automatic
//   routing does. An arrow's text is in the middle of its line, on the map's background.
// - Not drawn: line jumps, shadows, 3D looks and background pictures.

using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Markup;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.MindMaps;

internal sealed partial class MindMapDrawing
{
    /// <summary>The side of an icon beside a topic's text, the space between two and before the text.</summary>
    private const float IconSide = 12.5f;
    private const float IconGap = 2;
    private const float IconSpace = 4;

    /// <summary>Icons of one topic drawn at most.</summary>
    private const int MaxIcons = 40;

    /// <summary>Lines of dates, properties and table rows drawn under a topic at most; the outline has them all.</summary>
    private const int MaxInfoLines = 100;

    /// <summary>The longest side of a picture the file gives a size.</summary>
    private const float MaxFilePicture = 2000;

    /// <summary>A diamond's width over its height, and the space between its content and its sides (1 mm).</summary>
    private const float DiamondShape = 1.3f;
    private const float DiamondPad = MindManagerStyles.PointsPerMm;

    /// <summary>How far a right-angled arrow goes straight out of a topic before it may turn back.</summary>
    private const float Stub = 14;

    /// <summary>The length an extra corner is worth when choosing an arrow's route.</summary>
    private const float Corner = 30;

    /// <summary>The smallest arrowhead, in points.</summary>
    private const float ArrowHead = 7;

    // ───────────────────────── Size ─────────────────────────

    /// <summary>The width a topic's text wraps at.</summary>
    private static float WrapWidth(MindBox room, Node node)
    {
        if (room.Fixed is { } box)
        {
            var share = node.Shape is TopicShape.Diamond or TopicShape.Ellipse or TopicShape.Circle ? 0.6f : 1;
            return Math.Max(IconSide * 2, (box.Width - room.Margins.Left - room.Margins.Right) * share - IconsWidth(node, text: true) - node.NoteWidth);
        }
        return room.TextWidth ?? Unbounded;
    }

    /// <summary>The width of the longest word, which a box is made wide enough for; words of scripts without spaces break anywhere.</summary>
    private float LongestWord(string text, HCharFormat format)
    {
        var word = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length <= 40 && !w.Any(c => c >= 0x2E80)).MaxBy(w => w.Length);
        if (word is null)
            return 0;
        var paragraph = new HParagraph { Format = Centered, MarkFormat = format };
        paragraph.Inlines.Add(new HText(word, format));
        var box = _layouter.Layout(paragraph, Unbounded);
        return box.Lines.Count == 0 ? 0 : box.Lines.Max(l => l.Width) + 2;
    }

    private static float IconsWidth(Node node, bool text)
    {
        var count = Math.Min(node.Topic.Icons.Count, MaxIcons);
        return count == 0 ? 0 : count * IconSide + (count - 1) * IconGap + (text ? IconSpace : 0);
    }

    /// <summary>Places a topic's icons, text and picture beside each other and sizes its box around them.</summary>
    private void Arrange(Node node, MindBox room, float fontSize)
    {
        var icons = IconsWidth(node, node.Text is not null);
        var firstLine = Math.Min(node.TextSize.Height, fontSize * 1.33f);
        var line = new SKSize(icons + node.TextSize.Width, Math.Max(node.TextSize.Height, icons > 0 ? IconSide : 0));
        var iconTop = node.Text is null ? 0 : Math.Max(0, (firstLine - IconSide) / 2);
        var picture = node.PictureSize;
        var gap = node.Picture is not null && line.Width > 0 ? IconSpace : 0;
        SKPoint lineAt, pictureAt;
        if (room.Picture is PicturePlace.Left or PicturePlace.Right)
        {
            node.Content = new SKSize(line.Width + gap + picture.Width, Math.Max(line.Height, picture.Height));
            var before = room.Picture == PicturePlace.Left ? picture.Width + gap : 0;
            lineAt = new SKPoint(before, (node.Content.Height - line.Height) / 2);
            pictureAt = new SKPoint(room.Picture == PicturePlace.Left ? 0 : line.Width + gap, (node.Content.Height - picture.Height) / 2);
        }
        else
        {
            node.Content = new SKSize(Math.Max(line.Width, picture.Width), line.Height + gap + picture.Height);
            lineAt = new SKPoint((node.Content.Width - line.Width) / 2, room.Picture == PicturePlace.Above ? picture.Height + gap : 0);
            pictureAt = new SKPoint((node.Content.Width - picture.Width) / 2, room.Picture == PicturePlace.Above ? 0 : line.Height + gap);
        }
        node.IconsAt = new SKPoint(lineAt.X, lineAt.Y + iconTop);
        node.TextAt = new SKPoint(lineAt.X + icons, lineAt.Y + (line.Height - node.TextSize.Height) / 2);
        node.PictureAt = pictureAt;

        // An empty topic is a small box, not a dot.
        var inner = new SKSize(Math.Max(node.Content.Width + node.NoteWidth, node.Content.Width > 0 ? 0 : fontSize * 3), Math.Max(node.Content.Height, fontSize * 1.33f));
        var w = inner.Width + room.Margins.Left + room.Margins.Right;
        var h = Math.Max(inner.Height + room.Margins.Top + room.Margins.Bottom, room.MinHeight);
        var diamond = inner.Width + 2 * DiamondPad + DiamondShape * (inner.Height + 2 * DiamondPad);
        var size = node.Shape switch
        {
            TopicShape.Diamond => new SKSize(diamond, diamond / DiamondShape),
            TopicShape.Ellipse => new SKSize(w * 1.3f, h * 1.4f),
            TopicShape.Circle => new SKSize(MathF.Sqrt(w * w + h * h), MathF.Sqrt(w * w + h * h)),
            TopicShape.Stadium => new SKSize(w + h, h),
            TopicShape.Hexagon => new SKSize(w + h * 0.8f, h),
            TopicShape.Octagon => new SKSize(w + h * 0.3f, h),
            TopicShape.Parallelogram => new SKSize(w + h * 1.2f, h),
            TopicShape.PredefinedProcess => new SKSize(w / 0.75f, h),
            TopicShape.Database => new SKSize(w, h * 1.6f),
            TopicShape.Document => new SKSize(w, h * 1.45f),
            _ => new SKSize(w, h),
        };
        // A card of a fixed size grows down when its text needs it.
        node.Size = room.Fixed is { } box ? new SKSize(box.Width, Math.Max(box.Height, h)) : size;
    }

    // ───────────────────────── Places ─────────────────────────

    /// <summary>
    /// How far to move a floating topic off the branches it would cover: these are laid out by Filee, so where the app had
    /// room Filee's may not have any. Straight up or down, the shorter way; nowhere when there are too many to look at.
    /// </summary>
    private static SKPoint OffBranches(SKRect box, List<SKRect> branches, int floating)
    {
        if (branches.Count == 0 || (long)branches.Count * floating > MaxLabelChecks || !branches.Any(b => b.IntersectsWith(box)))
            return SKPoint.Empty;
        float Free(int side)
        {
            var moved = box;
            // Every step passes at least one box, those in its way only.
            foreach (var branch in branches.Where(b => b.Left < box.Right && b.Right > box.Left).OrderBy(b => side > 0 ? b.Top : -b.Bottom))
            {
                if (branch.IntersectsWith(moved))
                    moved.Offset(0, side > 0 ? branch.Bottom + 12 - moved.Top : branch.Top - 12 - moved.Bottom);
            }
            return moved.Top - box.Top;
        }
        var (up, down) = (Free(-1), Free(1));
        return new SKPoint(0, -up < down ? up : down);
    }

    // ───────────────────────── Arrows ─────────────────────────

    /// <summary>Draws an arrow along the file's route; its line, for what is written on it.</summary>
    private static SKPath Route(MindRoute route, Node from, Node to, MindStyle style, SKColor color, float width, Action<SlideElement> add)
    {
        var (start, out0) = Attach(from, route.From, new SKPoint(to.Box.MidX, to.Box.MidY));
        var (end, out1) = Attach(to, route.To, new SKPoint(from.Box.MidX, from.Box.MidY));
        SKPoint Handle(MindRouteEnd e, SKPoint direction)
        {
            if (e.Handle != SKPoint.Empty)
                return new SKPoint(Math.Clamp(e.Handle.X, -5000, 5000), Math.Clamp(e.Handle.Y, -5000, 5000));
            var reach = Math.Clamp(SKPoint.Distance(start, end) * 0.35f, 10, 200);
            return new SKPoint(direction.X * reach, direction.Y * reach);
        }

        var path = new SKPath();
        path.MoveTo(start);
        switch (route.Shape)
        {
            case MindRouteShape.RightAngle:
                foreach (var point in Elbows(start, out0, end, out1).Skip(1))
                    path.LineTo(point);
                break;
            case MindRouteShape.Angled:
                path.LineTo(start + Handle(route.From, out0));
                path.LineTo(end + Handle(route.To, out1));
                path.LineTo(end);
                break;
            case MindRouteShape.Curve:
                path.CubicTo(start + Handle(route.From, out0), end + Handle(route.To, out1), end);
                break;
            default:
                path.LineTo(end);
                break;
        }

        var head = Math.Max(3, ArrowHead / width);
        LineEnd Head(LineEndKind? kind) => new(kind ?? LineEndKind.None, head, head);
        add(Stroke(new SKPath(path), new SlideLine(new SolidFill(color), width, Dash: style.Dashed == true ? [4, 3] : null,
            Join: route.Shape == MindRouteShape.RightAngle ? SKStrokeJoin.Miter : SKStrokeJoin.Round,
            Head: Head(style.ArrowStart), Tail: Head(style.ArrowEnd ?? LineEndKind.Triangle))));

        return path;
    }

    /// <summary>Whether a topic is a floating one or under one, so that it is where the file puts it.</summary>
    private static bool Free(Node node)
    {
        while (node.Parent is { } parent)
            node = parent;
        return node.Role == Role.Floating;
    }

    /// <summary>
    /// The topics written on an arrow: spread over its line, each moved along it to where it covers no topic (while that
    /// is quick to find).
    /// </summary>
    private void WriteOn(SKPath way, MindMapReader.Sheet sheet, IReadOnlyList<MindMapReader.Topic> topics, List<SKRect> boxes, int links, List<SlideElement> labels)
    {
        if (topics.Count == 0)
            return;
        using var measure = new SKPathMeasure(way, false);
        for (var i = 0; i < topics.Count; i++)
        {
            if (++_topics > MaxTopics)
                throw DocumentLimits.Exceeded($"The mind map has more than {DocumentLimits.Count(MaxTopics)} topics to draw.");
            var label = new Node(topics[i], null, Role.Callout);
            Resolve(sheet, [label]);
            if (label.Shape == TopicShape.None && label.Fill.Alpha == 0)
            {
                // Text alone, close to the line it interrupts.
                label.Fill = sheet.Background ?? SKColors.White;
                if (label.Topic.Style.Box is { } room)
                    label.Topic.Style = label.Topic.Style with { Box = room with { Margins = new SKRect(3, 1, 3, 1) } };
            }
            Measure(label);
            var middle = (i + 1f) / (topics.Count + 1);
            foreach (var t in topics.Count == 1 && (long)links * boxes.Count <= MaxLabelChecks ? Along : [middle])
            {
                var at = measure.GetPosition(measure.Length * t, out var point) ? point : way[0];
                var box = Centred(label.Size, at);
                if (t == Along[0] || topics.Count > 1)
                    label.Box = box; // where it stays when there is no better place
                if (!boxes.Any(b => b.IntersectsWith(box)))
                {
                    label.Box = box;
                    break;
                }
            }
            DrawTopic(label, labels.Add);
        }
    }

    /// <summary>
    /// Where an arrow meets a topic, and the direction straight out of it there: on the side its handle points to (else
    /// the one facing <paramref name="other"/>), in its middle or as far from it as the file says.
    /// </summary>
    private static (SKPoint At, SKPoint Out) Attach(Node node, MindRouteEnd end, SKPoint other)
    {
        var box = node.Box;
        var centre = new SKPoint(box.MidX, box.MidY);
        var (dx, dy) = end.Handle != SKPoint.Empty
            ? (end.Handle.X, end.Handle.Y)
            : ((other.X - centre.X) / Math.Max(1, box.Width), (other.Y - centre.Y) / Math.Max(1, box.Height));
        var (halfWidth, halfHeight) = (box.Width / 2, box.Height / 2);
        if (Math.Abs(dx) >= Math.Abs(dy))
        {
            var side = dx < 0 ? -1 : 1;
            var along = Math.Clamp(end.At.Y, -halfHeight, halfHeight);
            return (new SKPoint(centre.X + side * halfWidth * Rim(node.Shape, along / Math.Max(1, halfHeight)), centre.Y + along), new SKPoint(side, 0));
        }
        else
        {
            var side = dy < 0 ? -1 : 1;
            var along = Math.Clamp(end.At.X, -halfWidth, halfWidth);
            return (new SKPoint(centre.X + along, centre.Y + side * halfHeight * Rim(node.Shape, along / Math.Max(1, halfWidth))), new SKPoint(0, side));
        }
    }

    /// <summary>How far out a shape's edge is (1: its box's) at a place along the side from its middle (−1 to 1).</summary>
    private static float Rim(TopicShape shape, float along) => shape switch
    {
        TopicShape.Diamond => 1 - Math.Min(1, Math.Abs(along)),
        TopicShape.Ellipse or TopicShape.Circle => MathF.Sqrt(Math.Max(0, 1 - along * along)),
        _ => 1,
    };

    /// <summary>
    /// The corners of a right-angled line from <paramref name="a"/> (leaving along <paramref name="outA"/>) to
    /// <paramref name="b"/> (reached against <paramref name="outB"/>): the shortest with the fewest corners.
    /// </summary>
    internal static List<SKPoint> Elbows(SKPoint a, SKPoint outA, SKPoint b, SKPoint outB)
    {
        var qa = new SKPoint(a.X + outA.X * Stub, a.Y + outA.Y * Stub);
        var qb = new SKPoint(b.X + outB.X * Stub, b.Y + outB.Y * Stub);
        List<SKPoint>? best = null;
        var least = float.MaxValue;
        void Try(params SKPoint[] points)
        {
            var corners = new List<SKPoint> { points[0] };
            foreach (var point in points.Skip(1))
            {
                if (SKPoint.Distance(point, corners[^1]) < 0.01f)
                    continue;
                // Two pieces the same way are one.
                if (corners.Count > 1 && Direction(corners[^2], corners[^1]) == Direction(corners[^1], point))
                    corners.RemoveAt(corners.Count - 1);
                corners.Add(point);
            }
            if (corners.Count < 2)
                return;
            var cost = (corners.Count - 2) * Corner;
            for (var i = 1; i < corners.Count; i++)
            {
                var step = Direction(corners[i - 1], corners[i]);
                if (step == SKPoint.Empty || i > 1 && step + Direction(corners[i - 2], corners[i - 1]) == SKPoint.Empty)
                    return; // slanted, or back over itself
                cost += SKPoint.Distance(corners[i - 1], corners[i]);
            }
            if (Direction(corners[0], corners[1]) != outA || Direction(corners[^1], corners[^2]) != outB || cost >= least)
                return;
            (best, least) = (corners, cost);
        }

        Try(a, b);
        Try(a, new SKPoint(a.X, b.Y), b);
        Try(a, new SKPoint(b.X, a.Y), b);
        foreach (var x in new[] { (a.X + b.X) / 2, Math.Max(qa.X, qb.X), Math.Min(qa.X, qb.X) })
            Try(a, new SKPoint(x, a.Y), new SKPoint(x, b.Y), b);
        foreach (var y in new[] { (a.Y + b.Y) / 2, Math.Max(qa.Y, qb.Y), Math.Min(qa.Y, qb.Y) })
            Try(a, new SKPoint(a.X, y), new SKPoint(b.X, y), b);
        Try(a, qa, new SKPoint(qa.X, qb.Y), qb, b);
        Try(a, qa, new SKPoint(qb.X, qa.Y), qb, b);
        // Between the two, or around them.
        foreach (var y in new[] { (qa.Y + qb.Y) / 2, Math.Min(qa.Y, qb.Y) - 3 * Stub, Math.Max(qa.Y, qb.Y) + 3 * Stub })
            Try(a, qa, new SKPoint(qa.X, y), new SKPoint(qb.X, y), qb, b);
        foreach (var x in new[] { (qa.X + qb.X) / 2, Math.Min(qa.X, qb.X) - 3 * Stub, Math.Max(qa.X, qb.X) + 3 * Stub })
            Try(a, qa, new SKPoint(x, qa.Y), new SKPoint(x, qb.Y), qb, b);
        return best ?? [a, b];
    }

    /// <summary>The direction of a horizontal or vertical step (a point off it is taken as on it); empty for a slanted one.</summary>
    private static SKPoint Direction(SKPoint from, SKPoint to)
    {
        var (dx, dy) = (to.X - from.X, to.Y - from.Y);
        return Math.Abs(dy) <= 1 && Math.Abs(dx) > Math.Abs(dy) ? new SKPoint(Math.Sign(dx), 0)
            : Math.Abs(dx) <= 1 && Math.Abs(dy) > Math.Abs(dx) ? new SKPoint(0, Math.Sign(dy))
            : SKPoint.Empty;
    }

    // ───────────────────────── Behind the topics ─────────────────────────

    private void Backdrop(MindBackdrop backdrop, Action<SlideElement> add)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Mark();
        var style = backdrop.Style;
        var bounds = backdrop.Bounds;
        var (w, h) = (bounds.Width, bounds.Height);
        SlideFill? fill = style.Fill is { Alpha: > 0 } color && backdrop.Kind is not ("CurlyBracket" or "Divider") ? new SolidFill(color) : null;
        var stroke = style.LineColor is { Alpha: > 0 } lineColor
            ? new SlideLine(new SolidFill(lineColor), Math.Clamp(style.LineWidth ?? 1, 0.25f, 24), Dash: style.Dashed == true ? [4, 3] : null)
            : null;

        SlideShape Shape(IReadOnlyList<SlidePath> paths) => new()
        {
            Bounds = bounds,
            Rotation = backdrop.Rotation,
            FlipHorizontal = backdrop.FlipHorizontal,
            FlipVertical = backdrop.FlipVertical ^ backdrop.Kind == "Funnel",
            Paths = fill is null ? [.. paths.Select(p => p with { Fill = PathFill.None })] : paths,
            Fill = fill,
            Line = stroke,
        };

        if (backdrop.Kind == "Divider")
        {
            var line = new SKPath();
            line.MoveTo(0, w >= h ? h / 2 : 0);
            line.LineTo(w >= h ? w : w / 2, w >= h ? h / 2 : h);
            if (w < h)
                line.Offset(w / 2, 0);
            add(Shape([new SlidePath(line, PathFill.None)]));
            return;
        }
        if (backdrop.Kind == "Image")
        {
            if (backdrop.Picture is { } path && Picture(path, new SKSize(w, h), Math.Max(w, h)) is (var image, _))
            {
                var frame = new SKPath();
                frame.AddRect(new SKRect(0, 0, w, h));
                add(new SlideShape
                {
                    Bounds = bounds,
                    Rotation = backdrop.Rotation,
                    FlipHorizontal = backdrop.FlipHorizontal,
                    FlipVertical = backdrop.FlipVertical,
                    Paths = [new SlidePath(frame, Stroke: false)],
                    Fill = new PictureFill(image, SKRect.Empty, SKRect.Empty),
                    IsPicture = true,
                });
            }
            return;
        }

        if (backdrop.Kind != "Text")
        {
            var preset = backdrop.Kind switch
            {
                "Circle" => "ellipse",
                "IsoscelesTriangle" => "triangle",
                "RightAngleTriangle" => "rtTriangle",
                "RightArrow" => "rightArrow",
                "BlockArrow" => "homePlate",
                "Chevron" => "chevron",
                "Explosion" => "irregularSeal1",
                "Star4" => "star4",
                "Star5" => "star5",
                "CurlyBracket" => "rightBrace",
                "TextBubble" => "wedgeRoundRectCallout",
                "Trapeze" or "Funnel" => "trapezoid",
                "Parallelogram" => "parallelogram",
                _ => null,
            };
            if (preset is not null)
            {
                add(Shape(Preset(preset, w, h)));
            }
            else
            {
                var box = new SKPath();
                var radius = Math.Min(backdrop.Radius, Math.Min(w, h) / 2);
                box.AddRoundRect(new SKRect(0, 0, w, h), radius, radius);
                add(Shape([new SlidePath(box)]));
                Lanes(backdrop, stroke, add);
            }
        }
        // A frame's title at its top, a text in its middle.
        if (backdrop.Text is { } text)
            add(Words(text, bounds, style, backdrop.Kind is "Swimlanes" or "Table" ? TextAnchor.Top : TextAnchor.Middle, HAlign.Center));
    }

    /// <summary>The lines between swimlanes or cells, and their titles: at the left of a horizontal lane, at the top of a vertical one, in the middle of a cell.</summary>
    private static void Lanes(MindBackdrop backdrop, SlideLine? stroke, Action<SlideElement> add)
    {
        var bounds = backdrop.Bounds;
        var rows = Edges(backdrop.Rows, bounds.Top, bounds.Height);
        var columns = Edges(backdrop.Columns, bounds.Left, bounds.Width);
        if (stroke is not null)
        {
            foreach (var y in rows.Skip(1).SkipLast(1))
                Between(new SKPoint(bounds.Left, y), new SKPoint(bounds.Right, y));
            foreach (var x in columns.Skip(1).SkipLast(1))
                Between(new SKPoint(x, bounds.Top), new SKPoint(x, bounds.Bottom));
        }
        foreach (var (row, column, text) in backdrop.Titles)
        {
            if (row + 1 >= rows.Count || column + 1 >= columns.Count)
                continue;
            var cell = new SKRect(columns[column], rows[row], columns[column + 1], rows[row + 1]);
            var (anchor, align) = backdrop.Kind == "Table" ? (TextAnchor.Middle, HAlign.Center)
                : backdrop.Rows.Count > 0 ? (TextAnchor.Middle, HAlign.Left) : (TextAnchor.Top, HAlign.Center);
            if (backdrop.Kind != "Table" && backdrop.Rows.Count > 0)
                cell.Right = cell.Left + Math.Max(40, cell.Width / 6);
            add(Words(text, cell, backdrop.Style, anchor, align));
        }

        void Between(SKPoint from, SKPoint to)
        {
            var line = new SKPath();
            line.MoveTo(from);
            line.LineTo(to);
            add(Stroke(line, stroke!));
        }

        static List<float> Edges(IReadOnlyList<float> shares, float start, float length)
        {
            var edges = new List<float> { start };
            foreach (var share in shares.Count > 0 ? shares : [1f])
                edges.Add(edges[^1] + share * length);
            return edges;
        }
    }

    private static SlideShape Words(string text, SKRect bounds, MindStyle style, TextAnchor anchor, HAlign align)
    {
        var format = new HCharFormat(Bold: style.Bold, Italic: style.Italic, Size: (int)Math.Round(Math.Clamp(style.FontSize ?? 12, 4, 120) * 100), Font: style.Font,
            Color: Hex(style.TextColor is { Alpha: > 0 } color ? color : DarkText));
        var frame = new SlideTextFrame { InsetLeft = 4, InsetRight = 4, InsetTop = 3, InsetBottom = 3, Anchor = anchor };
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n').Take(MaxInfoLines))
        {
            var paragraph = new HParagraph { Format = Centered with { Align = align }, MarkFormat = format };
            paragraph.Inlines.Add(new HText(line, format));
            frame.Paragraphs.Add(paragraph);
        }
        return new SlideShape { Bounds = bounds, Text = frame };
    }
}
