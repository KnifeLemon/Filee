// The icons beside a MindManager topic's text (MindMapDrawing), drawn by Filee: a task's progress (a clock face that
// fills up, a tick when done), priorities (a number in a coloured disc) and the stock icons people put on process maps:
// warning, question, information, tick, stop, no entry, flags, arrows, faces, money, clock, calendar, envelope, folder,
// note, house, padlock, magnifying glass, hourglass and traffic lights. They mean the same as MindManager's pictures but
// don't copy them. The file has only a stock icon's name; one not drawn here is written under the topic by its
// name instead (MindMapReader). An icon of the map's own is a picture file.
//
// Each is a group drawn on a grid of 16 × 16 and scaled into its box.

using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.MindMaps;

/// <summary>Draws the icons beside topics.</summary>
internal static class MindMapIcons
{
    private const float Grid = 16;

    private static readonly SKColor Blue = new(0x2F, 0x7E, 0xD8);
    private static readonly SKColor Green = new(0x2E, 0x9E, 0x3F);
    private static readonly SKColor Red = new(0xD9, 0x3A, 0x34);
    private static readonly SKColor Orange = new(0xEE, 0x86, 0x1E);
    private static readonly SKColor Yellow = new(0xF7, 0xB9, 0x1B);
    private static readonly SKColor Purple = new(0x8A, 0x52, 0xC4);
    private static readonly SKColor Dark = new(0x40, 0x46, 0x4D);
    private static readonly SKColor Paper = new(0xFD, 0xFD, 0xFA);

    private static readonly SKColor[] Priorities = [Red, Orange, Yellow, Green, Blue, Purple];

    private static readonly HashSet<string> Stock = new(StringComparer.Ordinal)
    {
        "ExclamationMark", "QuestionMark", "Information", "Check", "Stop", "NoEntry", "Dollar", "Euro",
        "FlagRed", "FlagBlue", "FlagGreen", "FlagBlack", "FlagOrange", "FlagYellow", "FlagPurple",
        "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "TwoEndArrow",
        "SmileyHappy", "SmileyNeutral", "SmileySad", "SmileyAngry", "SmileyScreaming",
        "Clock", "Calendar", "Letter", "Email", "Folder", "Note", "House", "PadlockLocked", "PadlockUnlocked", "MagnifyingGlass", "Hourglass", "TrafficLightsRed",
    };

    /// <summary>Whether the stock icon <paramref name="name"/> is drawn.</summary>
    public static bool Knows(string name) => Stock.Contains(name);

    /// <summary>The icon in <paramref name="box"/>; null for a picture that can't be read.</summary>
    public static SlideElement? Draw(MindIcon icon, SKRect box)
    {
        if (icon.Kind == MindIconKind.Picture)
            return Picture(icon.Name!, box);
        var group = new SlideGroup { Bounds = box, ChildBounds = new SKRect(0, 0, Grid, Grid) };
        var shapes = group.Children;
        switch (icon.Kind)
        {
            case MindIconKind.Progress when icon.Value >= 100:
                Tick(shapes);
                break;
            case MindIconKind.Progress:
                shapes.Add(Shape(Disc(8, 8, 6.5f), SKColors.White, Blue, 1.5f));
                if (icon.Value > 0)
                {
                    var slice = new SKPath();
                    slice.MoveTo(8, 8);
                    slice.ArcTo(new SKRect(1.5f, 1.5f, 14.5f, 14.5f), -90, icon.Value * 3.6f, forceMoveTo: false);
                    slice.Close();
                    shapes.Add(Shape(slice, Blue));
                }
                break;
            case MindIconKind.Priority:
                shapes.Add(Badge(icon.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), Priorities[Math.Clamp(icon.Value, 1, Priorities.Length) - 1]));
                break;
            default:
                Named(icon.Name ?? "", shapes);
                break;
        }
        return group;
    }

    private static SlideShape? Picture(string path, SKRect box)
    {
        try
        {
            return new SlideShape
            {
                Bounds = box,
                Paths = [new SlidePath(Box(0, 0, box.Width, box.Height), Stroke: false)],
                Fill = new PictureFill(new SlideImage(File.ReadAllBytes(path)), SKRect.Empty, SKRect.Empty),
                IsPicture = true,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Named(string name, List<SlideElement> shapes)
    {
        switch (name)
        {
            case "ExclamationMark":
                shapes.Add(Shape(Lines(8, 1, 15.5f, 14.5f, 0.5f, 14.5f), Yellow, Yellow, 1));
                shapes.Add(Shape(Lines(7, 5.5f, 9, 5.5f, 8.6f, 10.5f, 7.4f, 10.5f), Dark));
                shapes.Add(Shape(Disc(8, 12.4f, 1), Dark));
                break;
            case "QuestionMark":
                shapes.Add(Badge("?", Blue));
                break;
            case "Information":
                shapes.Add(Badge("i", Blue));
                break;
            case "Dollar":
                shapes.Add(Badge("$", Green));
                break;
            case "Euro":
                shapes.Add(Badge("€", Green));
                break;
            case "Check":
                Tick(shapes);
                break;
            case "Stop":
                shapes.Add(Shape(Lines(5, 1, 11, 1, 15, 5, 15, 11, 11, 15, 5, 15, 1, 11, 1, 5), Red));
                shapes.Add(Shape(Box(4, 7, 8, 2), SKColors.White));
                break;
            case "NoEntry":
                shapes.Add(Shape(Disc(8, 8, 7), Red));
                shapes.Add(Shape(Box(3.5f, 6.8f, 9, 2.4f), SKColors.White));
                break;
            case "ArrowUp":
                shapes.Add(Arrow(0));
                break;
            case "ArrowRight":
                shapes.Add(Arrow(90));
                break;
            case "ArrowDown":
                shapes.Add(Arrow(180));
                break;
            case "ArrowLeft":
                shapes.Add(Arrow(270));
                break;
            case "TwoEndArrow":
                shapes.Add(Shape(Lines(0.5f, 8, 5, 3.5f, 5, 6.5f, 11, 6.5f, 11, 3.5f, 15.5f, 8, 11, 12.5f, 11, 9.5f, 5, 9.5f, 5, 12.5f), Blue));
                break;
            case "Clock":
                shapes.Add(Shape(Disc(8, 8, 6.7f), Paper, Dark, 1.2f));
                shapes.Add(Shape(Lines(open: true, 8, 4, 8, 8, 10.8f, 9.6f), null, Dark, 1.2f));
                break;
            case "Calendar":
                shapes.Add(Shape(Box(1.5f, 2.5f, 13, 12), Paper, Dark, 1));
                shapes.Add(Shape(Box(1.5f, 2.5f, 13, 3.5f), Red));
                foreach (var (x, y) in new[] { (4f, 8f), (7.2f, 8f), (10.4f, 8f), (4f, 11f), (7.2f, 11f) })
                    shapes.Add(Shape(Box(x, y, 1.8f, 1.8f), Dark));
                break;
            case "Letter" or "Email":
                shapes.Add(Shape(Box(1, 3, 14, 10), Paper, Dark, 1));
                shapes.Add(Shape(Lines(open: true, 1, 3, 8, 9, 15, 3), null, Dark, 1));
                break;
            case "Folder":
                shapes.Add(Shape(Lines(1, 3, 6, 3, 7.5f, 5, 15, 5, 15, 13.5f, 1, 13.5f), Yellow, Orange, 0.8f));
                break;
            case "Note":
                shapes.Add(Shape(Lines(3, 1, 10, 1, 13, 4, 13, 15, 3, 15), Paper, Dark, 1));
                foreach (var y in new[] { 6f, 8.5f, 11f })
                    shapes.Add(Shape(Lines(open: true, 5, y, 11, y), null, Dark, 0.8f));
                break;
            case "House":
                shapes.Add(Shape(Box(3, 7, 10, 7.5f), Paper, Dark, 1));
                shapes.Add(Shape(Lines(8, 1.2f, 15.2f, 7.5f, 0.8f, 7.5f), Red));
                shapes.Add(Shape(Box(6.7f, 10, 2.6f, 4.5f), Dark));
                break;
            case "PadlockLocked" or "PadlockUnlocked":
                var open = name == "PadlockUnlocked";
                var shackle = new SKPath();
                shackle.MoveTo(4.7f, 8);
                shackle.LineTo(4.7f, 4.8f);
                shackle.ArcTo(new SKRect(4.7f, 1.6f, 11.3f, 8), 180, 180, forceMoveTo: false);
                shackle.LineTo(11.3f, open ? 5.8f : 8);
                shapes.Add(Shape(shackle, null, Dark, 1.6f));
                shapes.Add(Shape(Box(2.5f, 7.5f, 11, 7.5f), Yellow, Orange, 0.8f));
                break;
            case "MagnifyingGlass":
                shapes.Add(Shape(Lines(open: true, 10, 10, 14.5f, 14.5f), null, Dark, 2.4f));
                shapes.Add(Shape(Disc(6.7f, 6.7f, 5), Paper, Blue, 1.5f));
                break;
            case "Hourglass":
                shapes.Add(Shape(Lines(3, 1.5f, 13, 1.5f, 8.8f, 8, 13, 14.5f, 3, 14.5f, 7.2f, 8), Paper, Dark, 1.2f));
                shapes.Add(Shape(Lines(8, 10, 11.5f, 14, 4.5f, 14), Orange));
                break;
            case "TrafficLightsRed":
                shapes.Add(Shape(Box(4.5f, 0.5f, 7, 15), Dark));
                shapes.Add(Shape(Disc(8, 3.4f, 1.9f), Red));
                shapes.Add(Shape(Disc(8, 8, 1.9f), new SKColor(0x8A, 0x8F, 0x96)));
                shapes.Add(Shape(Disc(8, 12.6f, 1.9f), new SKColor(0x8A, 0x8F, 0x96)));
                break;
            case var flag when flag.StartsWith("Flag", StringComparison.Ordinal):
                shapes.Add(Shape(Lines(3.8f, 1.5f, 14, 4.8f, 3.8f, 8.4f), flag switch
                {
                    "FlagRed" => Red,
                    "FlagBlue" => Blue,
                    "FlagGreen" => Green,
                    "FlagOrange" => Orange,
                    "FlagYellow" => Yellow,
                    "FlagPurple" => Purple,
                    _ => Dark,
                }));
                shapes.Add(Shape(Lines(open: true, 3.2f, 1.2f, 3.2f, 15), null, Dark, 1.3f));
                break;
            case var face when face.StartsWith("Smiley", StringComparison.Ordinal):
                Face(face, shapes);
                break;
        }
    }

    private static void Face(string name, List<SlideElement> shapes)
    {
        shapes.Add(Shape(Disc(8, 8, 7), Yellow, Orange, 0.8f));
        shapes.Add(Shape(Disc(5.5f, 6.2f, 1), Dark));
        shapes.Add(Shape(Disc(10.5f, 6.2f, 1), Dark));
        if (name == "SmileyScreaming")
        {
            shapes.Add(Shape(Disc(8, 11, 2), Dark));
            return;
        }
        var bend = name switch { "SmileyHappy" => 3f, "SmileyNeutral" => 0f, _ => -3f };
        var mouth = new SKPath();
        mouth.MoveTo(4.8f, bend < 0 ? 11.8f : 10);
        mouth.QuadTo(8, (bend < 0 ? 11.8f : 10) + bend, 11.2f, bend < 0 ? 11.8f : 10);
        shapes.Add(Shape(mouth, null, Dark, 1.1f));
        if (name == "SmileyAngry")
        {
            shapes.Add(Shape(Lines(open: true, 3.8f, 3.6f, 6.8f, 4.9f), null, Dark, 1.1f));
            shapes.Add(Shape(Lines(open: true, 12.2f, 3.6f, 9.2f, 4.9f), null, Dark, 1.1f));
        }
    }

    private static void Tick(List<SlideElement> shapes)
    {
        shapes.Add(Shape(Disc(8, 8, 7), Green));
        shapes.Add(Shape(Lines(open: true, 4.5f, 8.3f, 7, 10.8f, 11.6f, 5.6f), null, SKColors.White, 1.8f));
    }

    private static SlideShape Arrow(float turn)
    {
        var arrow = Shape(Lines(8, 1, 14, 8, 10.2f, 8, 10.2f, 15, 5.8f, 15, 5.8f, 8, 2, 8), Blue);
        // Turned about the middle of the grid, not of the arrow's own box, so every direction is in the same place.
        arrow.Rotation = turn;
        var (dx, dy) = (arrow.Bounds.MidX - Grid / 2, arrow.Bounds.MidY - Grid / 2);
        if (dx != 0 || dy != 0)
        {
            var bounds = arrow.Bounds;
            bounds.Offset(-dx, -dy);
            arrow.Bounds = bounds;
        }
        return arrow;
    }

    /// <summary>A coloured disc with a character on it.</summary>
    private static SlideShape Badge(string text, SKColor color)
    {
        var badge = Shape(Disc(8, 8, 7.2f), color);
        var format = new HCharFormat(Bold: true, Size: 1050, Color: "#FFFFFF");
        var paragraph = new HParagraph { Format = MindMapDrawing.Centered, MarkFormat = format };
        paragraph.Inlines.Add(new HText(text, format));
        badge.Text = new SlideTextFrame { InsetLeft = 0, InsetRight = 0, InsetTop = 0, InsetBottom = 0, Anchor = TextAnchor.Middle, Wrap = false };
        badge.Text.Paragraphs.Add(paragraph);
        return badge;
    }

    /// <summary>A shape on the grid.</summary>
    private static SlideShape Shape(SKPath path, SKColor? fill, SKColor? line = null, float width = 1)
    {
        var bounds = path.Bounds;
        path.Offset(-bounds.Left, -bounds.Top);
        return new SlideShape
        {
            Bounds = bounds,
            Paths = [new SlidePath(path, fill is null ? PathFill.None : PathFill.Normal)],
            Fill = fill is { } color ? new SolidFill(color) : null,
            Line = line is { } stroke ? new SlideLine(new SolidFill(stroke), width, Cap: SKStrokeCap.Round, Join: SKStrokeJoin.Round) : null,
        };
    }

    private static SKPath Disc(float x, float y, float radius)
    {
        var path = new SKPath();
        path.AddCircle(x, y, radius);
        return path;
    }

    private static SKPath Box(float x, float y, float width, float height)
    {
        var path = new SKPath();
        path.AddRect(SKRect.Create(x, y, width, height));
        return path;
    }

    private static SKPath Lines(params float[] points) => Lines(open: false, points);

    private static SKPath Lines(bool open, params float[] points)
    {
        var path = new SKPath();
        path.MoveTo(points[0], points[1]);
        for (var i = 2; i + 1 < points.Length; i += 2)
            path.LineTo(points[i], points[i + 1]);
        if (!open)
            path.Close();
        return path;
    }
}
