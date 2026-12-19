// A GIF whose pixels reference colour indexes past the end of its colour table. Browsers show such
// files fine; ImageMagick rejects them with InvalidColormapIndex.
using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Tests;

public class GifColormapTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>GIF89a, 1x1, a 2-colour global colour table, and an LZW stream that emits index 3.</summary>
    private static byte[] BrokenColormapGif() =>
    [
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, // GIF89a
        0x01, 0x00, 0x01, 0x00,             // 1x1 logical screen
        0x80, 0x00, 0x00,                   // global colour table: 2 entries
        0xFF, 0xFF, 0xFF,                   // 0: white
        0x00, 0x00, 0x00,                   // 1: black
        0x2C, 0x00, 0x00, 0x00, 0x00,       // image descriptor: 1x1 at 0,0, no local colour table
        0x01, 0x00, 0x01, 0x00,
        0x00,
        0x02,                               // LZW minimum code size 2
        0x02, 0x5C, 0x01,                   // clear(4), pixel 3, end(5)
        0x00,                               // block terminator
        0x3B                                // trailer
    ];

    /// <summary>The same picture with no global colour table: the 2-colour table is the image's own (local) one.</summary>
    private static byte[] BrokenLocalColormapGif() =>
    [
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, // GIF89a
        0x01, 0x00, 0x01, 0x00,             // 1x1 logical screen
        0x00, 0x00, 0x00,                   // no global colour table
        0x2C, 0x00, 0x00, 0x00, 0x00,       // image descriptor: 1x1 at 0,0
        0x01, 0x00, 0x01, 0x00,
        0x80,                               // local colour table: 2 entries
        0xFF, 0xFF, 0xFF,
        0x00, 0x00, 0x00,
        0x02,                               // LZW minimum code size 2
        0x02, 0x5C, 0x01,                   // clear(4), pixel 3, end(5)
        0x00,
        0x3B
    ];

    /// <summary>
    /// A 2x1 GIF with a 2-colour table whose graphic control extension makes index 3, past the table, transparent: the
    /// first pixel is white, the second index 3, as GIF makers write them.
    /// </summary>
    private static byte[] TransparentIndexPastTheTableGif() =>
    [
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, // GIF89a
        0x02, 0x00, 0x01, 0x00,             // 2x1 logical screen
        0x80, 0x00, 0x00,                   // global colour table: 2 entries
        0xFF, 0xFF, 0xFF,
        0x00, 0x00, 0x00,
        0x21, 0xF9, 0x04, 0x01, 0x00, 0x00, 0x03, 0x00, // graphic control: index 3 is transparent
        0x2C, 0x00, 0x00, 0x00, 0x00,       // image descriptor: 2x1 at 0,0
        0x02, 0x00, 0x01, 0x00,
        0x00,
        0x02,                               // LZW minimum code size 2
        0x02, 0xC4, 0x0A,                   // clear(4), pixel 0, pixel 3, end(5)
        0x00,
        0x3B
    ];

    [Fact]
    public async Task Gif_whose_transparent_index_is_past_the_colour_table_keeps_it_transparent()
    {
        var dir = fx.NewFolder();
        var gif = Path.Combine(dir, "transparent.gif");
        await File.WriteAllBytesAsync(gif, TransparentIndexPastTheTableGif(), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([gif], new Preset { TargetFormat = "png" });

        AssertDone(job);
        using var image = new MagickImage(job.Outputs.Single());
        using var pixels = image.GetPixels();
        var rgba = pixels.ToByteArray(PixelMapping.RGBA)!;
        Assert.Equal([255, 255, 255, 255], rgba[..4]);
        Assert.Equal(0, rgba[7]); // index 3: transparent, as the graphic control extension says
    }

    private static void AssertDone(ConversionJob job)
    {
        var errors = string.Join("; ", job.Files.Select(f => $"{f.State} {f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
        Assert.All(job.Outputs, o => Assert.True(new FileInfo(o).Length > 0, o));
    }

    [Fact]
    public async Task Gif_with_pixel_index_past_the_colour_table_converts_to_png() =>
        await AssertConvertsToBlack(BrokenColormapGif());

    [Fact]
    public async Task Gif_with_pixel_index_past_its_local_colour_table_converts_to_png() =>
        await AssertConvertsToBlack(BrokenLocalColormapGif());

    private async Task AssertConvertsToBlack(byte[] bytes)
    {
        var dir = fx.NewFolder();
        var gif = Path.Combine(dir, "broken-colormap.gif");
        await File.WriteAllBytesAsync(gif, bytes, TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([gif], new Preset { TargetFormat = "png" });

        AssertDone(job);
        var png = job.Outputs.Single();
        using var image = new MagickImage(png);
        Assert.Equal(1u, image.Width);
        Assert.Equal(1u, image.Height);
        // Index 3 has no colour table entry: the converted pixel is deterministic black, not garbage.
        using var pixels = image.GetPixels();
        var rgba = pixels.ToByteArray(PixelMapping.RGBA)!;
        Assert.Equal([0, 0, 0, 255], rgba);
    }
}
