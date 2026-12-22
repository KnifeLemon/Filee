// The shapes of a flowchart's nodes: how large one is around its text, its outline, where its text goes in it, and how
// far its border is from its middle where an edge meets it.

using SkiaSharp;

namespace Filee.Engines.Diagrams;

internal enum FlowSide
{
    Top,
    Bottom,
    Left,
    Right,
}

internal static class FlowchartShapes
{
    private const float PadX = 12;
    private const float PadY = 8;

    /// <summary>The bars of a subroutine, and the ring of a double circle, from the outline.</summary>
    private const float Bar = 6;
    private const float Ring = 4;

    /// <summary>The size of a node around text of <paramref name="text"/> size.</summary>
    public static SKSize Around(FlowShape shape, SKSize text)
    {
        var (w, h) = (Math.Max(text.Width, 8), Math.Max(text.Height, 10));
        switch (shape)
        {
            case FlowShape.Stadium:
                h += 2 * PadY;
                return new SKSize(Math.Max(w + 0.6f * h + PadX, h), h);
            case FlowShape.Subroutine:
                return new SKSize(w + 2 * (PadX + Bar), h + 2 * PadY);
            case FlowShape.Cylinder:
                w += 2 * PadX;
                return new SKSize(w, h + PadY + 4 * Lid(w));
            case FlowShape.Circle or FlowShape.DoubleCircle:
                var across = MathF.Sqrt(w * w + h * h) + PadX + (shape == FlowShape.DoubleCircle ? 2 * Ring : 0);
                return new SKSize(across, across);
            case FlowShape.Ellipse:
                return new SKSize(w * 1.35f + PadX, h * 1.45f + PadY);
            case FlowShape.Diamond:
                // The text's corners lie inside: w / width + h / height is less than 1.
                var width = w * 1.7f + 26;
                return new SKSize(width, h / (1 - w / width) + 12);
            case FlowShape.Hexagon:
                h += 2 * PadY;
                return new SKSize(w + 2 * Slant(shape, h) + PadX, h);
            case FlowShape.LeanRight or FlowShape.LeanLeft or FlowShape.Trapezoid or FlowShape.InvertedTrapezoid:
                h += 2 * PadY;
                return new SKSize(w + 1.5f * Slant(shape, h) + PadX, h);
            case FlowShape.Flag:
                h += 2 * PadY;
                return new SKSize(w + Slant(shape, h) + 2 * PadX, h);
            default:
                return new SKSize(Math.Max(w + 2 * PadX, 36), h + 2 * PadY);
        }
    }

    /// <summary>How far a side leans over a node's height.</summary>
    private static float Slant(FlowShape shape, float height) => height * shape switch
    {
        FlowShape.Hexagon => 0.3f,
        FlowShape.Flag => 0.3f,
        _ => 0.45f,
    };

    /// <summary>The height of a cylinder's lid from its middle.</summary>
    private static float Lid(float width) => Math.Clamp(width * 0.06f, 3, 9);

    /// <summary>How far the middle of the text is from the middle of the shape.</summary>
    public static SKPoint TextMiddle(FlowShape shape, SKSize size) => shape switch
    {
        FlowShape.Cylinder => new SKPoint(0, Lid(size.Width) * 0.8f),
        FlowShape.Flag => new SKPoint(Slant(shape, size.Height) / 2, 0),
        _ => SKPoint.Empty,
    };

    /// <summary>The outline of a node of <paramref name="size"/> from (0, 0), and lines drawn on it.</summary>
    public static (SKPath Outline, SKPath? Marks) Outline(FlowShape shape, SKSize size)
    {
        var (w, h) = (size.Width, size.Height);
        var box = new SKRect(0, 0, w, h);
        var path = new SKPath();
        SKPath? marks = null;
        var s = Slant(shape, h);
        void Corners(params SKPoint[] points) => path.AddPoly(points);
        switch (shape)
        {
            case FlowShape.Rounded:
                path.AddRoundRect(box, 6, 6);
                break;
            case FlowShape.Stadium:
                path.AddRoundRect(box, h / 2, h / 2);
                break;
            case FlowShape.Subroutine:
                path.AddRect(box);
                marks = new SKPath();
                marks.MoveTo(Bar, 0);
                marks.LineTo(Bar, h);
                marks.MoveTo(w - Bar, 0);
                marks.LineTo(w - Bar, h);
                break;
            case FlowShape.Cylinder:
                var lid = Lid(w);
                path.MoveTo(0, lid);
                path.ArcTo(new SKRect(0, 0, w, 2 * lid), 180, 180, false);
                path.LineTo(w, h - lid);
                path.ArcTo(new SKRect(0, h - 2 * lid, w, h), 0, 180, false);
                path.Close();
                marks = new SKPath();
                marks.AddArc(new SKRect(0, 0, w, 2 * lid), 0, 180);
                break;
            case FlowShape.Circle or FlowShape.Ellipse:
                path.AddOval(box);
                break;
            case FlowShape.DoubleCircle:
                path.AddOval(box);
                marks = new SKPath();
                marks.AddOval(SKRect.Inflate(box, -Ring, -Ring));
                break;
            case FlowShape.Diamond:
                Corners(new(w / 2, 0), new(w, h / 2), new(w / 2, h), new(0, h / 2));
                break;
            case FlowShape.Hexagon:
                Corners(new(s, 0), new(w - s, 0), new(w, h / 2), new(w - s, h), new(s, h), new(0, h / 2));
                break;
            case FlowShape.LeanRight:
                Corners(new(s, 0), new(w, 0), new(w - s, h), new(0, h));
                break;
            case FlowShape.LeanLeft:
                Corners(new(0, 0), new(w - s, 0), new(w, h), new(s, h));
                break;
            case FlowShape.Trapezoid:
                Corners(new(s, 0), new(w - s, 0), new(w, h), new(0, h));
                break;
            case FlowShape.InvertedTrapezoid:
                Corners(new(0, 0), new(w, 0), new(w - s, h), new(s, h));
                break;
            case FlowShape.Flag:
                Corners(new(0, 0), new(w, 0), new(w, h), new(0, h), new(s, h / 2));
                break;
            default:
                path.AddRect(box);
                break;
        }
        return (path, marks);
    }

    /// <summary>
    /// How far the border at <paramref name="side"/> is from the middle, <paramref name="at"/> along that side from its
    /// middle (to the right, or down).
    /// </summary>
    public static float Reach(FlowShape shape, SKSize size, FlowSide side, float at)
    {
        var upright = side is FlowSide.Top or FlowSide.Bottom;
        var (half, other) = upright ? (size.Height / 2, size.Width / 2) : (size.Width / 2, size.Height / 2);
        var along = Math.Min(Math.Abs(at), other);
        var s = Slant(shape, size.Height);
        // From 0 at the top to 1 at the bottom of a left or right side.
        var down = Math.Clamp((at + size.Height / 2) / Math.Max(1, size.Height), 0, 1);
        switch (shape)
        {
            case FlowShape.Circle or FlowShape.DoubleCircle or FlowShape.Ellipse:
                return half * MathF.Sqrt(Math.Max(0, 1 - along * along / (other * other)));
            case FlowShape.Diamond:
                return half * (1 - along / other);
            case FlowShape.Stadium:
                var radius = size.Height / 2;
                var into = upright ? along - (other - radius) : along;
                return into <= 0 ? half : half - radius + MathF.Sqrt(Math.Max(0, radius * radius - into * into));
            case FlowShape.Cylinder when upright:
                var lid = Lid(size.Width);
                return half - lid + lid * MathF.Sqrt(Math.Max(0, 1 - along * along / (other * other)));
            case FlowShape.Hexagon:
                return upright ? along <= other - s ? half : half * (other - along) / s : half - s * along / other;
            case FlowShape.LeanRight when !upright:
                return half - s * (side == FlowSide.Right ? down : 1 - down);
            case FlowShape.LeanLeft when !upright:
                return half - s * (side == FlowSide.Right ? 1 - down : down);
            case FlowShape.Trapezoid when !upright:
                return half - s * (1 - down);
            case FlowShape.InvertedTrapezoid when !upright:
                return half - s * down;
            case FlowShape.Flag when side == FlowSide.Left:
                return half - s * (1 - along / other);
            default:
                return half;
        }
    }
}
