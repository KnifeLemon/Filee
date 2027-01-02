// Matrix-of-values packing for GRIB2 template 5.1 with secondary bitmaps (#244):
// an NR x NC matrix of values at every grid point, laid out as a primary bitmap over
// grid points, a secondary bitmap over the present points' cells, then simple-packed values.

using System.Buffers.Binary;

namespace Filee.Engines.Grib;

internal sealed record Grib2MatrixField(int Nr, int Nc, float[] Values);

internal static class Grib2Matrix
{
    /// <summary>
    /// Decodes template 5.1 with matrix bitmaps into grid-point-major (Ni·Nj·Nr·Nc) values,
    /// with NaN for masked points and cells. Returns null when the template is the scalar form
    /// or does not describe a decodable matrix.
    /// </summary>
    public static Grib2MatrixField? TryDecode(ReadOnlySpan<byte> s5, byte[] packed,
        byte[]? primaryBitmap, int ni, int nj, int codedValues)
    {
        if (s5.Length < 21)
            return null;
        var total = (long)ni * nj;
        if (total < 1 || total > Grib2Reader.MaxPoints)
            return null;

        // WMO puts originalFieldType at octet 21 (shift 1); the shorter layout omits it (shift 0).
        foreach (var shift in new[] { 1, 0 })
        {
            var p = s5[11..];
            if (p.Length < 19 + shift || p[9 + shift] != 1)
                continue;
            var coded = checked((int)BinaryPrimitives.ReadUInt32BigEndian(p.Slice(10 + shift, 4)));
            var nr = BinaryPrimitives.ReadUInt16BigEndian(p.Slice(14 + shift, 2));
            var nc = BinaryPrimitives.ReadUInt16BigEndian(p.Slice(16 + shift, 2));
            var bits = p[8];
            if (nr < 1 || nc < 1 || bits > 32 || coded != codedValues || coded < 1 || coded > Grib2Reader.MaxPoints)
                continue;
            var datum = (long)nr * nc;
            var present = primaryBitmap is null ? total : CountBits(primaryBitmap, total);
            var secCount = present * datum;
            var secBytes = (secCount + 7) / 8;
            if (secBytes > packed.Length ||
                secBytes * 8 + (long)coded * bits > (long)packed.Length * 8)
                continue;

            var secondary = new bool[secCount];
            var set = 0;
            for (var i = 0; i < secCount; i++)
            {
                var bit = (packed[i >> 3] & (0x80 >> (i & 7))) != 0;
                secondary[i] = bit;
                if (bit)
                    set++;
            }
            if (set != coded)
                continue;

            var reference = BinaryPrimitives.ReadSingleBigEndian(p.Slice(0, 4));
            var binary = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(p.Slice(4, 2)));
            var dec = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(p.Slice(6, 2)));
            var (r, step) = Grib2Reader.Scale(reference, binary, dec);
            var reader = new Grib2Reader.BitReader(packed[(int)secBytes..]);
            var values = new float[total * datum];
            var cell = 0;
            var outIndex = 0;
            for (var g = 0; g < total; g++)
            {
                var pointPresent = primaryBitmap is null || (primaryBitmap[g >> 3] & (0x80 >> (g & 7))) != 0;
                for (var c = 0; c < datum; c++)
                    values[outIndex++] = pointPresent && secondary[cell++]
                        ? (float)(r + reader.Read(bits) * step)
                        : float.NaN;
            }
            return new Grib2MatrixField(nr, nc, values);
        }
        return null;
    }

    private static long CountBits(byte[] bitmap, long count)
    {
        long set = 0;
        for (var i = 0; i < count; i++)
            if ((bitmap[i >> 3] & (0x80 >> (i & 7))) != 0)
                set++;
        return set;
    }
}
