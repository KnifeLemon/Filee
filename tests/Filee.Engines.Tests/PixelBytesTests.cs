// A pixel view left open kept ImageMagick's pixel cache alive, so every RAW file read leaked one image against the
// memory limit of policy.xml until reads failed with "cache resources exhausted" (#2076). The limits are global, so
// this runs on its own, after the rest.

using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PixelCacheLimits
{
    public const string Name = "Pixel cache limits";
}

[Collection(PixelCacheLimits.Name)]
public sealed class PixelBytesTests
{
    [Fact]
    public void Raw_tones_give_the_pixel_cache_back()
    {
        var (memory, disk) = (ResourceLimits.Memory, ResourceLimits.Disk);
        ResourceLimits.Memory = 256UL << 20;
        ResourceLimits.Disk = 256UL << 20;
        try
        {
            // 36 MB a picture: leaking each one ran out of the 512 MB after about 14.
            for (var i = 0; i < 40; i++)
            {
                using var images = new MagickImageCollection { new MagickImage(MagickColors.Gray, 4000, 3000) };
                RawTone.ToSrgb(images);
            }
        }
        finally
        {
            (ResourceLimits.Memory, ResourceLimits.Disk) = (memory, disk);
        }
    }

    [Fact]
    public void Reads_the_pixels_in_the_order_asked()
    {
        using var image = new MagickImage(new MagickColor(10, 20, 30), 2, 1);
        Assert.Equal([10, 20, 30, 10, 20, 30], PixelBytes.Read(image, PixelMapping.RGB));
        Assert.Equal([30, 20, 10, 30, 20, 10], PixelBytes.Read(image, "BGR"));
    }
}
