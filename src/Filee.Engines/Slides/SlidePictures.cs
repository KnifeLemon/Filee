// Pictures of decks Skia has no codec for: TIFF (its first page, read by ImageMagick) and JPEG XR (Filee's own decoder,
// JpegXr), both in sRGB through their colour profile. They are drawn, and written where a format can't hold them, as PNG.
//
// Hostile input: a picture's size is read from its header and stays within DocumentLimits.MaxPicturePixels (a JPEG XR's
// also within JpegXrDecoder.MaxSamples) before it is decoded, and one deck's pictures have at most MaxDeckPixels
// together; those after that are left out.

using System.Runtime.CompilerServices;
using Filee.Engines.Documents;
using Filee.Engines.JpegXr;
using Filee.Engines.Xps;
using ImageMagick;
using SkiaSharp;

namespace Filee.Engines.Slides;

/// <summary>Turns the TIFF and JPEG XR pictures of one deck into PNG.</summary>
internal sealed class SlidePictures
{
    /// <summary>Pixels decoded for one deck at most (a hundred scanned pages at 300 dpi).</summary>
    internal const long MaxDeckPixels = 4 * 16_384L * 16_384;

    private long _pixels;

    /// <summary>Sizes already read: a deck can show one picture thousands of times.</summary>
    private static readonly ConditionalWeakTable<byte[], Known> Sizes = [];

    private sealed record Known(long MaxPixels, (int Width, int Height)? Size);

    private static bool IsTiff(ReadOnlySpan<byte> data) => data is [0x49, 0x49, 0x2A, 0x00, ..] or [0x4D, 0x4D, 0x00, 0x2A, ..];

    /// <summary>Whether a picture is one of the formats read here.</summary>
    public static bool IsConverted(ReadOnlySpan<byte> data) => IsTiff(data) || JpegXrDecoder.IsJpegXr(data);

    /// <summary>A TIFF's or JPEG XR's size in pixels by its header; null when it can't be read or is larger than allowed.</summary>
    public static (int Width, int Height)? Size(byte[] data, long maxPixels)
    {
        if (Sizes.TryGetValue(data, out var known) && known.MaxPixels == maxPixels)
            return known.Size;
        var size = ReadSize(data, maxPixels);
        Sizes.AddOrUpdate(data, new Known(maxPixels, size));
        return size;
    }

    private static (int Width, int Height)? ReadSize(byte[] data, long maxPixels)
    {
        if (JpegXrDecoder.IsJpegXr(data))
            return JpegXrDecoder.Size(data, maxPixels);
        if (!IsTiff(data))
            return null;
        try
        {
            var info = new MagickImageInfo(data, new MagickReadSettings { Format = MagickFormat.Tiff });
            return info.Width > 0 && info.Height > 0 && (ulong)info.Width * info.Height <= (ulong)maxPixels ? ((int)info.Width, (int)info.Height) : null;
        }
        catch (MagickException)
        {
            return null;
        }
    }

    /// <summary>The picture as PNG; null when it can't be read, or the deck's pictures are too many.</summary>
    public byte[]? Png(byte[] data, long maxPixels)
    {
        if (Size(data, maxPixels) is not var (width, height) || _pixels + (long)width * height > MaxDeckPixels)
            return null;
        _pixels += (long)width * height;
        if (XpsDocument.Decode(data, null, maxPixels) is not { } picture)
            return null;
        using var image = picture.Image;
        using var png = image.EncodedData is { } own && own.Span is [0x89, 0x50, 0x4E, 0x47, ..] ? own : image.Encode(SKEncodedImageFormat.Png, 100);
        return png?.ToArray();
    }
}
