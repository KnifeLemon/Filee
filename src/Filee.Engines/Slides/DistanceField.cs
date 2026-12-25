// How far each pixel of a mask is from the mask's edge (the slide renderer's bevels): the exact Euclidean distance
// transform, one pass down the columns and one along the rows with the lower envelope of parabolas (Felzenszwalb and
// Huttenlocher, 2012), in time linear in the pixels, inside and outside, then smoothed so its slope has no steps.

namespace Filee.Engines.Slides;

internal static class DistanceField
{
    /// <summary>Distances in pixels: above 0 inside the mask, which ends at the picture's edge, below 0 outside it.</summary>
    /// <param name="coverage">One byte per pixel, rows <paramref name="stride"/> bytes apart: 128 and more is inside.</param>
    public static float[] Signed(ReadOnlySpan<byte> coverage, int width, int height, int stride)
    {
        var field = From(coverage, width, height, stride, inside: true);
        var outside = From(coverage, width, height, stride, inside: false);
        for (var i = 0; i < field.Length; i++)
            field[i] -= outside[i];
        for (var pass = 0; pass < 3; pass++)
            field = Smooth(field, width, height);
        return field;
    }

    /// <summary>The distances of the pixels on one side of the edge; 0 on the other.</summary>
    private static float[] From(ReadOnlySpan<byte> coverage, int width, int height, int stride, bool inside)
    {
        var field = new float[width * height];
        // Down each column: the squared distance to the nearest pixel outside in that column.
        for (var x = 0; x < width; x++)
        {
            var near = inside ? 0 : width + height;
            for (var y = 0; y < height; y++)
            {
                near = coverage[y * stride + x] >= 128 == inside ? near + 1 : 0;
                field[y * width + x] = near;
            }
            near = inside ? 0 : width + height;
            for (var y = height - 1; y >= 0; y--)
            {
                near = coverage[y * stride + x] >= 128 == inside ? near + 1 : 0;
                var i = y * width + x;
                field[i] = Math.Min(field[i], near);
            }
        }
        // Along each row: the lowest of the parabolas standing on those, two more standing just outside the row. (Seen
        // from outside the mask, the picture's edge is as far off as the mask may be.)
        var beyond = inside ? 0 : (double)(width + height) * (width + height);
        var length = width + 2;
        var f = new double[length];
        var at = new int[length];
        var from = new double[length + 1];
        for (var y = 0; y < height; y++)
        {
            var row = field.AsSpan(y * width, width);
            for (var x = 0; x < width; x++)
                f[x + 1] = (double)row[x] * row[x];
            f[0] = f[length - 1] = beyond;
            var k = 0;
            at[0] = 0;
            from[0] = double.NegativeInfinity;
            from[1] = double.PositiveInfinity;
            for (var q = 1; q < length; q++)
            {
                double s;
                while (true)
                {
                    var p = at[k];
                    s = (f[q] + (double)q * q - f[p] - (double)p * p) / (2.0 * (q - p));
                    if (s > from[k])
                        break;
                    k--;
                }
                k++;
                at[k] = q;
                from[k] = s;
                from[k + 1] = double.PositiveInfinity;
            }
            k = 0;
            for (var q = 0; q < length; q++)
            {
                while (from[k + 1] < q)
                    k++;
                if (q > 0 && q <= width)
                    row[q - 1] = (float)Math.Max(0, Math.Sqrt((double)(q - at[k]) * (q - at[k]) + f[at[k]]) - 0.5);
            }
        }
        return field;
    }

    /// <summary>Each value averaged with its eight neighbours.</summary>
    private static float[] Smooth(float[] field, int width, int height)
    {
        var across = new float[field.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x;
                across[i] = (field[y * width + Math.Max(x - 1, 0)] + field[i] + field[y * width + Math.Min(x + 1, width - 1)]) / 3;
            }
        }
        var result = new float[field.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                result[y * width + x] = (across[Math.Max(y - 1, 0) * width + x] + across[y * width + x] + across[Math.Min(y + 1, height - 1) * width + x]) / 3;
        }
        return result;
    }
}
