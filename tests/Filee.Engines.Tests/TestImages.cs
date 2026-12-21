using ImageMagick;

namespace Filee.Engines.Tests;

/// <summary>Test image inputs. (Was EbookBuilders.Png, kept when the Ebooks engine was removed.)</summary>
internal static class TestImages
{
    /// <summary>A PNG of the given size and colour.</summary>
    public static byte[] Png(uint width, uint height, MagickColor color)
    {
        using var image = new MagickImage(color, width, height);
        return image.ToByteArray(MagickFormat.Png);
    }
}
