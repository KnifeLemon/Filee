// Spectral spherical-harmonic packing decoders: template 5.51 (spectral complex)
// and template 5.53 (bi-Fourier), following the WMO GRIB2 coefficient traversal.

using System.Buffers.Binary;

namespace Filee.Engines.Grib;

internal static class Grib2Spectral
{
    /// <summary>Decode template 5.51 (spectral complex packing) into interleaved real/imaginary coefficients.</summary>
    public static float[] DecodeSpectralComplex(ReadOnlySpan<byte> s5, ReadOnlySpan<byte> payload,
        int j, int k, int m, int count)
    {
        if (j != k || j != m || s5.Length < 35)
            throw new InvalidDataException("GRIB: unsupported spectral complex truncation or template.");
        var reference = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(11, 4));
        var binary = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(15, 2)));
        var dec = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(17, 2)));
        var bits = s5[19];
        var lapRaw = BinaryPrimitives.ReadUInt32BigEndian(s5.Slice(20, 4));
        var laplacian = (int)((lapRaw & 0x7fff_ffff) * ((lapRaw & 0x8000_0000) != 0 ? -1 : 1));
        var js = BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(24, 2));
        var ks = BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(26, 2));
        var ms = BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(28, 2));
        var precision = s5.Length > 34 ? s5[34] : 1;
        if (js != ks || js != ms || ks > j || precision != 1 || bits > 32)
            throw new InvalidDataException("GRIB: invalid spectral complex packing descriptor.");
        if ((long)(j + 1) * (j + 2) != count)
            throw new InvalidDataException("GRIB: spectral coefficient count does not match the grid.");
        var divisor = Math.Pow(10, dec);
        var referenceScaled = reference / divisor;
        var step = Math.Pow(2, binary) / divisor;
        var unpackedCount = (long)(ks + 1) * (ks + 2);
        var unpackedBytes = checked((int)(unpackedCount * 4));
        var output = new float[count];

        if (j == ks)
        {
            if (payload.Length < unpackedBytes)
                throw new InvalidDataException("GRIB: truncated spectra unpacked block.");
            for (var i = 0; i < output.Length; i++)
                output[i] = (float)(BinaryPrimitives.ReadSingleBigEndian(payload.Slice(i * 4, 4)) / divisor);
            return output;
        }

        if (unpackedBytes > payload.Length)
            throw new InvalidDataException("GRIB: truncated spectra unpacked block.");
        var p = laplacian == -2147483647 ? 0 : laplacian / 1e6;
        var scales = new double[j + 1];
        for (var n = 1; n <= j; n++)
        {
            var op = Math.Pow((double)n * (n + 1), p);
            scales[n] = op != 0 ? 1 / op : 0;
        }
        var packed = new Grib2Reader.BitReader(payload.Slice(unpackedBytes).ToArray(), zeroPad: true);
        var hpos = 0;
        var subK = (int)ks;
        var maxv = j + 1;
        var mmax = 0;
        var outIndex = 0;
        while (maxv > 0)
        {
            var lup = mmax;
            var unpacked = subK >= 0 ? subK + 1 : 0;
            for (var i = 0; i < unpacked; i++)
            {
                output[outIndex++] = (float)(BinaryPrimitives.ReadSingleBigEndian(payload.Slice(hpos, 4)) / divisor);
                hpos += 4;
                output[outIndex++] = (float)(BinaryPrimitives.ReadSingleBigEndian(payload.Slice(hpos, 4)) / divisor);
                hpos += 4;
                lup++;
            }
            if (subK >= 0)
                subK--;
            for (var i = unpacked; i < maxv; i++)
            {
                var scale = scales[lup];
                var re = (referenceScaled + packed.Read(bits) * step) * scale;
                var imRaw = (referenceScaled + packed.Read(bits) * step) * scale;
                var im = mmax == 0 ? 0 : imRaw;
                output[outIndex++] = (float)re;
                output[outIndex++] = (float)im;
                lup++;
            }
            maxv--;
            mmax++;
        }
        return output;
    }

    /// <summary>Decode template 5.53 (bi-Fourier complex packing) into four values per (i, j) wavenumber pair.</summary>
    public static float[] DecodeBifourier(ReadOnlySpan<byte> s5, ReadOnlySpan<byte> payload,
        int bifI, int bifJ, byte truncType, int count)
    {
        if (s5.Length < 35 || truncType is not (77 or 88 or 99))
            throw new InvalidDataException("GRIB: unsupported bi-Fourier packing or truncation.");
        var reference = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(11, 4));
        var binary = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(15, 2)));
        var dec = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(17, 2)));
        var bits = s5[19];
        var subType = s5[20];
        var axesMode = s5[21];
        var lapRaw = BinaryPrimitives.ReadUInt32BigEndian(s5.Slice(22, 4));
        var laplacian = (long)(lapRaw & 0x7fff_ffff) * ((lapRaw & 0x8000_0000) != 0 ? -1 : 1);
        var subI = BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(26, 2));
        var subJ = BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(28, 2));
        var floatBytes = s5[34] switch { 1 => 4, 2 => 8, _ => throw new InvalidDataException("GRIB: unsupported bi-Fourier precision.") };
        if (subType is not (77 or 88 or 99))
            throw new InvalidDataException("GRIB: invalid bi-Fourier packing descriptor.");

        var itruncBif = new long[bifJ + 1];
        var jtruncSub = new long[subI + 1];
        var itruncSub = new long[subJ + 1];
        for (var j = 0; j <= bifJ; j++)
            itruncBif[j] = BiFourierLimit(truncType, bifI, bifJ, j);
        for (var j = 0; j <= subJ; j++)
            itruncSub[j] = BiFourierLimit(subType, subI, subJ, j);
        for (var i = 0; i <= subI; i++)
            jtruncSub[i] = BiFourierLimit(subType, subJ, subI, i);

        long sizeBif = 0;
        for (var j = 0; j <= bifJ; j++)
            sizeBif += 4 * Math.Max(0, itruncBif[j] + 1);
        if (sizeBif != count)
            throw new InvalidDataException("GRIB: bi-Fourier coefficient count does not match the grid.");

        bool InSub(int i, int j)
        {
            var inside = i <= subI && j <= subJ && i <= itruncSub[j] && j <= jtruncSub[i];
            return axesMode != 0 ? inside || i == 0 || j == 0 : inside;
        }

        var sizeSub = 0;
        for (var j = 0; j <= bifJ; j++)
        {
            var icount = (int)Math.Max(0, itruncBif[j] + 1);
            if (j > subJ)
            {
                if (axesMode != 0 && icount > 0)
                    sizeSub += 4;
                continue;
            }
            var tested = Math.Min(icount, subI + 1);
            for (var i = 0; i < tested; i++)
                if (InSub(i, j))
                    sizeSub += 4;
            if (axesMode != 0 && j == 0)
                sizeSub += 4 * (icount - tested);
        }
        var unpackedBytes = checked(sizeSub * floatBytes);
        if (sizeBif > sizeSub && bits > 32)
            throw new InvalidDataException("GRIB: bi-Fourier bits per value out of range.");
        if (unpackedBytes > payload.Length)
            throw new InvalidDataException("GRIB: truncated bi-Fourier unpacked subset.");
        var divisor = Math.Pow(10, dec);
        var referenceScaled = reference / divisor;
        var step = Math.Pow(2, binary) / divisor;
        var p = laplacian == -2147483647 ? 0 : laplacian / 1e6;
        var output = new float[count];
        var unpacked = new Grib2Reader.BitReader(payload[..unpackedBytes].ToArray());
        var packedBits = new Grib2Reader.BitReader(payload[unpackedBytes..].ToArray());
        var outIndex = 0;
        for (var j = 0; j <= bifJ; j++)
        {
            var icount = (int)Math.Max(0, itruncBif[j] + 1);
            for (var i = 0; i < icount; i++)
            {
                if (InSub(i, j))
                {
                    for (var k = 0; k < 4; k++)
                    {
                        var raw = floatBytes == 4
                            ? (double)BitConverter.UInt32BitsToSingle(unpacked.Read(32))
                            : BitConverter.UInt64BitsToDouble(((ulong)unpacked.Read(32) << 32) | unpacked.Read(32));
                        output[outIndex++] = (float)raw;
                    }
                }
                else
                {
                    var scale = Math.Pow((double)i * i + (double)j * j, p);
                    if (scale == 0)
                        throw new InvalidDataException("GRIB: bi-Fourier Laplacian operator is zero.");
                    for (var k = 0; k < 4; k++)
                        output[outIndex++] = (float)((referenceScaled + packedBits.Read(bits) * step) / scale);
                }
            }
        }
        return output;
    }

    private static long BiFourierLimit(byte kind, int ni, int nj, int j) => kind switch
    {
        77 => ni,
        88 => j == 0 ? ni : j >= nj ? 0 :
            (long)(ni / (double)nj * Math.Sqrt((double)nj * nj - (double)j * j) + 1e-10),
        _ => nj == 0 ? -1 : ni - (long)((long)j * ni / nj),
    };
}
