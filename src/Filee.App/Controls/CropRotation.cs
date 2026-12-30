// The arithmetic of a tilted crop frame. A frame is the upright rectangle it would be at 0°, turned clockwise about its
// centre by an angle in degrees. Positions and sizes may be in any unit, as long as it is the same across and down
// (picture pixels, or screen points measured from the picture's top left).

using Avalonia;

namespace Filee.App.Controls;

public static class CropRotation
{
    /// <summary>With Shift held, the frame turns in steps of this many degrees.</summary>
    public const double Step = 15;

    private const double Slack = 1e-6;

    /// <summary>The same angle between -180 (excluded) and 180.</summary>
    public static double Normalize(double angle)
    {
        angle %= 360;
        if (angle > 180)
            angle -= 360;
        else if (angle <= -180)
            angle += 360;
        return angle;
    }

    /// <summary><paramref name="point"/> turned clockwise on screen about <paramref name="centre"/>.</summary>
    public static Point Turn(Point point, Point centre, double angle)
    {
        var radians = angle * Math.PI / 180;
        var (sin, cos) = Math.SinCos(radians);
        var x = point.X - centre.X;
        var y = point.Y - centre.Y;
        return new Point(centre.X + x * cos - y * sin, centre.Y + x * sin + y * cos);
    }

    /// <summary>The corners of the tilted frame, clockwise from the frame's own top left.</summary>
    public static Point[] Corners(Rect frame, double angle) =>
    [
        Turn(frame.TopLeft, frame.Center, angle),
        Turn(frame.TopRight, frame.Center, angle),
        Turn(frame.BottomRight, frame.Center, angle),
        Turn(frame.BottomLeft, frame.Center, angle),
    ];

    /// <summary>The size of the upright box around the tilted frame.</summary>
    public static Size Extent(Size frame, double angle)
    {
        var radians = angle * Math.PI / 180;
        var (sin, cos) = (Math.Abs(Math.Sin(radians)), Math.Abs(Math.Cos(radians)));
        return new Size(frame.Width * cos + frame.Height * sin, frame.Width * sin + frame.Height * cos);
    }

    /// <summary>Whether all of the tilted frame is on the picture.</summary>
    public static bool Fits(Rect frame, double angle, Size picture)
    {
        var box = Extent(frame.Size, angle);
        var c = frame.Center;
        return c.X - box.Width / 2 >= -Slack && c.X + box.Width / 2 <= picture.Width + Slack
            && c.Y - box.Height / 2 >= -Slack && c.Y + box.Height / 2 <= picture.Height + Slack;
    }

    /// <summary>
    /// The frame made to lie on the picture at this angle: shrunk about its centre (keeping its shape) only when it is
    /// too large, then moved inside only as far as needed.
    /// </summary>
    public static Rect Fit(Rect frame, double angle, Size picture)
    {
        var box = Extent(frame.Size, angle);
        if (box.Width <= 0 || box.Height <= 0 || Fits(frame, angle, picture))
            return frame;
        var scale = Math.Min(1, Math.Min(picture.Width / box.Width, picture.Height / box.Height));
        var (w, h) = (frame.Width * scale, frame.Height * scale);
        var (halfW, halfH) = (box.Width * scale / 2, box.Height * scale / 2);
        var x = Math.Clamp(frame.Center.X, halfW, Math.Max(halfW, picture.Width - halfW));
        var y = Math.Clamp(frame.Center.Y, halfH, Math.Max(halfH, picture.Height - halfH));
        return new Rect(x - w / 2, y - h / 2, w, h);
    }

    /// <summary>
    /// The result of dragging a handle of a tilted frame. <paramref name="local"/> is the resized rectangle worked out
    /// as if the frame were upright, turned about the centre of <paramref name="start"/>; the side held still stays
    /// still on screen. Growing stops where a corner reaches the picture's edge.
    /// </summary>
    public static Rect Resize(Rect start, Rect local, double angle, Size picture)
    {
        var centre = Turn(local.Center, start.Center, angle);
        var target = new Rect(centre.X - local.Width / 2, centre.Y - local.Height / 2, local.Width, local.Height);
        if (Fits(target, angle, picture))
            return target;
        double low = 0, high = 1;
        for (var i = 0; i < 30; i++)
        {
            var mid = (low + high) / 2;
            if (Fits(Between(start, target, mid), angle, picture))
                low = mid;
            else
                high = mid;
        }
        return Between(start, target, low);

        static Rect Between(Rect a, Rect b, double t) => new(
            a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t,
            a.Width + (b.Width - a.Width) * t, a.Height + (b.Height - a.Height) * t);
    }

    /// <summary>
    /// The angle of the frame while its handle is dragged from <paramref name="from"/> to <paramref name="to"/> around
    /// <paramref name="centre"/>. With <paramref name="steps"/> it lands on multiples of <see cref="Step"/>; without,
    /// on whole degrees.
    /// </summary>
    public static double Dragged(double startAngle, Point centre, Point from, Point to, bool steps)
    {
        var turned = Math.Atan2(to.Y - centre.Y, to.X - centre.X) - Math.Atan2(from.Y - centre.Y, from.X - centre.X);
        var angle = startAngle + turned * 180 / Math.PI;
        var step = steps ? Step : 1;
        return Normalize(Math.Round(angle / step) * step);
    }

    /// <summary>
    /// The tilted frame (in parts of a picture of this size) as the four corners to straighten, in parts of the picture.
    /// </summary>
    public static CropQuad Quad(Rect normalized, double angle, int width, int height)
    {
        var frame = new Rect(normalized.X * width, normalized.Y * height, normalized.Width * width, normalized.Height * height);
        var c = Corners(Fit(frame, angle, new Size(width, height)), angle);
        Point Part(Point p) => new(Math.Clamp(p.X / width, 0, 1), Math.Clamp(p.Y / height, 0, 1));
        return new CropQuad(Part(c[0]), Part(c[1]), Part(c[2]), Part(c[3]));
    }
}
