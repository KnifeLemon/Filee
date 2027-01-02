// The before/after compression preview (#2092): the exact size shown for one picture is the real encoded output, and
// the region drawn on screen is really compressed at the quality on the slider. Checked against actual conversions.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public class CompressionPreviewTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Preset BuiltIn(string id) => BuiltInData.CreatePresets().Single(p => p.Id == id);

    private Preset WithQuality(Preset preset, int quality)
    {
        var copy = AskedCompression.Apply(preset, CompressionChoice.Of(preset) with { ImageQuality = quality });
        copy.Output = new() { Location = OutputLocation.CustomFolder, CustomFolder = fx.NewFolder(), FileNamePattern = "{name}_out" };
        return copy;
    }

    private string Photo(uint width = 1200, uint height = 900, uint quality = 95, string name = "photo.jpg")
    {
        using var image = new MagickImage("gradient:#C04020-#2060C0", width, height);
        image.AddNoise(NoiseType.Gaussian, 0.4);
        image.Quality = quality;
        var path = Path.Combine(fx.NewFolder(), name);
        image.Write(path, MagickFormat.Jpeg);
        return path;
    }

    private static long Written(ConversionJob job)
    {
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return new FileInfo(Assert.Single(job.Outputs)).Length;
    }

    [Theory]
    [InlineData("jpg", 40)]
    [InlineData("jpg", 75)]
    [InlineData("webp", 60)]
    [InlineData("avif", 50)]
    [InlineData("jxl", 70)]
    public async Task Exact_bytes_match_what_the_conversion_writes(string target, int quality)
    {
        var source = Photo();
        var preset = new Preset { TargetFormat = target, Image = { Quality = quality } };
        using var session = CompressionPreviewSession.Open(source, preset, Ct);
        Assert.NotNull(session);

        var exact = session.EncodeFull(WithQuality(preset, quality), Ct);
        Assert.False(exact.TooLarge);
        Assert.NotNull(exact.Bytes);
        Assert.Equal(Written(await fx.ConvertAsync([source], WithQuality(preset, quality))), exact.Bytes);
    }

    [Theory]
    [InlineData(40, 40)]
    [InlineData(100, 95)]
    public async Task Compress_image_never_raises_a_jpg_s_own_quality(int slider, int expected)
    {
        var source = Photo(quality: 95);
        var preset = BuiltIn("compress-image");
        using var session = CompressionPreviewSession.Open(source, preset, Ct);
        Assert.NotNull(session);

        Assert.Equal(expected, session.EffectiveQuality(preset.Image, slider));
        var applied = WithQuality(preset, slider);
        var exact = session.EncodeFull(applied, Ct);
        Assert.Equal(expected, exact.Quality);
        Assert.Equal(Written(await fx.ConvertAsync([source], applied)), exact.Bytes);
    }

    [Fact]
    public async Task A_size_limit_is_included_in_the_exact_size_and_effective_quality()
    {
        var source = Photo();
        var preset = new Preset { TargetFormat = "jpg", Image = { Quality = 95, MaxSizeMb = 0.12 } };
        using var session = CompressionPreviewSession.Open(source, preset, Ct);
        Assert.NotNull(session);
        var applied = WithQuality(preset, 95);

        var exact = session.EncodeFull(applied, Ct);
        var written = Written(await fx.ConvertAsync([source], applied));

        Assert.Equal(written, exact.Bytes);
        Assert.True(exact.Quality < 95);
        Assert.True(exact.Bytes <= 120_000);
    }

    [Fact]
    public async Task Resize_applies_to_both_sides_and_the_exact_size()
    {
        var source = Photo(1600, 1200);
        var preset = new Preset { TargetFormat = "jpg", Image = { Quality = 70, Resize = ResizeMode.LongEdge, LongEdge = 600 } };
        using var session = CompressionPreviewSession.Open(source, preset, Ct);
        Assert.NotNull(session);
        Assert.Equal(600u, session.OutputWidth);
        Assert.Equal(450u, session.OutputHeight);

        var applied = WithQuality(preset, 70);
        var exact = session.EncodeFull(applied, Ct);
        Assert.Equal(Written(await fx.ConvertAsync([source], applied)), exact.Bytes);
    }

    [Fact]
    public async Task Transparency_is_flattened_as_the_real_conversion_does()
    {
        var source = Path.Combine(fx.NewFolder(), "alpha.png");
        using (var image = new MagickImage("gradient:#C04020-#2060C0", 600, 400))
        {
            image.Alpha(AlphaAction.Set);
            using var pixels = image.GetPixels();
            for (var y = 0; y < 400; y++)
                for (var x = 0; x < 300; x++)
                    pixels.SetPixel(x, y, [255, 255, 255, 0]);
            image.Write(source, MagickFormat.Png);
        }
        var preset = new Preset { TargetFormat = "jpg", Image = { Quality = 75, Background = "#FFFFFF" } };
        using var session = CompressionPreviewSession.Open(source, preset, Ct);
        Assert.NotNull(session);
        Assert.True(session.HasAlpha);

        var applied = WithQuality(preset, 75);
        Assert.Equal(Written(await fx.ConvertAsync([source], applied)), session.EncodeFull(applied, Ct).Bytes);
    }

    [Fact]
    public void An_animated_source_shows_its_first_frame_and_says_so()
    {
        var source = Path.Combine(fx.NewFolder(), "loop.gif");
        using (var first = new MagickImage(new MagickColor("#C04020"), 200, 120))
        using (var second = new MagickImage(new MagickColor("#2060C0"), 200, 120))
        using (var frames = new MagickImageCollection { first, second })
        {
            frames[0].AnimationDelay = 20;
            frames[1].AnimationDelay = 20;
            frames.Write(source, MagickFormat.Gif);
        }
        var preset = new Preset { TargetFormat = "webp", Image = { Quality = 70 } };
        using var session = CompressionPreviewSession.Open(source, preset, Ct);
        Assert.NotNull(session);
        Assert.True(session.IsAnimation);
        var (before, after) = session.RenderRegion(preset, 0, 0, 200, 120, 70, zoomed: true, Ct);
        using (before)
        using (after)
        {
            Assert.Equal(200u, before.Width);
            Assert.Equal(200u, after.Width);
        }
    }

    [Fact]
    public void A_region_is_compressed_at_the_slider_quality()
    {
        var source = Photo(1600, 1200);
        var preset = new Preset { TargetFormat = "jpg", Image = { Quality = 40 } };
        using var session = CompressionPreviewSession.Open(source, preset, Ct);
        Assert.NotNull(session);

        var (beforeLow, afterLow) = session.RenderRegion(preset, 0, 0, 600, 450, 20, zoomed: true, Ct);
        var (_, afterHigh) = session.RenderRegion(preset, 0, 0, 600, 450, 90, zoomed: true, Ct);
        using (beforeLow)
        using (afterLow)
        using (afterHigh)
        {
            Assert.Equal((beforeLow.Width, beforeLow.Height), (afterLow.Width, afterLow.Height));
            Assert.Equal((beforeLow.Width, beforeLow.Height), (afterHigh.Width, afterHigh.Height));
            // Both are really encoded JPEGs, and the lower quality is further from the original pixels.
            Assert.Equal(MagickFormat.Jpeg, afterLow.Format);
            Assert.True(Difference(beforeLow, afterLow) > Difference(beforeLow, afterHigh),
                $"low {Difference(beforeLow, afterLow):F2}, high {Difference(beforeLow, afterHigh):F2}");
        }
    }

    [Fact]
    public void Very_large_pictures_only_get_the_zoomed_area()
    {
        var source = Photo(5000, 5000); // 25 MP: over AVIF's 24 MP full-encode limit
        var preset = new Preset { TargetFormat = "avif", Image = { Quality = 50 } };
        using var session = CompressionPreviewSession.Open(source, preset, Ct);
        Assert.NotNull(session);
        var result = session.EncodeFull(preset, Ct);
        Assert.True(result.TooLarge);
        Assert.Null(result.Bytes);
        var (before, after) = session.RenderRegion(preset, 1000, 800, 600, 450, 50, zoomed: true, Ct);
        using (before)
        using (after)
            Assert.Equal((before.Width, before.Height), (after.Width, after.Height));
    }

    private static double Difference(MagickImage a, MagickImage b)
    {
        using var first = a.Clone();
        using var second = b.Clone();
        first.Composite(second, CompositeOperator.Difference);
        using var pixels = first.GetPixels();
        var values = pixels.ToByteArray(PixelMapping.RGB) ?? [];
        double sum = 0;
        foreach (var value in values)
            sum += value;
        return sum / values.Length;
    }
}
