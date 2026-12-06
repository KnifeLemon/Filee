// "Clean" for PDFs: what the detectors find is taken out of the text, not drawn over; pages with nothing on them keep
// their vector text; a PDF can be shrunk to a size.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Pdf;
using ImageMagick;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class CleanPdfRedactionTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static Preset Tool() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CleanId);

    private async Task<string> CleanAsync(string source, Action<Preset>? edit = null, long target = 0, IEnumerable<PdfPageArea>? drawn = null)
    {
        var tool = Tool();
        edit?.Invoke(tool);
        var preset = CleanTool.ConversionOf(tool, "pdf", new RoutePlanner(fx.Converters), null, target, drawn);
        var job = await fx.ConvertAsync([source], preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private static List<string> PageTexts(string path)
    {
        using var pdf = PigDocument.Open(path);
        return [.. pdf.GetPages().Select(p => p.Text)];
    }

    [Fact]
    public async Task Found_text_is_gone_from_the_text_layer_and_the_rest_stays_searchable()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "report.pdf",
            ["Quarterly report", "Contact jane.doe@example.com today", "Server 192.168.10.42"],
            ["Appendix with nothing personal"]);
        var output = await CleanAsync(source);

        var texts = PageTexts(output);
        Assert.Equal(2, texts.Count);
        Assert.DoesNotContain("jane.doe", texts[0]);
        Assert.DoesNotContain("192.168", texts[0]);
        Assert.Contains("Quarterly", texts[0]);  // the invisible layer keeps what wasn't covered
        Assert.Contains("Appendix", texts[1]);   // a page with nothing on it is copied as it is

        // Nothing of it anywhere in the file's bytes either.
        var raw = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("jane.doe", raw);
        Assert.DoesNotContain("192.168.10.42", raw);
    }

    [Fact]
    public async Task The_redacted_page_is_covered_where_the_text_was()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "one.pdf", ["Mail jane.doe@example.com"]);
        var output = await CleanAsync(source);
        var picture = Path.Combine(fx.NewFolder(), "page.png");
        await File.WriteAllBytesAsync(picture, PDFtoImageRender(output), TestContext.Current.CancellationToken);
        using var image = new MagickImage(picture);
        // The address starts about 85 pt from the left, on the line at 780 pt from the bottom (62 pt from the top).
        var x = (uint)(120 / 595.0 * image.Width);
        var y = (uint)(58 / 842.0 * image.Height);
        using var pixels = image.GetPixels();
        var colour = pixels.GetPixel((int)x, (int)y).ToColor()!;
        Assert.True(colour.R < 40 && colour.G < 40 && colour.B < 40, $"a black box over the address, got {colour}");
    }

    private static byte[] PDFtoImageRender(string pdf)
    {
#pragma warning disable CA1416
        using var bitmap = PDFtoImage.Conversion.ToImage(File.ReadAllBytes(pdf), 0, null, new PDFtoImage.RenderOptions(Dpi: 72));
        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
#pragma warning restore CA1416
        return data.ToArray();
    }

    [Fact]
    public async Task A_turned_off_detector_leaves_its_text()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "ip.pdf", ["Server 192.168.10.42"]);
        var output = await CleanAsync(source, tool => tool.Clean.DisabledDetectors = ["ip"]);
        Assert.Contains("192.168.10.42", PageTexts(output)[0]);
    }

    [Fact]
    public async Task A_drawn_part_takes_the_words_under_it()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "drawn.pdf", ["Codename BLUEBIRD launches"]);
        // The top tenth of the page, all across.
        var output = await CleanAsync(source, drawn: [new PdfPageArea { Page = 0, Area = new HiddenArea { X = 0, Y = 0, Width = 1, Height = 0.1 } }]);
        Assert.DoesNotContain("BLUEBIRD", PageTexts(output)[0]);
    }

    [Fact]
    public void Text_still_there_after_redaction_refuses_the_file()
    {
        var source = CleanMetadataTests.MakeTaggedPdf(fx.NewFolder(), "leak.pdf", ["secret jane.doe@example.com"]);
        var refused = Assert.Throws<ConversionRefusedException>(() => PdfRedactor.Verify(source, ["jane.doe@example.com"]));
        Assert.Equal("error.redaction_leak", refused.ErrorKey);
        Assert.DoesNotContain("jane.doe", refused.Detail); // the message doesn't repeat it
    }

    [Fact]
    public async Task A_pdf_with_a_photo_is_shrunk_under_its_target()
    {
        var dir = fx.NewFolder();
        // A PDF holding one large noisy photo: about 1 MB as it is.
        var photo = Path.Combine(dir, "photo.png");
        using (var image = new MagickImage("plasma:", 1600, 1200))
            image.Write(photo, MagickFormat.Png);
        var job = await fx.ConvertAsync([photo], new Preset { TargetFormat = "pdf" });
        var source = Assert.Single(job.Outputs);
        var before = new FileInfo(source).Length;
        const long target = 100_000; // well under the photo as a good JPEG (about 300 KB)

        var output = await CleanAsync(source, target: target);
        var size = new FileInfo(output).Length;
        Assert.True(size <= target, $"{size} > {target} (from {before})");
        Assert.True(size >= target * 0.5, $"{size} is far under {target}: the search should land near it");
    }
}
