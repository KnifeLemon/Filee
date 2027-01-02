using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

/// <summary>
/// The "Develop RAW" window's preview (#1551): the RAW read once, scaled down and turned upright, then the sliders on a
/// copy, looking as the converted picture does.
/// </summary>
public sealed class RawPreviewTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private string Dng(int width, int height, ushort orientation = 1)
    {
        var path = Path.Combine(fx.NewFolder(), "shot.dng");
        File.WriteAllBytes(path, GraphicsBuilders.LinearDng(width, height, orientation));
        return path;
    }

    private static double Mean(IMagickImage<byte> image) =>
        image.GetPixels().ToByteArray(PixelMapping.RGB)!.Average(v => (double)v);

    [Fact]
    public void The_preview_is_scaled_to_fit_and_says_by_how_much()
    {
        using var preview = RawPreview.Decode(Dng(400, 200), new RawDevelopOptions(), 100);
        Assert.Equal((100u, 50u), (preview.Picture.Width, preview.Picture.Height));
        Assert.Equal(0.25, preview.DetailScale, 3);
        Assert.Equal((400, 200), (preview.Width, preview.Height));
        Assert.False(preview.IsCameraJpeg);
    }

    [Fact]
    public void The_preview_of_a_dark_DNG_stays_dark()
    {
        var path = Path.Combine(fx.NewFolder(), "dark.dng");
        File.WriteAllBytes(path, GraphicsBuilders.DarkDng(64, 48));
        using var preview = RawPreview.Decode(path, new RawDevelopOptions(), 1000);
        Assert.True(Mean(preview.Picture) < 10, $"mean {Mean(preview.Picture):F2}");
    }

    [Fact]
    public void A_small_picture_is_not_enlarged()
    {
        using var preview = RawPreview.Decode(Dng(60, 40), new RawDevelopOptions(), 100);
        Assert.Equal((60u, 40u, 1.0), (preview.Picture.Width, preview.Picture.Height, preview.DetailScale));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void A_turned_picture_shows_upright(ushort orientation)
    {
        using var preview = RawPreview.Decode(Dng(120, 80, orientation), new RawDevelopOptions(), 1000);
        Assert.Equal((80u, 120u), (preview.Picture.Width, preview.Picture.Height));
        Assert.Equal((80, 120), (preview.Width, preview.Height));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(-1, 30, 0)]
    [InlineData(0, -40, 50)]
    public void The_preview_looks_as_the_converted_picture(double exposure, int contrast, int saturation)
    {
        var dng = Dng(120, 80);
        var options = new RawDevelopOptions { Exposure = exposure, Contrast = contrast, Saturation = saturation };
        using var full = ImageReader.Read(dng, "raw", new Preset { TargetFormat = "jpg", Image = new ImageOptions { Raw = options } }, TestContext.Current.CancellationToken);
        using var decoded = RawPreview.Decode(dng, options, 1000);
        using var developed = RawPreview.Develop(decoded, options);
        Assert.Equal(Mean(full[0]), Mean(developed), 1);
    }

    [Fact]
    public void Developing_leaves_the_decoded_picture_alone()
    {
        using var decoded = RawPreview.Decode(Dng(120, 80), new RawDevelopOptions(), 1000);
        var before = Mean(decoded.Picture);
        using var developed = RawPreview.Develop(decoded, new RawDevelopOptions { Exposure = 2 });
        Assert.Equal(before, Mean(decoded.Picture));
        Assert.True(Mean(developed) > before + 10);
    }

    [Fact]
    public void The_camera_JPEG_shows_as_it_is()
    {
        using var jpeg = new MagickImage(new MagickColor(90, 100, 110), 120, 80);
        var path = Path.Combine(fx.NewFolder(), "camera.dng");
        File.WriteAllBytes(path, GraphicsBuilders.CameraDng(120, 80, 1, jpeg.ToByteArray(MagickFormat.Jpeg)));
        var options = new RawDevelopOptions { Picture = RawPicture.CameraJpeg };

        using var decoded = RawPreview.Decode(path, options, 1000);
        Assert.True(decoded.IsCameraJpeg);
        options.Exposure = 2;
        using var developed = RawPreview.Develop(decoded, options);
        Assert.Equal(Mean(decoded.Picture), Mean(developed));
    }

    [Theory]
    [InlineData(nameof(RawDevelopOptions.Picture), true)]
    [InlineData(nameof(RawDevelopOptions.WhiteBalance), true)]
    [InlineData(nameof(RawDevelopOptions.Demosaic), true)]
    [InlineData(nameof(RawDevelopOptions.Exposure), false)]
    [InlineData(nameof(RawDevelopOptions.Temperature), false)]
    [InlineData(nameof(RawDevelopOptions.Sharpening), false)]
    public void Only_what_LibRaw_is_told_reads_the_RAW_again(string name, bool again)
    {
        var changed = new RawDevelopOptions();
        var property = typeof(RawDevelopOptions).GetProperty(name)!;
        property.SetValue(changed, property.PropertyType == typeof(double) ? 0.5
            : property.PropertyType == typeof(int) ? 10 : Enum.GetValues(property.PropertyType).GetValue(1)!);
        Assert.Equal(again, RawPreview.DecodeKey(new RawDevelopOptions()) != RawPreview.DecodeKey(changed));
    }
}
