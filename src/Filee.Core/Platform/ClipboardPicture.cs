// The picture bytes put on the system clipboard by the "Copy image" action (#1597). Pure byte layout so the
// Windows DIB and DIBV5 formats can be checked without the native clipboard; the platform projects write them.

using System.Buffers.Binary;

namespace Filee.Core.Platform;

/// <summary>
/// One picture prepared for the clipboard: a lossless PNG with its alpha and colour profile, plus the native forms
/// Windows and macOS applications ask for. Dimensions are the picture's own (never rescaled).
/// </summary>
public sealed record ClipboardPicture(
    byte[] Png,
    byte[]? DibV5,
    byte[]? Dib,
    byte[]? Tiff,
    int Width,
    int Height,
    bool HasAlpha)
{
    /// <summary>The largest uncompressed 32-bit picture Filee puts on the clipboard (256 MiB, an 8K RGBA image fits).</summary>
    public const long MaxRasterBytes = 256L << 20;

    /// <summary>The largest encoded PNG or TIFF Filee puts on the clipboard.</summary>
    public const long MaxEncodedBytes = 128L << 20;
}

/// <summary>Builds the Windows CF_DIB and CF_DIBV5 byte layouts from 8-bit RGBA pixels.</summary>
public static class ClipboardDib
{
    private const int InfoHeader = 40;
    private const int V5Header = 124;
    private const uint BiRgb = 0;
    private const uint BiBitFields = 3;

    // Windows colour-space types (LCS_*): sRGB, or an embedded ICC profile following the pixel array.
    private const uint LcsSRgb = 0x73524742;
    private const uint LcsProfileEmbedded = 0x4D424544;
    private const uint LcsGmImages = 4;

    /// <summary>
    /// A CF_DIB with a 40-byte BITMAPINFOHEADER: 32-bit BGRA, bottom-up rows. Windows synthesizes CF_BITMAP from it
    /// for applications that only ask for a bitmap handle.
    /// </summary>
    public static byte[] FromRgba(byte[] rgba, int width, int height, int xPixelsPerMeter = 0, int yPixelsPerMeter = 0) =>
        Build(rgba, width, height, xPixelsPerMeter, yPixelsPerMeter, null, v5: false);

    /// <summary>
    /// A CF_DIBV5 with a BITMAPV5HEADER, an alpha mask (so transparency reaches Photoshop and other alpha-aware apps)
    /// and, when <paramref name="iccProfile"/> is given, the profile appended after the pixels.
    /// </summary>
    public static byte[] FromRgbaV5(byte[] rgba, int width, int height, int xPixelsPerMeter = 0,
        int yPixelsPerMeter = 0, byte[]? iccProfile = null) =>
        Build(rgba, width, height, xPixelsPerMeter, yPixelsPerMeter, iccProfile, v5: true);

    private static byte[] Build(byte[] rgba, int width, int height, int xPixelsPerMeter, int yPixelsPerMeter,
        byte[]? iccProfile, bool v5)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "A DIB needs positive dimensions.");
        var pixels = (long)width * height * 4;
        if (pixels != rgba.Length || pixels > ClipboardPicture.MaxRasterBytes)
            throw new ArgumentException("The RGBA buffer does not match the dimensions or is too large.", nameof(rgba));

        var header = v5 ? V5Header : InfoHeader;
        var profile = v5 && iccProfile is { Length: > 0 } ? iccProfile : null;
        var profileLength = profile?.Length ?? 0;
        var pad = (4 - profileLength % 4) % 4;
        var total = (long)header + pixels + profileLength + pad;
        if (total > Array.MaxLength)
            throw new ArgumentException("The DIB is too large.", nameof(rgba));

        var dib = new byte[(int)total];
        var span = dib.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)header);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], width);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], height); // positive: bottom-up rows
        BinaryPrimitives.WriteUInt16LittleEndian(span[12..], 1);    // planes
        BinaryPrimitives.WriteUInt16LittleEndian(span[14..], 32);   // bits per pixel
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], v5 ? BiBitFields : BiRgb);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)pixels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], Math.Clamp(xPixelsPerMeter, 0, int.MaxValue));
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], Math.Clamp(yPixelsPerMeter, 0, int.MaxValue));

        if (v5)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[40..], 0x00FF0000); // red
            BinaryPrimitives.WriteUInt32LittleEndian(span[44..], 0x0000FF00); // green
            BinaryPrimitives.WriteUInt32LittleEndian(span[48..], 0x000000FF); // blue
            BinaryPrimitives.WriteUInt32LittleEndian(span[52..], 0xFF000000); // alpha
            BinaryPrimitives.WriteUInt32LittleEndian(span[56..], profile is null ? LcsSRgb : LcsProfileEmbedded);
            BinaryPrimitives.WriteUInt32LittleEndian(span[108..], LcsGmImages);
            if (profile is not null)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(span[112..], (uint)(header + pixels));
                BinaryPrimitives.WriteUInt32LittleEndian(span[116..], (uint)profile.Length);
                profile.CopyTo(dib.AsSpan((int)(header + pixels)));
            }
        }

        // Bottom-up rows, blue-green-red-alpha, converting from top-down RGBA.
        var stride = width * 4;
        for (var row = 0; row < height; row++)
        {
            var from = (height - 1 - row) * stride;
            var to = header + row * stride;
            var source = rgba.AsSpan(from, stride);
            var target = span.Slice(to, stride);
            for (var x = 0; x < stride; x += 4)
            {
                target[x] = source[x + 2];
                target[x + 1] = source[x + 1];
                target[x + 2] = source[x];
                target[x + 3] = source[x + 3];
            }
        }
        return dib;
    }

    /// <summary>True when at least one pixel of the RGBA buffer isn't fully opaque.</summary>
    public static bool HasTransparency(byte[] rgba)
    {
        for (var i = 3; i < rgba.Length; i += 4)
            if (rgba[i] != 255)
                return true;
        return false;
    }
}
