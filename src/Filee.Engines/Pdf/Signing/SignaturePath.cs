// The filled outline shared by the signature on screen and in the PDF, so both always show the same thing.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Pdf.Signing;

public enum PathVerb { Move, Line, Cubic, Close }

/// <summary>One drawing command. <see cref="End"/> is the point the command ends at.</summary>
public readonly record struct PathCommand(PathVerb Verb, PointD End = default, PointD Control1 = default, PointD Control2 = default);

/// <summary>
/// A filled outline (non-zero rule). It is the one shape format shared by the screen, the saved
/// signature and the PDF, so all three always show the same thing.
/// </summary>
public sealed class SignaturePath
{
    // Control point distance that makes a cubic curve match a quarter of a circle.
    private const double Kappa = 0.5522847498;

    private readonly List<PathCommand> _commands = [];

    public IReadOnlyList<PathCommand> Commands => _commands;

    public void MoveTo(PointD p) => _commands.Add(new(PathVerb.Move, p));
    public void LineTo(PointD p) => _commands.Add(new(PathVerb.Line, p));
    public void CubicTo(PointD c1, PointD c2, PointD p) => _commands.Add(new(PathVerb.Cubic, p, c1, c2));
    public void Close() => _commands.Add(new(PathVerb.Close));

    /// <summary>Adds a filled circle.</summary>
    public void AddCircle(PointD c, double r)
    {
        var k = r * Kappa;
        MoveTo(new(c.X + r, c.Y));
        CubicTo(new(c.X + r, c.Y + k), new(c.X + k, c.Y + r), new(c.X, c.Y + r));
        CubicTo(new(c.X - k, c.Y + r), new(c.X - r, c.Y + k), new(c.X - r, c.Y));
        CubicTo(new(c.X - r, c.Y - k), new(c.X - k, c.Y - r), new(c.X, c.Y - r));
        CubicTo(new(c.X + k, c.Y - r), new(c.X + r, c.Y - k), new(c.X + r, c.Y));
        Close();
    }

    /// <summary>
    /// Adds the straight body between two circles. It always winds the same way as
    /// <see cref="AddCircle"/>, so overlapping pieces never cancel out.
    /// </summary>
    public void AddSegment(PointD a, double radiusA, PointD b, double radiusB)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1e-6) return;
        var nx = -dy / length;
        var ny = dx / length;
        MoveTo(new(a.X - nx * radiusA, a.Y - ny * radiusA));
        LineTo(new(b.X - nx * radiusB, b.Y - ny * radiusB));
        LineTo(new(b.X + nx * radiusB, b.Y + ny * radiusB));
        LineTo(new(a.X + nx * radiusA, a.Y + ny * radiusA));
        Close();
    }

    /// <summary>Adds a polyline of constant width with round ends and corners.</summary>
    public void AddPolyline(double width, params ReadOnlySpan<PointD> points)
    {
        for (var i = 0; i < points.Length; i++)
        {
            if (i > 0) AddSegment(points[i - 1], width / 2, points[i], width / 2);
            AddCircle(points[i], width / 2);
        }
    }

    /// <summary>Bounds of every point, control points included.</summary>
    public RectD Bounds()
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var c in _commands)
        {
            if (c.Verb == PathVerb.Close) continue;
            Include(c.End);
            if (c.Verb != PathVerb.Cubic) continue;
            Include(c.Control1);
            Include(c.Control2);
        }
        return minX > maxX ? default : new(minX, minY, maxX - minX, maxY - minY);

        void Include(PointD p)
        {
            minX = Math.Min(minX, p.X);
            maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y);
            maxY = Math.Max(maxY, p.Y);
        }
    }

    /// <summary>Returns a copy with every point moved by <paramref name="map"/>.</summary>
    public SignaturePath Map(Func<PointD, PointD> map)
    {
        var result = new SignaturePath();
        foreach (var c in _commands)
        {
            result._commands.Add(c.Verb switch
            {
                PathVerb.Close => c,
                PathVerb.Cubic => new(c.Verb, map(c.End), map(c.Control1), map(c.Control2)),
                _ => new(c.Verb, map(c.End)),
            });
        }
        return result;
    }

    /// <summary>Writes the path as SVG path data with absolute M, L, C and Z commands.</summary>
    public string ToSvg()
    {
        var sb = new StringBuilder();
        foreach (var c in _commands)
        {
            switch (c.Verb)
            {
                case PathVerb.Move: sb.Append('M'); Write(c.End); break;
                case PathVerb.Line: sb.Append('L'); Write(c.End); break;
                case PathVerb.Cubic: sb.Append('C'); Write(c.Control1); Write(c.Control2); Write(c.End); break;
                case PathVerb.Close: sb.Append("Z "); break;
            }
        }
        return sb.ToString().TrimEnd();

        void Write(PointD p) => sb.Append(CultureInfo.InvariantCulture, $"{p.X:0.###} {p.Y:0.###} ");
    }

    /// <summary>Reads what <see cref="ToSvg"/> writes. It is not a general SVG parser.</summary>
    /// <exception cref="FormatException">The data holds an unknown command or a broken number.</exception>
    public static SignaturePath Parse(string data)
    {
        var path = new SignaturePath();
        var i = 0;
        while (true)
        {
            SkipSpaces();
            if (i >= data.Length) return path;
            switch (data[i++])
            {
                case 'M': path.MoveTo(Point()); break;
                case 'L': path.LineTo(Point()); break;
                case 'C': path.CubicTo(Point(), Point(), Point()); break;
                case 'Z': path.Close(); break;
                default: throw new FormatException($"Unexpected path command at {i - 1}.");
            }
        }

        void SkipSpaces()
        {
            while (i < data.Length && data[i] == ' ') i++;
        }

        PointD Point() => new(Number(), Number());

        double Number()
        {
            SkipSpaces();
            var start = i;
            while (i < data.Length && (char.IsAsciiDigit(data[i]) || data[i] is '-' or '.')) i++;
            return double.Parse(data.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
