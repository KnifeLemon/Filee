// Reads Electronic Arts IFF pictures (.lbm, .ilbm, .iff, #2264), as saved by Deluxe Paint on Amiga (ILBM, planar) and
// MS-DOS (PBM, chunky 8-bit). Supports uncompressed and ByteRun1-compressed rows, 1–8 bit palettes (with 4-bit OCS
// scaling and grey ramp fallback), Extra Half-Brite (EHB), HAM6 / HAM8, 24- and 32-bit ILBM, and transparency via a
// mask plane or transparent colour index. Keeps exact pixels without aspect-ratio scaling and refuses non-picture IFF
// forms, damaged chunks or oversized images before allocating pixel buffers.

using System.Buffers.Binary;
using Filee.Core.Conversion;
using ImageMagick;

namespace Filee.Engines.Magick;

internal static class Ilbm
{
    private const int BmhdSize = 20;
    private const uint CamgEhb = 0x0080;
    private const uint CamgHam = 0x0800;

    /// <summary>The longest side Filee reads from an IFF ILBM / PBM picture (BMHD stores 16-bit dimensions).</summary>
    internal const int MaxSide = 65_535;

    /// <summary>
    /// The most pixels Filee reads from one picture (width × height), as for a Paint.NET or BLP picture: 1 GB of RGBA.
    /// Checked before anything is allocated, so a tiny file claiming a huge image asks for nothing.
    /// </summary>
    internal const long MaxPixels = PaintNet.MaxPixels;

    /// <summary>True when a <paramref name="width"/> × <paramref name="height"/> picture fits <see cref="MaxPixels"/>.</summary>
    internal static bool FitsBudget(int width, int height) => (long)width * height <= MaxPixels;

    /// <summary>Reads the IFF ILBM or PBM picture at <paramref name="path"/>.</summary>
    public static MagickImageCollection Read(string path, CancellationToken cancellationToken = default)
    {
        var data = File.ReadAllBytes(path);
        var (width, height, rgba, hasAlpha) = Decode(data, cancellationToken);
        var images = new MagickImageCollection();
        var image = new MagickImage();
        try
        {
            image.ReadPixels(rgba, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
            if (!hasAlpha)
                image.Alpha(AlphaAction.Off);
            images.Add(image);
        }
        catch
        {
            image.Dispose();
            images.Dispose();
            throw;
        }
        return images;
    }

    /// <summary>
    /// Decodes an IFF ILBM or PBM file into 8-bit RGBA pixels, top row first, and reports whether any pixel is
    /// transparent (<c>HasAlpha</c>).
    /// </summary>
    internal static (int Width, int Height, byte[] Rgba, bool HasAlpha) Decode(
        ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        if (data.Length < 12 || !data[..4].SequenceEqual("FORM"u8))
            throw Refuse("This is not an IFF ILBM or PBM picture file.");

        long formSize = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if (formSize < 4 || 8L + formSize > data.Length)
            throw Refuse("The IFF file is cut off: the FORM chunk extends past the end of the file.");

        var formType = data.Slice(8, 4);
        var isIlbm = formType.SequenceEqual("ILBM"u8);
        var isPbm = formType.SequenceEqual("PBM "u8);
        if (!isIlbm && !isPbm)
            throw Refuse($"This IFF file is not an ILBM or PBM picture ({FormatTag(formType)}).");

        var bmhd = ReadOnlySpan<byte>.Empty;
        var cmap = ReadOnlySpan<byte>.Empty;
        var body = ReadOnlySpan<byte>.Empty;
        var hasBmhd = false;
        var hasCmap = false;
        var hasBody = false;
        uint camg = 0;

        var formEnd = 8L + formSize;
        var offset = 12L;
        while (offset < formEnd)
        {
            if (offset + 8 > formEnd)
                throw Refuse("The IFF file is cut off: a chunk header extends past the end of the file.");

            var chunkId = data.Slice((int)offset, 4);
            long chunkSize = BinaryPrimitives.ReadUInt32BigEndian(data.Slice((int)offset + 4, 4));
            var payloadStart = offset + 8;
            var payloadEnd = payloadStart + chunkSize;
            if (payloadEnd > formEnd)
                throw Refuse("The IFF file is cut off: a chunk extends past the end of the file.");

            var payload = data.Slice((int)payloadStart, (int)chunkSize);
            if (chunkId.SequenceEqual("BMHD"u8))
            {
                if (payload.Length < BmhdSize)
                    throw Refuse("The IFF BMHD header chunk is cut off.");
                bmhd = payload;
                hasBmhd = true;
            }
            else if (chunkId.SequenceEqual("CMAP"u8))
            {
                cmap = payload;
                hasCmap = true;
            }
            else if (chunkId.SequenceEqual("CAMG"u8) && payload.Length >= 4)
            {
                camg = BinaryPrimitives.ReadUInt32BigEndian(payload);
            }
            else if (chunkId.SequenceEqual("BODY"u8))
            {
                body = payload;
                hasBody = true;
            }

            // Every IFF chunk with an odd byte count is followed by a single zero pad byte.
            offset = payloadEnd + (chunkSize & 1L);
        }

        if (!hasBmhd)
            throw Refuse("The IFF picture has no BMHD header chunk.");
        if (!hasBody)
            throw Refuse("The IFF picture has no BODY image data chunk.");

        int width = BinaryPrimitives.ReadUInt16BigEndian(bmhd[0..]);
        int height = BinaryPrimitives.ReadUInt16BigEndian(bmhd[2..]);
        int nPlanes = bmhd[8];
        int masking = bmhd[9];
        int compression = bmhd[10];
        int transparentColor = BinaryPrimitives.ReadUInt16BigEndian(bmhd[12..]);

        if (width == 0 || height == 0)
            throw Refuse("The IFF picture has no pixels.");
        if (width > MaxSide || height > MaxSide || !FitsBudget(width, height))
            throw Refuse($"The IFF picture is too large to read ({width} × {height}).");
        if (compression is not (0 or 1))
            throw Refuse($"Unsupported IFF compression ({compression}).");
        if (masking > 3)
            throw Refuse($"Unsupported IFF masking mode ({masking}).");

        if (isPbm)
        {
            if (nPlanes != 8)
                throw Refuse($"Unsupported PBM plane count ({nPlanes}); expected 8.");
            if (masking == 1)
                throw Refuse("Masking planes are not supported in PBM pictures.");
        }
        else if (nPlanes is not ((>= 1 and <= 8) or 24 or 32))
        {
            throw Refuse($"Unsupported ILBM plane count ({nPlanes}).");
        }

        var isTrueColor = isIlbm && nPlanes is 24 or 32;
        var isHam = isIlbm && (camg & CamgHam) != 0 && nPlanes is 6 or 8;
        var cmapEntries = hasCmap ? cmap.Length / 3 : 0;
        var isEhb = isIlbm && !isHam && nPlanes == 6 && ((camg & CamgEhb) != 0 || (hasCmap && cmapEntries == 32));

        var palette = isTrueColor ? [] : BuildPalette(cmap, cmapEntries, nPlanes, isHam, isEhb);

        return isPbm
            ? DecodePbm(body, width, height, masking, compression, transparentColor, palette, cancellationToken)
            : DecodeIlbm(body, width, height, nPlanes, masking, compression, transparentColor, isHam, palette, cancellationToken);
    }

    private static byte[] BuildPalette(ReadOnlySpan<byte> cmap, int cmapEntries, int nPlanes, bool isHam, bool isEhb)
    {
        var palette = new byte[256 * 3];
        if (cmapEntries > 0)
        {
            var count = Math.Min(cmapEntries, isEhb ? 32 : 256);
            cmap[..(count * 3)].CopyTo(palette);

            // Early Amiga OCS/ECS files stored 4-bit colour components in the high nibble with zero low nibbles.
            var onlyHighNibbles = true;
            for (var i = 0; i < count * 3; i++)
            {
                if ((palette[i] & 0x0F) != 0)
                {
                    onlyHighNibbles = false;
                    break;
                }
            }
            if (onlyHighNibbles)
            {
                for (var i = 0; i < count * 3; i++)
                    palette[i] = (byte)(palette[i] | (palette[i] >> 4));
            }

            if (isEhb)
            {
                for (var i = 0; i < 32; i++)
                {
                    var src = i * 3;
                    var dst = (i + 32) * 3;
                    palette[dst] = (byte)(palette[src] >> 1);
                    palette[dst + 1] = (byte)(palette[src + 1] >> 1);
                    palette[dst + 2] = (byte)(palette[src + 2] >> 1);
                }
            }
        }
        else
        {
            // Missing CMAP for a paletted or HAM picture: fall back to a grey ramp.
            var rampCount = isHam ? 1 << (nPlanes - 2) : 1 << nPlanes;
            for (var i = 0; i < rampCount; i++)
            {
                var grey = rampCount == 1 ? (byte)0 : (byte)((i * 255 + (rampCount - 1) / 2) / (rampCount - 1));
                var o = i * 3;
                palette[o] = grey;
                palette[o + 1] = grey;
                palette[o + 2] = grey;
            }
        }
        return palette;
    }

    private static (int Width, int Height, byte[] Rgba, bool HasAlpha) DecodePbm(
        ReadOnlySpan<byte> body, int width, int height, int masking, int compression,
        int transparentColor, byte[] palette, CancellationToken cancellationToken)
    {
        var rowStride = (width + 1) & ~1;
        if (compression == 0 && (long)rowStride * height > body.Length)
            throw Refuse("The IFF BODY chunk is cut off.");

        var rgba = new byte[(long)width * height * 4];
        var rowBuf = compression == 1 ? new byte[rowStride] : [];
        var bodyPos = 0;
        var hasAlpha = false;

        for (var y = 0; y < height; y++)
        {
            if ((y & 63) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            var row = ReadRow(body, ref bodyPos, y, rowStride, compression, rowBuf);
            var rowOut = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                int index = row[x];
                var p = index * 3;
                var o = rowOut + x * 4;
                rgba[o] = palette[p];
                rgba[o + 1] = palette[p + 1];
                rgba[o + 2] = palette[p + 2];
                if (masking == 2 && index == transparentColor)
                {
                    rgba[o + 3] = 0;
                    hasAlpha = true;
                }
                else
                {
                    rgba[o + 3] = 255;
                }
            }
        }

        return (width, height, rgba, hasAlpha);
    }

    private static (int Width, int Height, byte[] Rgba, bool HasAlpha) DecodeIlbm(
        ReadOnlySpan<byte> body, int width, int height, int nPlanes, int masking, int compression,
        int transparentColor, bool isHam, byte[] palette, CancellationToken cancellationToken)
    {
        var planeRowBytes = ((width + 15) / 16) * 2;
        var totalPlanes = nPlanes + (masking == 1 ? 1 : 0);
        var rowStride = planeRowBytes * totalPlanes;
        if (compression == 0 && (long)rowStride * height > body.Length)
            throw Refuse("The IFF BODY chunk is cut off.");

        var rgba = new byte[(long)width * height * 4];
        var rowBuf = compression == 1 ? new byte[rowStride] : [];
        var isTrueColor = nPlanes is 24 or 32;
        var indices = isTrueColor ? [] : new byte[width];
        var activeBytes = (width + 7) >> 3;
        var bodyPos = 0;
        var hasAlpha = false;

        for (var y = 0; y < height; y++)
        {
            if ((y & 63) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            var row = ReadRow(body, ref bodyPos, y, rowStride, compression, rowBuf);
            var rowOut = y * width * 4;

            if (isTrueColor)
            {
                hasAlpha |= DecodeTrueColorRow(row, planeRowBytes, activeBytes, width, nPlanes, masking, rgba, rowOut);
            }
            else
            {
                UnpackPlanes(row, planeRowBytes, activeBytes, width, nPlanes, indices);
                if (isHam)
                    hasAlpha |= DecodeHamRow(indices, row, planeRowBytes, width, nPlanes, masking, transparentColor, palette, rgba, rowOut);
                else
                    hasAlpha |= DecodePalettedRow(indices, row, planeRowBytes, width, nPlanes, masking, transparentColor, palette, rgba, rowOut);
            }
        }

        return (width, height, rgba, hasAlpha);
    }

    private static void UnpackPlanes(
        ReadOnlySpan<byte> row, int planeRowBytes, int activeBytes, int width, int nPlanes, byte[] indices)
    {
        Array.Clear(indices);
        for (var p = 0; p < nPlanes; p++)
        {
            var planeOffset = p * planeRowBytes;
            var bit = (byte)(1 << p);
            for (var bx = 0; bx < activeBytes; bx++)
            {
                var b = row[planeOffset + bx];
                if (b == 0)
                    continue;
                var x0 = bx << 3;
                var limit = Math.Min(8, width - x0);
                for (var k = 0; k < limit; k++)
                {
                    if ((b & (0x80 >> k)) != 0)
                        indices[x0 + k] |= bit;
                }
            }
        }
    }

    private static bool DecodePalettedRow(
        byte[] indices, ReadOnlySpan<byte> row, int planeRowBytes, int width, int nPlanes,
        int masking, int transparentColor, byte[] palette, byte[] rgba, int rowOut)
    {
        var hasAlpha = false;
        var maskOffset = nPlanes * planeRowBytes;
        for (var x = 0; x < width; x++)
        {
            int index = indices[x];
            var p = index * 3;
            var o = rowOut + x * 4;
            rgba[o] = palette[p];
            rgba[o + 1] = palette[p + 1];
            rgba[o + 2] = palette[p + 2];

            var transparent = masking == 1
                ? ((row[maskOffset + (x >> 3)] >> (7 - (x & 7))) & 1) == 0
                : masking == 2 && index == transparentColor;
            if (transparent)
            {
                rgba[o + 3] = 0;
                hasAlpha = true;
            }
            else
            {
                rgba[o + 3] = 255;
            }
        }
        return hasAlpha;
    }

    private static bool DecodeHamRow(
        byte[] indices, ReadOnlySpan<byte> row, int planeRowBytes, int width, int nPlanes,
        int masking, int transparentColor, byte[] palette, byte[] rgba, int rowOut)
    {
        var hasAlpha = false;
        var maskOffset = nPlanes * planeRowBytes;
        var dataBits = nPlanes - 2;
        var dataMask = (1 << dataBits) - 1;

        // Every HAM scanline begins with the background colour (CMAP[0]).
        var r = palette[0];
        var g = palette[1];
        var b = palette[2];

        for (var x = 0; x < width; x++)
        {
            int value = indices[x];
            var control = value >> dataBits;
            var data = value & dataMask;

            switch (control)
            {
                case 0:
                    var p = data * 3;
                    r = palette[p];
                    g = palette[p + 1];
                    b = palette[p + 2];
                    break;
                case 1:
                    b = ScaleHamChannel(data, dataBits);
                    break;
                case 2:
                    r = ScaleHamChannel(data, dataBits);
                    break;
                default:
                    g = ScaleHamChannel(data, dataBits);
                    break;
            }

            var o = rowOut + x * 4;
            rgba[o] = r;
            rgba[o + 1] = g;
            rgba[o + 2] = b;

            var transparent = masking == 1
                ? ((row[maskOffset + (x >> 3)] >> (7 - (x & 7))) & 1) == 0
                : masking == 2 && control == 0 && data == transparentColor;
            if (transparent)
            {
                rgba[o + 3] = 0;
                hasAlpha = true;
            }
            else
            {
                rgba[o + 3] = 255;
            }
        }
        return hasAlpha;
    }

    private static byte ScaleHamChannel(int data, int dataBits) =>
        dataBits == 4 ? (byte)(data * 17) : (byte)((data << 2) | (data >> 4));

    private static bool DecodeTrueColorRow(
        ReadOnlySpan<byte> row, int planeRowBytes, int activeBytes, int width, int nPlanes,
        int masking, byte[] rgba, int rowOut)
    {
        for (var p = 0; p < nPlanes; p++)
        {
            var channel = p >> 3;
            var bit = (byte)(1 << (p & 7));
            var planeOffset = p * planeRowBytes;
            for (var bx = 0; bx < activeBytes; bx++)
            {
                var b = row[planeOffset + bx];
                if (b == 0)
                    continue;
                var x0 = bx << 3;
                var limit = Math.Min(8, width - x0);
                for (var k = 0; k < limit; k++)
                {
                    if ((b & (0x80 >> k)) != 0)
                        rgba[rowOut + (x0 + k) * 4 + channel] |= bit;
                }
            }
        }

        var hasAlpha = false;
        if (nPlanes == 24)
        {
            if (masking == 1)
            {
                var maskOffset = 24 * planeRowBytes;
                for (var x = 0; x < width; x++)
                {
                    var opaque = ((row[maskOffset + (x >> 3)] >> (7 - (x & 7))) & 1) != 0;
                    rgba[rowOut + x * 4 + 3] = opaque ? (byte)255 : (byte)0;
                    if (!opaque)
                        hasAlpha = true;
                }
            }
            else
            {
                for (var x = 0; x < width; x++)
                    rgba[rowOut + x * 4 + 3] = 255;
            }
        }
        else
        {
            var maskOffset = 32 * planeRowBytes;
            for (var x = 0; x < width; x++)
            {
                var o = rowOut + x * 4 + 3;
                if (masking == 1 && ((row[maskOffset + (x >> 3)] >> (7 - (x & 7))) & 1) == 0)
                    rgba[o] = 0;
                if (rgba[o] != 255)
                    hasAlpha = true;
            }
        }
        return hasAlpha;
    }

    private static ReadOnlySpan<byte> ReadRow(
        ReadOnlySpan<byte> body, ref int bodyPos, int y, int rowStride, int compression, byte[] rowBuf)
    {
        if (compression == 0)
            return body.Slice(y * rowStride, rowStride);

        DecompressByteRun1(body, ref bodyPos, rowBuf);
        return rowBuf;
    }

    private static void DecompressByteRun1(ReadOnlySpan<byte> src, ref int srcPos, Span<byte> dst)
    {
        var dstPos = 0;
        while (dstPos < dst.Length)
        {
            if (srcPos >= src.Length)
                throw Refuse("The IFF BODY chunk is cut off before the end of the picture.");

            var n = (sbyte)src[srcPos++];
            if (n >= 0)
            {
                var count = n + 1;
                if (count > src.Length - srcPos)
                    throw Refuse("The IFF BODY chunk is cut off inside a literal run.");
                if (count > dst.Length - dstPos)
                    throw Refuse("The IFF BODY chunk contains a literal run past the end of a row.");
                src.Slice(srcPos, count).CopyTo(dst.Slice(dstPos, count));
                srcPos += count;
                dstPos += count;
            }
            else if (n != -128)
            {
                var count = 1 - n;
                if (srcPos >= src.Length)
                    throw Refuse("The IFF BODY chunk is cut off inside a repeat run.");
                if (count > dst.Length - dstPos)
                    throw Refuse("The IFF BODY chunk contains a repeat run past the end of a row.");
                dst.Slice(dstPos, count).Fill(src[srcPos++]);
                dstPos += count;
            }
        }
    }

    private static string FormatTag(ReadOnlySpan<byte> tag)
    {
        Span<char> chars = stackalloc char[4];
        for (var i = 0; i < 4; i++)
        {
            if (tag[i] is < 0x20 or > 0x7E)
                return $"0x{BinaryPrimitives.ReadUInt32BigEndian(tag):X8}";
            chars[i] = (char)tag[i];
        }
        return $"'{chars}'";
    }

    private static ConversionRefusedException Refuse(string reason) =>
        new("error.unsupported_source", reason);
}
