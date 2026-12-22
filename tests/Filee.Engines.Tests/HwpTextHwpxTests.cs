// HWPX text extraction (2.x's Unhwp tests, run on the built-in engines' hwp-text): a table nested in a cell and a
// floating picture with text after its caption (issue #2081). The input is the Hangul-style package HwpxReaderTests
// builds, which carries both shapes.

using Filee.Core.Conversion;
using Filee.Core.Presets;

namespace Filee.Engines.Tests;

public class HwpTextHwpxTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<string> ConvertAsync(string hwpx, string target)
    {
        var job = await fx.ConvertAsync([hwpx], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (await File.ReadAllTextAsync(job.Outputs.Single(), TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
    }

    private void SkipUnlessHwpText()
    {
        var status = fx.Catalog.StatusOf(fx.Converters.Single(c => c.Id == "hwp-text"));
        Assert.SkipUnless(status.IsAvailable, $"hwp-text not available ({status.ReasonKey})");
    }

    [Theory]
    [InlineData("txt")]
    [InlineData("md")]
    [InlineData("html")]
    public async Task Nested_table_keeps_the_cells_of_the_inner_table(string target)
    {
        SkipUnlessHwpText();

        var output = await ConvertAsync(HwpxReaderTests.HangulStylePackage(fx.NewFolder()), target);

        Assert.Contains("안쪽", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_captioned_pictures_keep_their_order(bool oneRun)
    {
        SkipUnlessHwpText();

        var output = await ConvertAsync(HwpxReaderTests.HangulStylePackage(fx.NewFolder(), twoCaptions: true, oneRun), "txt");

        var first = output.IndexOf("그림 설명", StringComparison.Ordinal);
        var second = output.IndexOf("둘째 그림 설명", StringComparison.Ordinal);
        Assert.True(first >= 0 && second > first, $"captions are missing or reversed:{Environment.NewLine}{output}");
    }

    [Theory]
    [InlineData("txt", false)]
    [InlineData("md", false)]
    [InlineData("html", false)]
    [InlineData("txt", true)] // the text after the picture is in the picture's own run
    [InlineData("md", true)]
    [InlineData("html", true)]
    public async Task Floating_picture_caption_follows_the_complete_anchor_sentence(string target, bool oneRun)
    {
        SkipUnlessHwpText();

        var output = await ConvertAsync(HwpxReaderTests.HangulStylePackage(fx.NewFolder(), oneRun: oneRun), target);

        foreach (var expected in new[] { "그림 앞", "그림 뒤", "그림 설명", "설명 둘째 줄" })
            Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.True(output.IndexOf("그림 뒤", StringComparison.Ordinal) < output.IndexOf("그림 설명", StringComparison.Ordinal),
            $"the caption should follow the anchor paragraph:{Environment.NewLine}{output}");
    }
}
