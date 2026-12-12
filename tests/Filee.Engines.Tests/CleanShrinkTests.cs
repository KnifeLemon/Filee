// "Clean" → shrink for pictures: the cleaned copy lands just under its target (90–100 %), a lossless picture gets
// smaller instead, and a target that can't be met keeps the smallest result and says so.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Tests;

public class CleanShrinkTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static Preset Tool() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CleanId);

    private string Photo(string name, MagickFormat format, uint width = 2400, uint height = 1600)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        using var image = new MagickImage("plasma:", width, height);
        image.Quality = 95;
        image.Write(path, format);
        return path;
    }

    private async Task<(string Output, FileResult File)> CleanAsync(string source, string format, long target)
    {
        var preset = CleanTool.ConversionOf(Tool(), format, new RoutePlanner(fx.Converters), [], target);
        var job = await fx.ConvertAsync([source], preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (Assert.Single(job.Outputs), job.Files.Single());
    }

    [Theory]
    [InlineData(100_000)]   // a government portal's photo
    [InlineData(250_000)]
    [InlineData(600_000)]
    public async Task A_photo_lands_just_under_its_target(long target)
    {
        var source = Photo("photo.jpg", MagickFormat.Jpeg);
        Assert.True(new FileInfo(source).Length > target);
        var (output, file) = await CleanAsync(source, "jpg", target);
        var size = new FileInfo(output).Length;
        Assert.InRange(size, (long)(target * 0.9), target);
        Assert.Null(file.NoticeKey);
    }

    [Fact]
    public async Task A_png_screenshot_gets_smaller_in_pixels()
    {
        var source = Photo("shot.png", MagickFormat.Png, 1600, 1000);
        const long target = 400_000;
        var (output, _) = await CleanAsync(source, "png", target);
        Assert.True(new FileInfo(output).Length <= target);
        using var image = new MagickImage(output);
        Assert.True(image.Width < 1600);
    }

    [Fact]
    public async Task A_target_that_cant_be_met_keeps_the_smallest_result_and_says_so()
    {
        var source = Photo("photo.jpg", MagickFormat.Jpeg);
        var (output, file) = await CleanAsync(source, "jpg", 2_000);
        Assert.True(new FileInfo(output).Length > 2_000);
        Assert.True(new FileInfo(output).Length < new FileInfo(source).Length);
        Assert.Equal("notice.shrink_missed", file.NoticeKey);
    }
}
