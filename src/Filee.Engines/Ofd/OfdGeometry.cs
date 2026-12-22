// Paths of an OFD (AbbreviatedData, GB/T 33190-2016 §9): "S x y" and "M x y" move, "L x y" draws a line, "Q" a
// quadratic and "B" a cubic Bézier curve, "A rx ry angle large sweep x y" an elliptical arc and "C" closes the figure;
// all coordinates are absolute. Data that breaks the syntax ends the path there: what was read before is drawn.

using System.Globalization;
using Filee.Engines.Documents;
using Filee.Engines.Xps;
using SkiaSharp;

namespace Filee.Engines.Ofd;

internal static class OfdGeometry
{
    /// <summary>Operands of each operation; −1 for a letter that is none.</summary>
    private static int Operands(char operation) => operation switch
    {
        'S' or 'M' or 'L' => 2,
        'Q' => 4,
        'B' => 6,
        'A' => 7,
        'C' => 0,
        _ => -1,
    };

    public static SKPath Parse(string data, XpsBudget budget, bool evenOdd = false)
    {
        if (data.Length > budget.Limits.MaxPathData)
            throw DocumentLimits.TooLarge($"A path's data is longer than {DocumentLimits.Count(budget.Limits.MaxPathData)} characters.");
        var path = new SKPath { FillType = evenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding };
        var at = 0;
        var points = 0;
        Span<float> v = stackalloc float[7];
        while (Skip(data, ref at))
        {
            var operation = data[at++];
            var count = Operands(operation);
            if (count < 0)
                break;
            for (var i = 0; i < count; i++)
            {
                if (!Number(data, ref at, out v[i]))
                    return Done(path);
            }
            // A figure starts somewhere: a line without a start point begins at the origin, as Skia has it.
            switch (operation)
            {
                case 'S' or 'M':
                    path.MoveTo(v[0], v[1]);
                    break;
                case 'L':
                    path.LineTo(v[0], v[1]);
                    break;
                case 'Q':
                    path.QuadTo(v[0], v[1], v[2], v[3]);
                    break;
                case 'B':
                    path.CubicTo(v[0], v[1], v[2], v[3], v[4], v[5]);
                    break;
                case 'A':
                    path.ArcTo(Math.Abs(v[0]), Math.Abs(v[1]), v[2], v[3] != 0 ? SKPathArcSize.Large : SKPathArcSize.Small,
                        v[4] != 0 ? SKPathDirection.Clockwise : SKPathDirection.CounterClockwise, v[5], v[6]);
                    break;
                case 'C':
                    path.Close();
                    break;
            }
            points += Math.Max(1, count / 2);
            if (points >= 4096)
            {
                budget.Points(points);
                points = 0;
            }
        }
        return Done(path);

        SKPath Done(SKPath read)
        {
            budget.Points(points);
            return read;
        }
    }

    /// <summary>Skips separators; false at the end.</summary>
    private static bool Skip(string data, ref int at)
    {
        while (at < data.Length && (char.IsWhiteSpace(data[at]) || data[at] == ','))
            at++;
        return at < data.Length;
    }

    private static bool Number(string data, ref int at, out float value)
    {
        value = 0;
        if (!Skip(data, ref at))
            return false;
        var start = at;
        while (at < data.Length && (char.IsAsciiDigit(data[at]) || data[at] is '.' or 'e' or 'E'
                                    || (data[at] is '-' or '+' && (at == start || data[at - 1] is 'e' or 'E'))))
            at++;
        return float.TryParse(data.AsSpan(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && Math.Abs(value) <= 1e6f;
    }
}
