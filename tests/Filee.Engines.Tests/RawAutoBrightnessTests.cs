using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;
using ImageMagick.Formats;

namespace Filee.Engines.Tests;

/// <summary>
/// Filee's automatic brightness for camera RAW (#1890): a normal photo keeps the brightness LibRaw's automatic
/// brightness gave it, while a near-black dark frame stays dark instead of stretching its noise to white.
/// </summary>
public sealed class RawAutoBrightnessTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static Preset Preset(RawDevelopOptions? raw = null) =>
        new() { TargetFormat = "png", Image = new ImageOptions { Raw = raw } };

    private string Dng(byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), "shot.dng");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] ReadRgb(string path, Preset preset)
    {
        using var images = ImageReader.Read(path, "raw", preset, TestContext.Current.CancellationToken);
        return images[0].GetPixels().ToByteArray(PixelMapping.RGB)!;
    }

    private static byte[] MostlyBlack(int count, byte value, int redPixels)
    {
        var rgb = new byte[count * 3];
        for (var i = 0; i < redPixels; i++)
            rgb[i * 3] = value;
        return rgb;
    }

    [Fact]
    public void A_black_frame_gets_no_gain()
    {
        Assert.Equal(1, RawAutoBrightness.Gain([]));
        Assert.Equal(1, RawAutoBrightness.Gain(new byte[300]));
    }

    [Fact]
    public void Noise_near_black_is_not_stretched()
    {
        var random = new Random(1890);
        var rgb = new byte[3000 * 3];
        for (var i = 0; i < 3000; i++)
        {
            rgb[i * 3] = (byte)random.Next(0, 12);
            rgb[i * 3 + 1] = (byte)random.Next(0, 6);
            rgb[i * 3 + 2] = (byte)random.Next(0, 8);
        }
        Assert.Equal(1, RawAutoBrightness.Gain(rgb));
    }

    [Fact]
    public void A_normal_picture_gets_the_99th_percentile_gain()
    {
        // 2% of the red pixels at BT.709 128 (linear 26.2%): the 99th percentile is 0.262, a gain of 1 / 0.262 = 3.82.
        var gain = RawAutoBrightness.Gain(MostlyBlack(1000, 128, 20));
        Assert.InRange(gain, 3.7, 3.9);
    }

    [Fact]
    public void Fewer_than_one_percent_bright_pixels_are_ignored()
    {
        // LibRaw's histogram lets the top 1% reach white, so five bright pixels in a thousand don't set the gain.
        Assert.Equal(1, RawAutoBrightness.Gain(MostlyBlack(1000, 255, 5)));
    }

    [Fact]
    public void The_gain_ramps_in_above_the_noise_floor()
    {
        // 48 of 255 is linear 5.06%, above the 2% floor: only 5.06 / 2 = 2.53 of the full 19.8 gain is allowed.
        var ramp = RawAutoBrightness.Gain(MostlyBlack(1000, 48, 20));
        Assert.InRange(ramp, 2.4, 2.7);
        // 100 of 255 is linear 16.7%, above the square root of the floor: the full gain applies, as LibRaw would.
        var full = RawAutoBrightness.Gain(MostlyBlack(1000, 100, 20));
        Assert.InRange(full, 5.8, 6.1);
    }

    [Fact]
    public void A_dark_DNG_stays_dark()
    {
        var rgb = ReadRgb(Dng(GraphicsBuilders.DarkDng(64, 48)), Preset());
        var mean = rgb.Average(v => (double)v);
        Assert.True(mean < 10, $"mean {mean:F2}");
        Assert.True(rgb.Max() <= 40, $"max {rgb.Max()}");
    }

    [Fact]
    public void Exposure_still_brightens_a_dark_DNG()
    {
        var path = Dng(GraphicsBuilders.DarkDng(64, 48));
        var plain = ReadRgb(path, Preset()).Average(v => (double)v);
        var brighter = ReadRgb(path, Preset(new RawDevelopOptions { Exposure = 2 })).Average(v => (double)v);
        Assert.True(brighter > plain + 1, $"plain {plain:F2}, +2 EV {brighter:F2}");
    }

    [Fact]
    public void A_normal_DNG_matches_LibRaw_s_automatic_brightness()
    {
        var path = Dng(GraphicsBuilders.LinearDng(60, 40, 1));
        using var reference = new MagickImageCollection();
        var settings = new MagickReadSettings { Format = MagickFormat.Dng };
        settings.SetDefines(new DngReadDefines
        {
            UseCameraWhiteBalance = true,
            UseAutoWhiteBalance = false,
            OutputColor = DngOutputColor.SRGB,
            InterpolationQuality = DngInterpolation.Ahd,
            DisableAutoBrightness = false,
        });
        reference.Read(path, settings);
        RawTone.ToSrgb(reference);
        var expected = reference[0].GetPixels().ToByteArray(PixelMapping.RGB)!;
        var actual = ReadRgb(path, Preset());
        var difference = expected.Zip(actual, (a, b) => Math.Abs(a - b)).Max();
        Assert.True(difference <= 3, $"largest difference {difference}");
    }
}
