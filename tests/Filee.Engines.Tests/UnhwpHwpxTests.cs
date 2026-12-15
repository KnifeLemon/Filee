// HWPX text extraction with Unhwp: a table nested in a cell and a floating picture with text after its caption
// (issue #2081). The input is the Hangul-style package HwpxReaderTests builds, which carries both shapes.

using System.IO.Compression;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp;

namespace Filee.Engines.Tests;

public class UnhwpHwpxTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<string> ConvertAsync(string hwpx, string target)
    {
        var job = await fx.ConvertAsync([hwpx], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (await File.ReadAllTextAsync(job.Outputs.Single(), TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
    }

    private void SkipUnlessUnhwp()
    {
        var status = fx.Catalog.StatusOf(fx.Converters.Single(c => c.Id == "unhwp"));
        Assert.SkipUnless(status.IsAvailable, $"unhwp not available ({status.ReasonKey})");
    }

    [Theory]
    [InlineData("txt")]
    [InlineData("md")]
    [InlineData("html")]
    public async Task Nested_table_keeps_the_cells_of_the_inner_table(string target)
    {
        SkipUnlessUnhwp();

        var output = await ConvertAsync(HwpxReaderTests.HangulStylePackage(fx.NewFolder()), target);

        Assert.Contains("안쪽", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_captioned_pictures_keep_their_order(bool oneRun)
    {
        SkipUnlessUnhwp();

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
        SkipUnlessUnhwp();

        var output = await ConvertAsync(HwpxReaderTests.HangulStylePackage(fx.NewFolder(), oneRun: oneRun), target);

        foreach (var expected in new[] { "그림 앞", "그림 뒤", "그림 설명", "설명 둘째 줄" })
            Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.True(output.IndexOf("그림 뒤", StringComparison.Ordinal) < output.IndexOf("그림 설명", StringComparison.Ordinal),
            $"the caption should follow the anchor paragraph:{Environment.NewLine}{output}");
    }

    /// <summary>
    /// What Unhwp gets to read: [1] and [2] stand for captioned pictures, and the expected paragraphs are separated by "|".
    /// </summary>
    [Theory]
    [InlineData("<hp:run><hp:t>before </hp:t>[1]</hp:run><hp:run><hp:t>after</hp:t></hp:run>", "before after|caption 1")]
    [InlineData("<hp:run><hp:t>before </hp:t>[1]<hp:t>after</hp:t></hp:run>", "before after|caption 1")]
    [InlineData("<hp:run>[1]<hp:t>middle</hp:t>[2]</hp:run>", "middle|caption 1|caption 2")] // the second keeps its place behind the first
    [InlineData("<hp:run><hp:t>before</hp:t>[1]</hp:run>", null)] // nothing follows: Unhwp keeps both as they are
    [InlineData("<hp:run><hp:t>before</hp:t>[1]<hp:t> </hp:t></hp:run>", null)]
    public void Captions_move_behind_the_paragraph_when_text_follows_the_picture(string runs, string? expected)
    {
        static string Picture(int number) =>
            $"<hp:pic><hp:caption><hp:subList><hp:p><hp:run><hp:t>caption {number}</hp:t></hp:run></hp:p></hp:subList></hp:caption></hp:pic>";
        var dir = fx.NewFolder();
        var hwpx = Path.Combine(dir, "captions.hwpx");
        using (var zip = ZipFile.Open(hwpx, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("Contents/section0.xml").Open()))
        {
            writer.Write("<hs:sec xmlns:hs=\"http://www.hancom.co.kr/hwpml/2011/section\" xmlns:hp=\"http://www.hancom.co.kr/hwpml/2011/paragraph\"><hp:p>"
                + runs.Replace("[1]", Picture(1), StringComparison.Ordinal).Replace("[2]", Picture(2), StringComparison.Ordinal) + "</hp:p></hs:sec>");
        }

        var copy = UnhwpCaptions.MoveOut(hwpx, dir);

        if (expected is null)
        {
            Assert.Null(copy);
            return;
        }
        Assert.NotNull(copy);
        using var read = ZipFile.OpenRead(copy);
        using var section = read.GetEntry("Contents/section0.xml")!.Open();
        var paragraphs = XDocument.Load(section, LoadOptions.PreserveWhitespace).Root!.Elements()
            .Select(p => string.Concat(p.Descendants().Where(e => e.Name.LocalName == "t").Select(t => t.Value)));
        Assert.Equal(expected, string.Join("|", paragraphs));
    }
}
