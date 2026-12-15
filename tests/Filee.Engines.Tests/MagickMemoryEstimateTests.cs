// Header-based working-memory estimate for ImageMagick conversions (#2102): reads width/height/channels/depth via
// Ping without decoding pixels and falls back to 0 on unreadable or custom-reader inputs.

using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public sealed class MagickMemoryEstimateTests
{
    [Fact]
    public void Estimates_working_memory_from_png_header()
    {
        var path = Path.Combine(Path.GetTempPath(), $"filee-magick-est-{Guid.NewGuid():N}.png");
        try
        {
            using (var image = new MagickImage(MagickColors.CornflowerBlue, 200, 100))
                image.Write(path, MagickFormat.Png);

            var converter = new MagickImageConverter();
            var estimated = converter.EstimateBytes(path, "png", "jxl");

            Assert.True(estimated >= 200L * 100 * 3 * 1 * 3);
            Assert.True(estimated <= 200L * 100 * 5 * 2 * 3);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void Missing_file_and_skipped_formats_return_zero()
    {
        var converter = new MagickImageConverter();
        Assert.Equal(0, converter.EstimateBytes(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.png"), "png", "jpg"));
        Assert.Equal(0, converter.EstimateBytes("any.raw", "raw", "jpg"));
        Assert.Equal(0, MagickImageConverter.EstimateWorkingMemory(0, 100, 4, 8));
    }

    [Fact]
    public void Huge_dimensions_clamp_without_overflow()
    {
        Assert.Equal(long.MaxValue, MagickImageConverter.EstimateWorkingMemory(uint.MaxValue, uint.MaxValue, 4, 32));
    }
}
