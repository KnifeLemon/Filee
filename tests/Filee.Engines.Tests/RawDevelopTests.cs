using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;
using ImageMagick.Drawing;

namespace Filee.Engines.Tests;

/// <summary>
/// The Camera RAW settings Filee applies to a decoded RAW picture (#1551): each slider measured on a grey ramp, a
/// colour patch, an edge and noise.
/// </summary>
public sealed class RawDevelopTests
{
    /// <summary>A 256 × 1 grey ramp: pixel x has the value x in every channel.</summary>
    private static MagickImage Ramp()
    {
        var pixels = new byte[256 * 3];
        for (var x = 0; x < 256; x++)
            pixels[x * 3] = pixels[x * 3 + 1] = pixels[x * 3 + 2] = (byte)x;
        var image = new MagickImage(MagickColors.Black, 256, 1);
        image.ImportPixels(pixels, new PixelImportSettings(256, 1, StorageType.Char, PixelMapping.RGB));
        return image;
    }

    private static MagickImage Solid(byte r, byte g, byte b, uint width = 8, uint height = 8) =>
        new(new MagickColor(r, g, b), width, height);

    private static byte[] Rgb(IMagickImage<byte> image) => image.GetPixels().ToByteArray(PixelMapping.RGB)!;

    /// <summary>The grey ramp developed with <paramref name="options"/>: its values, one per input value.</summary>
    private static int[] Develop(RawDevelopOptions options)
    {
        using var image = Ramp();
        RawDevelop.Apply(image, options, cancellationToken: TestContext.Current.CancellationToken);
        var rgb = Rgb(image);
        return [.. Enumerable.Range(0, 256).Select(x => (int)rgb[x * 3 + 1])];
    }

    private static (int R, int G, int B) DevelopColour(RawDevelopOptions options, byte r, byte g, byte b)
    {
        using var image = Solid(r, g, b);
        RawDevelop.Apply(image, options, cancellationToken: TestContext.Current.CancellationToken);
        var rgb = Rgb(image);
        return (rgb[0], rgb[1], rgb[2]);
    }

    [Fact]
    public void Neutral_settings_change_no_pixel()
    {
        using var image = Ramp();
        var before = Rgb(image);
        RawDevelop.Apply(image, new RawDevelopOptions(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(before, Rgb(image));
    }

    [Fact]
    public void One_stop_more_doubles_the_light_of_a_mid_grey()
    {
        // sRGB 118 is 18 % grey; twice its light (36 %) is sRGB 162.
        var ramp = Develop(new RawDevelopOptions { Exposure = 1 });
        Assert.InRange(ramp[118], 161, 163);
        Assert.Equal(0, ramp[0]);
        Assert.Equal(255, ramp[200]); // more than all the light there is: white
    }

    [Fact]
    public void One_stop_less_halves_the_light_of_a_mid_grey()
    {
        // Half of 18 % grey (9 %) is sRGB 84.
        var ramp = Develop(new RawDevelopOptions { Exposure = -1 });
        Assert.InRange(ramp[118], 83, 85);
        Assert.Equal(0, ramp[0]);
        Assert.InRange(ramp[255], 186, 188); // white at half its light: sRGB 188
    }

    [Theory]
    [InlineData(30)]
    [InlineData(100)]
    [InlineData(-30)]
    [InlineData(-100)]
    public void Contrast_moves_light_and_dark_apart_or_together_around_the_middle(int contrast)
    {
        var ramp = Develop(new RawDevelopOptions { Contrast = contrast });
        var spread = ramp[192] - ramp[64];
        if (contrast > 0)
            Assert.True(spread > 128, $"spread {spread}");
        else
            Assert.True(spread < 128, $"spread {spread}");
        Assert.InRange(ramp[128], 126, 130); // the middle stays
        Assert.Equal((0, 255), (ramp[0], ramp[255])); // black and white stay
        AssertNeverFalls(ramp);
    }

    [Theory]
    [InlineData(nameof(RawDevelopOptions.Highlights))]
    [InlineData(nameof(RawDevelopOptions.Shadows))]
    [InlineData(nameof(RawDevelopOptions.Whites))]
    [InlineData(nameof(RawDevelopOptions.Blacks))]
    public void Each_tone_slider_moves_its_own_part_of_the_range_most(string slider)
    {
        var property = typeof(RawDevelopOptions).GetProperty(slider)!;
        foreach (var amount in new[] { 100, -100 })
        {
            var options = new RawDevelopOptions();
            property.SetValue(options, amount);
            var ramp = Develop(options);
            AssertNeverFalls(ramp);
            var moved = Enumerable.Range(0, 256).Select(x => ramp[x] - x).ToArray();
            // Where the slider moves the ramp most: highlights in the light tones, shadows in the dark ones, whites and
            // blacks at the ends.
            var most = Enumerable.Range(0, 256).MaxBy(x => Math.Abs(moved[x]));
            var (from, to) = slider switch
            {
                nameof(RawDevelopOptions.Highlights) => (150, 230),
                nameof(RawDevelopOptions.Shadows) => (25, 105),
                nameof(RawDevelopOptions.Whites) => (205, 255),
                _ => (0, 50),
            };
            Assert.InRange(most, from, to);
            Assert.Equal(Math.Sign(amount), Math.Sign(moved[most]));
            Assert.True(Math.Abs(moved[most]) >= 8, $"{slider} {amount}: at most {moved[most]}");
        }
    }

    [Fact]
    public void Highlights_and_shadows_leave_the_other_end_alone()
    {
        var highlights = Develop(new RawDevelopOptions { Highlights = -100 });
        var shadows = Develop(new RawDevelopOptions { Shadows = 100 });
        Assert.InRange(highlights[30], 29, 31);
        Assert.InRange(shadows[225], 224, 226);
    }

    [Fact]
    public void Black_and_white_stay_put_under_highlights_and_shadows()
    {
        foreach (var options in new[]
                 {
                     new RawDevelopOptions { Highlights = -100 }, new RawDevelopOptions { Highlights = 100 },
                     new RawDevelopOptions { Shadows = 100 }, new RawDevelopOptions { Shadows = -100 },
                 })
        {
            var ramp = Develop(options);
            Assert.Equal((0, 255), (ramp[0], ramp[255]));
        }
    }

    [Fact]
    public void Warmer_makes_a_grey_redder_and_less_blue()
    {
        var (r, g, b) = DevelopColour(new RawDevelopOptions { Temperature = 50 }, 128, 128, 128);
        Assert.True(r > 128 && b < 128, $"{r} {g} {b}");
        var (cr, _, cb) = DevelopColour(new RawDevelopOptions { Temperature = -50 }, 128, 128, 128);
        Assert.True(cr < 128 && cb > 128, $"{cr} {cb}");
    }

    [Fact]
    public void Tint_moves_a_grey_toward_magenta_or_green()
    {
        var (r, g, b) = DevelopColour(new RawDevelopOptions { Tint = 50 }, 128, 128, 128);
        Assert.True(g < r && g < b, $"magenta: {r} {g} {b}");
        var (r2, g2, b2) = DevelopColour(new RawDevelopOptions { Tint = -50 }, 128, 128, 128);
        Assert.True(g2 > r2 && g2 > b2, $"green: {r2} {g2} {b2}");
    }

    [Fact]
    public void No_saturation_at_all_is_grey_and_more_moves_colours_apart()
    {
        var (r, g, b) = DevelopColour(new RawDevelopOptions { Saturation = -100 }, 200, 100, 50);
        Assert.True(Math.Abs(r - g) <= 1 && Math.Abs(g - b) <= 1, $"{r} {g} {b}");
        var (r2, _, b2) = DevelopColour(new RawDevelopOptions { Saturation = 50 }, 200, 100, 50);
        Assert.True(r2 - b2 > 150, $"{r2} {b2}");
        // A grey stays grey.
        Assert.Equal((128, 128, 128), DevelopColour(new RawDevelopOptions { Saturation = 100 }, 128, 128, 128));
    }

    /// <summary>Left half 80, right half 170: the jump across the middle.</summary>
    private static MagickImage Edge()
    {
        var image = new MagickImage(new MagickColor(80, 80, 80), 64, 16);
        image.Draw(new Drawables().FillColor(new MagickColor(170, 170, 170)).Rectangle(32, 0, 63, 15));
        return image;
    }

    [Fact]
    public void Sharpening_overshoots_an_edge_and_leaves_flat_areas()
    {
        using var image = Edge();
        RawDevelop.Apply(image, new RawDevelopOptions { Sharpening = 100 }, cancellationToken: TestContext.Current.CancellationToken);
        var row = Rgb(image).Where((_, i) => i % 3 == 0).Skip(64 * 8).Take(64).Select(v => (int)v).ToArray();
        Assert.True(row[31] < 80 && row[32] > 170, $"{row[31]} {row[32]}"); // dark side darker, light side lighter
        Assert.InRange(row[4], 79, 81);
        Assert.InRange(row[60], 169, 171);
    }

    [Fact]
    public void Sharpening_on_a_smaller_preview_reaches_as_far_as_on_the_full_picture()
    {
        // The preview is the picture scaled down: the same setting must reach proportionally less far in it, or the
        // preview would look sharper than the saved file.
        using var full = Edge();
        using var preview = Edge();
        RawDevelop.Apply(full, new RawDevelopOptions { Sharpening = 100 }, detailScale: 1, cancellationToken: TestContext.Current.CancellationToken);
        RawDevelop.Apply(preview, new RawDevelopOptions { Sharpening = 100 }, detailScale: 0.25, cancellationToken: TestContext.Current.CancellationToken);
        static int Reach(IMagickImage<byte> image)
        {
            var row = Rgb(image).Where((_, i) => i % 3 == 0).Skip(64 * 8).Take(64).ToArray();
            return Enumerable.Range(0, 32).Count(x => row[x] < 79);
        }
        Assert.True(Reach(preview) < Reach(full), $"{Reach(preview)} {Reach(full)}");
    }

    [Fact]
    public void Noise_reduction_smooths_noise()
    {
        using var image = new MagickImage(new MagickColor(128, 128, 128), 64, 64);
        var random = new Random(3);
        var pixels = Rgb(image);
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)Math.Clamp(128 + random.Next(-30, 31), 0, 255);
        image.ImportPixels(pixels, new PixelImportSettings(64, 64, StorageType.Char, PixelMapping.RGB));
        static double Deviation(byte[] values)
        {
            var mean = values.Average(v => (double)v);
            return Math.Sqrt(values.Average(v => (v - mean) * (v - mean)));
        }
        var before = Deviation(Rgb(image));

        RawDevelop.Apply(image, new RawDevelopOptions { NoiseReduction = 100 }, cancellationToken: TestContext.Current.CancellationToken);

        var after = Deviation(Rgb(image));
        Assert.True(after < before * 0.6, $"{before:F1} → {after:F1}");
        Assert.InRange(Rgb(image).Average(v => (double)v), 124, 132); // the same brightness
    }

    /// <summary>
    /// A cancelled conversion doesn't wait for noise reduction or sharpening, which take longest on a 50–100 MP picture
    /// (KnifeLemon's review of #2069): each is asked about the cancel before it starts.
    /// </summary>
    [Theory]
    [InlineData(100, 0)]
    [InlineData(0, 100)]
    public void A_cancelled_conversion_doesn_t_reduce_noise_or_sharpen(int noiseReduction, int sharpening)
    {
        using var image = Ramp();
        var before = Rgb(image);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            RawDevelop.Apply(image, new RawDevelopOptions { NoiseReduction = noiseReduction, Sharpening = sharpening }, 1, cancel.Token));
        Assert.Equal(before, Rgb(image));
    }

    /// <summary>
    /// The preview's noise reduction looks as the converted picture's does once scaled down to the preview: a picture
    /// scaled to a quarter has less noise, so the same threshold would smooth it about twice as much (measured on real
    /// NEF, ARW, CR3 and PEF files, listed in #1551's PR).
    /// </summary>
    [Fact]
    public void Noise_reduction_on_a_smaller_preview_looks_as_the_converted_picture()
    {
        using var image = new MagickImage(new MagickColor(128, 128, 128), 1200, 800);
        var random = new Random(5);
        var pixels = Rgb(image);
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)Math.Clamp(128 + (int)Math.Round(random.NextDouble() * 60 - 30) + (i / 3 % 1200 / 40 % 2) * 40 - 20, 0, 255);
        image.ImportPixels(pixels, new PixelImportSettings(1200, 800, StorageType.Char, PixelMapping.RGB));
        static double Detail(IMagickImage<byte> picture)
        {
            using var blurred = picture.Clone();
            blurred.Blur(0, 1);
            var a = Rgb(picture);
            var b = Rgb(blurred);
            return a.Select((v, i) => Math.Abs(v - b[i])).Average();
        }
        var options = new RawDevelopOptions { NoiseReduction = 60 };

        using var converted = image.Clone();
        RawDevelop.Apply(converted, options, cancellationToken: TestContext.Current.CancellationToken);
        converted.Resize(300, 200);
        using var preview = image.Clone();
        preview.Resize(300, 200);
        RawDevelop.Apply(preview, options, detailScale: 0.25, cancellationToken: TestContext.Current.CancellationToken);

        // 0.79 on this white noise, 0.45 with the full threshold; real cameras' noise came within 7%.
        Assert.InRange(Detail(preview) / Detail(converted), 0.7, 1.3);
    }

    [Fact]
    public void A_transparent_picture_keeps_its_alpha()
    {
        using var image = new MagickImage(new MagickColor(100, 100, 100, 77), 4, 4);
        RawDevelop.Apply(image, new RawDevelopOptions { Exposure = 1, Saturation = 20 }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(image.HasAlpha);
        Assert.Equal(77, image.GetPixels().GetPixel(1, 1).GetChannel(3));
    }

    /// <summary>
    /// A monochrome camera's RAW (Leica Monochrom, Pentax K-3 III Monochrome) reads as one grey channel: the colour
    /// sliders leave it alone, and exposure and the tone sliders still work.
    /// </summary>
    [Fact]
    public void A_one_channel_picture_takes_the_tone_sliders_but_not_the_colour_ones()
    {
        static double Mean(RawDevelopOptions options)
        {
            using var image = new MagickImage(new MagickColor("#808080"), 8, 8);
            image.ColorType = ColorType.Grayscale;
            Assert.Equal(1u, image.ChannelCount);
            RawDevelop.Apply(image, options, cancellationToken: TestContext.Current.CancellationToken);
            return image.GetPixels().ToByteArray("R")!.Average(v => (double)v);
        }

        var neutral = Mean(new RawDevelopOptions());
        Assert.Equal(neutral, Mean(new RawDevelopOptions { Temperature = 100 }));
        Assert.Equal(neutral, Mean(new RawDevelopOptions { Temperature = -100 }));
        Assert.Equal(neutral, Mean(new RawDevelopOptions { Tint = 100, Saturation = 100 }));
        Assert.True(Mean(new RawDevelopOptions { Exposure = 1 }) > neutral + 30);
        Assert.True(Mean(new RawDevelopOptions { Exposure = 1, Temperature = 100 }) > neutral + 30);
    }

    private static void AssertNeverFalls(int[] ramp)
    {
        for (var x = 1; x < ramp.Length; x++)
            Assert.True(ramp[x] >= ramp[x - 1], $"falls at {x}: {ramp[x - 1]} → {ramp[x]}");
    }
}
