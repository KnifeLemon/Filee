// XPS geometry: the abbreviated syntax ("F1 M 0,0 L 10,0 A 5,5 0 0 1 20,0 Z") and PathGeometry elements with
// PathFigure segments, both into an SKPath. XPS fills with the even-odd rule unless F1 or FillRule="NonZero" says
// otherwise.

using System.Globalization;
using System.Xml.Linq;
using SkiaSharp;

namespace Filee.Engines.Xps;

internal sealed partial class XpsRenderer
{
    /// <summary>A Data or Clip property as a path, or null when it is missing or doesn't read.</summary>
    private static SKPath? Geometry(XElement element, string propertyElement, string attribute, Scope scope) =>
        Property(element, propertyElement, attribute, scope) switch
        {
            string text => Abbreviated(text),
            XElement { Name.LocalName: "PathGeometry" } geometry => PathGeometry(geometry, scope),
            _ => null,
        };

    private static SKPath? PathGeometry(XElement geometry, Scope scope)
    {
        var path = (string?)geometry.Attribute("Figures") is { } figures ? Abbreviated(figures) ?? new SKPath() : new SKPath();
        if ((string?)geometry.Attribute("Figures") is null)
            path.FillType = SKPathFillType.EvenOdd;
        foreach (var figure in geometry.Elements().Where(e => e.Name.LocalName == "PathFigure"))
        {
            if (Point((string?)figure.Attribute("StartPoint")) is not { } start)
                continue;
            path.MoveTo(start);
            foreach (var segment in figure.Elements())
            {
                var points = Numbers((string?)segment.Attribute("Points")) ?? [];
                switch (segment.Name.LocalName)
                {
                    case "PolyLineSegment":
                        for (var i = 0; i + 1 < points.Count; i += 2)
                            path.LineTo((float)points[i], (float)points[i + 1]);
                        break;
                    case "PolyBezierSegment":
                        for (var i = 0; i + 5 < points.Count; i += 6)
                            path.CubicTo((float)points[i], (float)points[i + 1], (float)points[i + 2], (float)points[i + 3], (float)points[i + 4], (float)points[i + 5]);
                        break;
                    case "PolyQuadraticBezierSegment":
                        for (var i = 0; i + 3 < points.Count; i += 4)
                            path.QuadTo((float)points[i], (float)points[i + 1], (float)points[i + 2], (float)points[i + 3]);
                        break;
                    case "ArcSegment":
                        if (Point((string?)segment.Attribute("Point")) is { } end && Point((string?)segment.Attribute("Size")) is { } size)
                            Arc(path, size.X, size.Y, (float)Number(segment.Attribute("RotationAngle"), 0),
                                (string?)segment.Attribute("IsLargeArc") == "true", (string?)segment.Attribute("SweepDirection") == "Clockwise", end);
                        break;
                }
            }
            if ((string?)figure.Attribute("IsClosed") == "true")
                path.Close();
        }
        if ((string?)geometry.Attribute("FillRule") is { } rule)
            path.FillType = rule == "NonZero" ? SKPathFillType.Winding : SKPathFillType.EvenOdd;
        if (Transform(geometry, "PathGeometry.Transform", "Transform", scope) is { } transform)
            path.Transform(transform);
        return path;
    }

    private static void Arc(SKPath path, float rx, float ry, float rotation, bool large, bool clockwise, SKPoint end)
    {
        if (rx <= 0 || ry <= 0)
            path.LineTo(end);
        else
            path.ArcTo(rx, ry, rotation, large ? SKPathArcSize.Large : SKPathArcSize.Small,
                clockwise ? SKPathDirection.Clockwise : SKPathDirection.CounterClockwise, end.X, end.Y);
    }

    /// <summary>The abbreviated geometry syntax; null when it doesn't read.</summary>
    private static SKPath? Abbreviated(string text)
    {
        var tokens = new Tokens(text);
        var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        var current = SKPoint.Empty;
        var start = SKPoint.Empty;
        SKPoint? lastControl = null;
        var command = ' ';
        while (true)
        {
            if (tokens.Command() is { } next)
                command = next;
            else if (tokens.AtEnd)
                break;
            else if (command == ' ')
                return Fail(path);
            var relative = char.IsLower(command);
            var origin = relative ? current : SKPoint.Empty;
            switch (char.ToUpperInvariant(command))
            {
                case 'F':
                    if (tokens.Number() is not { } rule)
                        return Fail(path);
                    path.FillType = rule == 1 ? SKPathFillType.Winding : SKPathFillType.EvenOdd;
                    command = ' ';
                    continue;
                case 'M':
                    if (tokens.Pair() is not { } m)
                        return Fail(path);
                    current = start = m + origin;
                    path.MoveTo(current);
                    lastControl = null;
                    command = relative ? 'l' : 'L'; // more pairs after a move are lines
                    continue;
                case 'L':
                    if (tokens.Pair() is not { } l)
                        return Fail(path);
                    current = l + origin;
                    path.LineTo(current);
                    lastControl = null;
                    break;
                case 'H':
                    if (tokens.Number() is not { } h)
                        return Fail(path);
                    current = new SKPoint((float)h + origin.X, current.Y);
                    path.LineTo(current);
                    lastControl = null;
                    break;
                case 'V':
                    if (tokens.Number() is not { } v)
                        return Fail(path);
                    current = new SKPoint(current.X, (float)v + origin.Y);
                    path.LineTo(current);
                    lastControl = null;
                    break;
                case 'C':
                    if (tokens.Pair() is not { } c1 || tokens.Pair() is not { } c2 || tokens.Pair() is not { } c3)
                        return Fail(path);
                    path.CubicTo(c1 + origin, c2 + origin, c3 + origin);
                    lastControl = c2 + origin;
                    current = c3 + origin;
                    break;
                case 'S':
                    if (tokens.Pair() is not { } s2 || tokens.Pair() is not { } s3)
                        return Fail(path);
                    var reflected = lastControl is { } last ? new SKPoint(2 * current.X - last.X, 2 * current.Y - last.Y) : current;
                    path.CubicTo(reflected, s2 + origin, s3 + origin);
                    lastControl = s2 + origin;
                    current = s3 + origin;
                    break;
                case 'Q':
                    if (tokens.Pair() is not { } q1 || tokens.Pair() is not { } q2)
                        return Fail(path);
                    path.QuadTo(q1 + origin, q2 + origin);
                    lastControl = null;
                    current = q2 + origin;
                    break;
                case 'A':
                    if (tokens.Pair() is not { } radii || tokens.Number() is not { } angle || tokens.Number() is not { } large
                        || tokens.Number() is not { } sweep || tokens.Pair() is not { } a)
                        return Fail(path);
                    Arc(path, radii.X, radii.Y, (float)angle, large != 0, sweep != 0, a + origin);
                    lastControl = null;
                    current = a + origin;
                    break;
                case 'Z':
                    path.Close();
                    current = start;
                    lastControl = null;
                    command = ' ';
                    continue;
                default:
                    return Fail(path);
            }
        }
        return path;
    }

    private static SKPath? Fail(SKPath path)
    {
        path.Dispose();
        return null;
    }

    /// <summary>Reads the abbreviated syntax: command letters and numbers separated by spaces and commas.</summary>
    private sealed class Tokens(string text)
    {
        private int _at;

        public bool AtEnd
        {
            get
            {
                Skip();
                return _at >= text.Length;
            }
        }

        public char? Command()
        {
            Skip();
            if (_at < text.Length && char.IsLetter(text[_at]) && text[_at] is not ('e' or 'E'))
                return text[_at++];
            return null;
        }

        public double? Number()
        {
            Skip();
            var begin = _at;
            if (_at < text.Length && text[_at] is '+' or '-')
                _at++;
            while (_at < text.Length && (char.IsDigit(text[_at]) || text[_at] == '.'))
                _at++;
            if (_at < text.Length && text[_at] is 'e' or 'E')
            {
                _at++;
                if (_at < text.Length && text[_at] is '+' or '-')
                    _at++;
                while (_at < text.Length && char.IsDigit(text[_at]))
                    _at++;
            }
            if (double.TryParse(text.AsSpan(begin, _at - begin), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
                return value;
            _at = begin;
            return null;
        }

        public SKPoint? Pair() => Number() is { } x && Number() is { } y ? new SKPoint((float)x, (float)y) : null;

        private void Skip()
        {
            while (_at < text.Length && (char.IsWhiteSpace(text[_at]) || text[_at] == ','))
                _at++;
        }
    }
}
