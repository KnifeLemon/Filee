// Pixel bytes of an image, read through a pixel view that is closed again before the caller goes on (#2076). An open
// view keeps ImageMagick's pixel cache alive: ImportPixels then gets a new cache and the old one, counted against the
// memory limit of policy.xml, was never given back, so a long batch of RAW files ended in "cache resources exhausted".

using ImageMagick;

namespace Filee.Engines.Magick;

internal static class PixelBytes
{
    /// <summary>The image's pixels as bytes in <paramref name="mapping"/> order, or null when they can't be read.</summary>
    public static byte[]? Read(IMagickImage<byte> image, string mapping)
    {
        using var pixels = image.GetPixels();
        return pixels.ToByteArray(mapping);
    }

    /// <inheritdoc cref="Read(IMagickImage{byte}, string)"/>
    public static byte[]? Read(IMagickImage<byte> image, PixelMapping mapping)
    {
        using var pixels = image.GetPixels();
        return pixels.ToByteArray(mapping);
    }
}
