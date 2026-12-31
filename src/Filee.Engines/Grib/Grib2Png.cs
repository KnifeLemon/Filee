// Minimal PNG decoder for GRIB2 data representation template 5.41 (and ECMWF local 5.40010).
// GRIB2 packs unsigned scaled integers as a non-interlaced grayscale PNG image; the decoded
// samples are then transformed by (R + X * 2^E) * 10^-D.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Filee.Engines.Grib;

internal static class Grib2Png
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static float[] Decode(ReadOnlySpan<byte> s5, ReadOnlySpan<byte> png, int count)
    {
        if (s5.Length < 20)
            throw new InvalidDataException("GRIB: truncated PNG packing template.");
        var reference = BinaryPrimitives.ReadSingleBigEndian(s5.Slice(11, 4));
        var binary = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(15, 2)));
        var dec = Grib2Reader.SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s5.Slice(17, 2)));
        var (r, step) = Grib2Reader.Scale(reference, binary, dec);

        if (png.Length < 8 || !png[..8].SequenceEqual(Signature))
            throw new InvalidDataException("GRIB: missing PNG signature.");

        var width = 0;
        var height = 0;
        var bitDepth = 0;
        var colorType = 0;
        var interlace = 0;
        using var idat = new MemoryStream();
        var pos = 8;
        while (pos + 12 <= png.Length)
        {
            var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.Slice(pos, 4)));
            if (length < 0 || pos + 12 + length > png.Length)
                throw new InvalidDataException("GRIB: truncated PNG chunk.");
            var type = png.Slice(pos + 4, 4);
            var data = png.Slice(pos + 8, length);
            if (type.SequenceEqual("IHDR"u8))
            {
                if (length < 13)
                    throw new InvalidDataException("GRIB: truncated PNG IHDR.");
                width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[..4]));
                height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4)));
                bitDepth = data[8];
                colorType = data[9];
                interlace = data[12];
            }
            else if (type.SequenceEqual("IDAT"u8))
                idat.Write(data);
            else if (type.SequenceEqual("IEND"u8))
                break;
            pos += 12 + length;
        }
        if (width <= 0 || height <= 0 || interlace != 0 || colorType != 0 ||
            bitDepth is not (1 or 2 or 4 or 8 or 16))
            throw new InvalidDataException("GRIB: unsupported PNG image format (need non-interlaced grayscale).");
        if ((long)width * height != count)
            throw new InvalidDataException($"GRIB: PNG image {width}x{height} does not match {count} grid points.");

        var bytesPerPixel = Math.Max(1, (bitDepth + 7) / 8);
        var rowBytes = (width * bitDepth + 7) / 8;
        byte[] raw;
        idat.Position = 0;
        using (var zlib = new ZLibStream(idat, CompressionMode.Decompress))
        using (var output = new MemoryStream())
        {
            zlib.CopyTo(output);
            raw = output.ToArray();
        }
        if (raw.Length < (rowBytes + 1) * height)
            throw new InvalidDataException("GRIB: PNG image data too short.");

        var previous = new byte[rowBytes];
        var current = new byte[rowBytes];
        var samples = new float[count];
        var max = (1u << bitDepth) - 1;
        for (var y = 0; y < height; y++)
        {
            var filter = raw[y * (rowBytes + 1)];
            Array.Copy(raw, y * (rowBytes + 1) + 1, current, 0, rowBytes);
            for (var i = 0; i < rowBytes; i++)
            {
                var left = i >= bytesPerPixel ? current[i - bytesPerPixel] : 0;
                var above = previous[i];
                var upperLeft = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
                current[i] = filter switch
                {
                    0 => current[i],
                    1 => (byte)(current[i] + left),
                    2 => (byte)(current[i] + above),
                    3 => (byte)(current[i] + ((left + above) >> 1)),
                    4 => (byte)(current[i] + Paeth(left, above, upperLeft)),
                    _ => throw new InvalidDataException($"GRIB: unsupported PNG filter {filter}."),
                };
            }
            for (var x = 0; x < width; x++)
            {
                uint sample;
                if (bitDepth == 16)
                    sample = BinaryPrimitives.ReadUInt16BigEndian(current.AsSpan(x * 2, 2));
                else if (bitDepth == 8)
                    sample = current[x];
                else
                {
                    var bitPos = x * bitDepth;
                    sample = (uint)((current[bitPos >> 3] >> (8 - bitDepth - (bitPos & 7))) & max);
                }
                samples[y * width + x] = (float)(r + sample * step);
            }
            (previous, current) = (current, previous);
        }
        return samples;
    }

    private static int Paeth(int left, int above, int upperLeft)
    {
        var p = left + above - upperLeft;
        var a = Math.Abs(p - left);
        var b = Math.Abs(p - above);
        var c = Math.Abs(p - upperLeft);
        return a <= b && a <= c ? left : b <= c ? above : upperLeft;
    }
}
