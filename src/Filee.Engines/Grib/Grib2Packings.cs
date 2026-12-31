// Additional GRIB2 data representation templates: run length (5.200),
// log preprocessing (5.61) and second-order spatial differencing (5.50001/5.50002).
// Algorithms follow the WMO GRIB2 specification.

using System.Buffers.Binary;

namespace Filee.Engines.Grib;

internal static class Grib2Packings
{
    private static ushort U16(ReadOnlySpan<byte> s, int octet) =>
        BinaryPrimitives.ReadUInt16BigEndian(s.Slice(octet - 1, 2));

    private static uint U32(ReadOnlySpan<byte> s, int octet) =>
        BinaryPrimitives.ReadUInt32BigEndian(s.Slice(octet - 1, 4));

    /// <summary>Decodes templates outside 5.0/5.2/5.3/5.4; returns false when not handled here.</summary>
    public static bool TryDecode(int template, ReadOnlySpan<byte> s5, ReadOnlySpan<byte> packed,
        int count, GribGrid grid, out float[] values)
    {
        values = [];
        switch (template)
        {
            case 61:
                {
                    if (s5.Length < 24)
                        throw new InvalidDataException("GRIB: truncated log packing template.");
                    var reference = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(11, 4));
                    var binary = Grib2Reader.SignMagnitude16(U16(s5, 16));
                    var dec = Grib2Reader.SignMagnitude16(U16(s5, 18));
                    var bits = s5[19];
                    var bias = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(20, 4));
                    var (r, step) = Grib2Reader.Scale(reference, binary, dec);
                    var logValues = Simple(packed, count, bits, r, step);
                    values = new float[count];
                    for (var i = 0; i < count; i++)
                        values[i] = (float)(Math.Exp(logValues[i]) - bias);
                    return true;
                }
            case 200:
                values = RunLength(packed, count, s5);
                return true;
            case 50001:
            case 50002:
                values = SecondOrder(template, s5, packed, count, grid);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Spectral simple packing (template 5.50): (0,0) coefficient real part followed by packed values.</summary>
    public static float[] SpectralSimple(ReadOnlySpan<byte> s5, ReadOnlySpan<byte> packed, int count)
    {
        if (s5.Length < 24 || count < 1)
            throw new InvalidDataException("GRIB: truncated spectral simple packing template.");
        var reference = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(11, 4));
        var binary = Grib2Reader.SignMagnitude16(U16(s5, 16));
        var dec = Grib2Reader.SignMagnitude16(U16(s5, 18));
        var bits = s5[19];
        var real00 = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(20, 4));
        var (r, step) = Grib2Reader.Scale(reference, binary, dec);
        var values = new float[count];
        values[0] = real00;
        if (count == 1)
            return values;
        var rest = Simple(packed, count - 1, bits, r, step);
        Array.Copy(rest, 0, values, 1, rest.Length);
        return values;
    }

    private static float[] Simple(ReadOnlySpan<byte> data, int count, int bits, double reference, double step)
    {
        if (bits is < 0 or > 32 || count < 0 || (long)count * bits > (long)data.Length * 8)
            throw new InvalidDataException("GRIB: simple packing data too short.");
        var reader = new Grib2Reader.BitReader(data.ToArray());
        var values = new float[count];
        for (var i = 0; i < count; i++)
            values[i] = bits == 0 ? (float)reference : (float)(reference + reader.Read(bits) * step);
        return values;
    }

    private static float[] RunLength(ReadOnlySpan<byte> data, int count, ReadOnlySpan<byte> s5)
    {
        if (s5.Length < 19)
            throw new InvalidDataException("GRIB: truncated run-length packing template.");
        var bits = s5[11];
        var maxLevel = U16(s5, 13);
        var numLevels = U16(s5, 15);
        var dec = (s5[16] & 0x80) != 0 ? -(s5[16] & 0x7f) : s5[16];
        if (bits is < 1 or > 32 || maxLevel <= 0 || numLevels <= 0 || maxLevel > numLevels ||
            maxLevel >= (1L << bits))
            throw new InvalidDataException("GRIB: invalid run-length packing descriptor.");
        var levels = new float[numLevels + 1];
        levels[0] = float.NaN; // level 0 is the missing-value code
        var scale = Math.Pow(10, -dec);
        for (var i = 0; i < numLevels; i++)
            levels[i + 1] = (float)(U16(s5, 18 + 2 * i) * scale);
        var range = (1L << bits) - 1 - maxLevel;
        if (range <= 0)
            throw new InvalidDataException("GRIB: invalid run-length range.");
        var compressedCount = (int)(((long)data.Length * 8) / bits);
        var reader = new Grib2Reader.BitReader(data.ToArray());
        var compressed = new uint[compressedCount];
        for (var i = 0; i < compressedCount; i++)
            compressed[i] = reader.Read(bits);

        var result = new float[count];
        var j = 0;
        var iPos = 0;
        while (iPos < compressedCount)
        {
            if (compressed[iPos] > maxLevel)
                throw new InvalidDataException("GRIB: invalid run-length code.");
            var level = compressed[iPos++];
            long n = 1;
            long factor = 1;
            while (iPos < compressedCount && compressed[iPos] > maxLevel && n <= count - j)
            {
                n += factor * (compressed[iPos++] - maxLevel - 1);
                factor = Math.Min(factor * range, count + 1);
            }
            if (n > count - j)
                throw new InvalidDataException("GRIB: run-length decoding exceeded the grid point count.");
            for (var k = 0; k < n; k++)
                result[j++] = levels[level];
        }
        if (j != count)
            throw new InvalidDataException("GRIB: run-length decoding produced too few points.");
        return result;
    }

    private static float[] SecondOrder(int template, ReadOnlySpan<byte> s5, ReadOnlySpan<byte> packed,
        int count, GribGrid grid)
    {
        return SecondOrderCore(template, s5, packed, count, grid);
    }

    private static float[] SecondOrderCore(int template, ReadOnlySpan<byte> s5, ReadOnlySpan<byte> packed,
        int count, GribGrid grid)
    {
        var flagsLen = template == 50002 ? 1 : 0;
        if (s5.Length < 32 + flagsLen)
            throw new InvalidDataException("GRIB: truncated second-order packing template.");
        var reference = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(11, 4));
        var binary = Grib2Reader.SignMagnitude16(U16(s5, 16));
        var dec = Grib2Reader.SignMagnitude16(U16(s5, 18));
        var widthFirst = s5[20];
        var groups = checked((int)U32(s5, 22));
        var widthWidths = s5[29];
        var widthLengths = s5[30];
        var boustrophedonic = flagsLen == 1 && (s5[31] & 0x80) != 0;
        var order = s5[31 + flagsLen];
        var (referenceScaled, step) = Grib2Reader.Scale(reference, binary, dec);
        if (groups == 0)
        {
            var constant = new float[count];
            Array.Fill(constant, (float)referenceScaled);
            return constant;
        }
        if (groups > count || widthFirst > 32 || widthWidths > 32 || widthLengths > 32)
            throw new InvalidDataException("GRIB: invalid second-order packing descriptor.");
        var fixedLen = 21 + flagsLen;
        var seeds = new double[order];
        double bias = 0;
        var widthSpd = 0;
        if (order > 0)
        {
            if (s5.Length < fixedLen + 1)
                throw new InvalidDataException("GRIB: missing second-order SPD descriptor.");
            widthSpd = s5[11 + fixedLen];
            if (widthSpd is < 1 or > 32)
                throw new InvalidDataException("GRIB: invalid second-order SPD width.");
            var spdBytes = ((order + 1) * widthSpd + 7) / 8;
            var spdStart = 11 + fixedLen + 1;
            if (s5.Length < spdStart + spdBytes)
                throw new InvalidDataException("GRIB: truncated second-order SPD block.");
            var spdReader = new Grib2Reader.BitReader(s5.Slice(spdStart, spdBytes).ToArray());
            for (var i = 0; i < order; i++)
                seeds[i] = spdReader.Read(widthSpd);
            var biasRaw = spdReader.Read(widthSpd);
            var signBit = 1u << (widthSpd - 1);
            bias = (biasRaw & signBit) != 0 ? -(biasRaw & ~signBit) : biasRaw;
        }

        var reader = new Grib2Reader.BitReader(packed.ToArray());
        var widths = new int[groups];
        for (var g = 0; g < groups; g++)
        {
            widths[g] = (int)reader.Read(widthWidths);
            if (widths[g] > 32)
                throw new InvalidDataException("GRIB: second-order group width out of range.");
        }
        reader.AlignToOctet();
        var lengths = new int[groups];
        long total = 0;
        for (var g = 0; g < groups; g++)
        {
            lengths[g] = (int)reader.Read(widthLengths);
            total += lengths[g];
            if (total > count - order)
                throw new InvalidDataException("GRIB: second-order group lengths exceed the grid.");
        }
        reader.AlignToOctet();
        if (total != count - order)
            throw new InvalidDataException("GRIB: second-order group lengths do not cover the grid.");
        var firstOrder = new double[groups];
        for (var g = 0; g < groups; g++)
            firstOrder[g] = reader.Read(widthFirst);
        reader.AlignToOctet();

        var x = new double[count];
        Array.Copy(seeds, x, order);
        var index = (int)order;
        for (var g = 0; g < groups; g++)
        {
            for (var k = 0; k < lengths[g]; k++)
            {
                if (index >= x.Length)
                    throw new InvalidDataException($"GRIB: second-order index {index} >= {x.Length} at g={g} length={lengths[g]}");
                x[index++] = firstOrder[g] + reader.Read(widths[g]);
            }
        }
        for (var i = (int)order; i < count; i++)
        {
            var g1 = x[i - 1];
            var g2 = order >= 2 ? x[i - 2] : 0;
            x[i] = order switch
            {
                0 => x[i],
                1 => x[i] + g1 + bias,
                2 => x[i] + 2 * g1 - g2 + bias,
                _ => x[i] + 3 * g1 - 3 * g2 + (order >= 3 ? x[i - 3] : 0) + bias,
            };
        }
        if (boustrophedonic)
        {
            if (grid.RowWidths is { } pl)
            {
                var start = 0;
                for (var r = 0; r < pl.Length && start + pl[r] <= count; r++)
                {
                    if (r % 2 == 1)
                        Array.Reverse(x, start, pl[r]);
                    start += pl[r];
                }
            }
            else
            {
                var width = (grid.ScanMode & 0x20) != 0 ? grid.Nj : grid.Ni;
                if (width > 0)
                    for (var start = width; start + width <= count; start += 2 * width)
                        Array.Reverse(x, start, width);
            }
        }
        var result = new float[count];
        for (var i = 0; i < count; i++)
            result[i] = (float)(referenceScaled + x[i] * step);
        return result;
    }
}
