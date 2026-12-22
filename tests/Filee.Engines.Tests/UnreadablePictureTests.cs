// A Word picture Magick can't decode (EMF on macOS and Linux, broken data) is left as a grey box instead of failing the
// whole document (issue #1923).

using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using ImageMagick;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using static Filee.Engines.Tests.DocxBuilder;
using static Filee.Engines.Tests.HwpxAssert;

namespace Filee.Engines.Tests;

public class UnreadablePictureTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const long Width = 1800000, Height = 720000;

    /// <summary>
    /// Text, a readable PNG, an .emf part whose bytes are no picture at all (Magick has no EMF decoder off Windows and
    /// can't read these on Windows either), more text.
    /// </summary>
    private string WordFile()
    {
        var docx = new DocxBuilder();
        using var logo = new MagickImage("gradient:#1D9E75-#7F77DD", 300, 120) { Format = MagickFormat.Png };
        var good = docx.Image(logo.ToByteArray());
        var bad = docx.Image("not a picture"u8.ToArray(), "emf");
        docx.Paragraph(P(R("Before")))
            .Paragraph(P(InlinePicture(good, Width, Height)))
            .Paragraph(P(R("Between")))
            .Paragraph(P(InlinePicture(bad, Width, Height)))
            .Paragraph(P(R("After")));
        return docx.Save(Path.Combine(fx.NewFolder(), "pictures.docx"));
    }

    private async Task<string> ConvertAsync(string target)
    {
        var job = await fx.ConvertAsync([WordFile()], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job.Outputs.Single();
    }

    [Fact]
    public async Task The_hwpx_keeps_the_text_and_the_readable_picture_and_a_grey_box_for_the_other()
    {
        var hwpx = await ConvertAsync("hwpx");

        ValidPackage(hwpx, expectImages: 2);
        var text = ReadBackText(hwpx);
        Assert.Contains("Before", text);
        Assert.Contains("Between", text);
        Assert.Contains("After", text);
        Assert.Equal(2, Xml(hwpx).Descendants(Hp + "pic").Count());

        using var zip = ZipFile.OpenRead(hwpx);
        using (var readable = new MagickImage(Bytes(zip, "BinData/image1.png")))
            Assert.Equal((300u, 120u), (readable.Width, readable.Height));
        using var placeholder = new MagickImage(Bytes(zip, "BinData/image2.png"));
        Assert.Equal((1u, 1u), (placeholder.Width, placeholder.Height));
        Assert.Equal(new MagickColor("#E6E6E6"), placeholder.GetPixels().GetPixel(0, 0).ToColor());
    }

    [Fact]
    public async Task The_pdf_keeps_the_text()
    {
        var rhwp = fx.Converters.Single(c => c.Id == "rhwp");
        Assert.SkipUnless(fx.Catalog.StatusOf(rhwp).IsAvailable, "rhwp not found (pwsh build/fetch-engines.ps1 -Only rhwp)");

        using var pdf = PdfDocument.Open(await ConvertAsync("pdf"));
        var text = string.Concat(pdf.GetPages().Select(p => p.Text));
        Assert.Contains("Before", text);
        Assert.Contains("Between", text);
        Assert.Contains("After", text);
    }

    [Fact]
    public async Task The_left_out_picture_is_named_in_the_log()
    {
        var dir = fx.NewFolder();
        var output = Path.Combine(dir, "pictures.hwpx");
        var logger = new HardwareEncodingTests.ListLogger();
        var step = new ConversionStep(WordFile(), "docx", "hwpx", new Preset { TargetFormat = "hwpx" }, new FixedPath(output), dir);

        await new HwpxConverter(logger).ConvertAsync(step, null, TestContext.Current.CancellationToken);

        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(".emf", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("chart.img", true)] // told by its bytes, whatever its name says
    [InlineData("chart.emf", true)]
    [InlineData("chart.wmf", false)]
    public void A_metafile_is_drawn_by_filees_renderer_on_every_platform(string name, bool emf)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, emf
            ? new EmfBuilder(192, 96).Brush(1, 0x0000FF).Select(1).Rectangle(0, 0, 96, 96).ToArray()
            : new WmfBuilder(192, 96).Brush(0x0000FF).Select(0).Rectangle(0, 0, 96, 96).ToArray());
        using var target = new MemoryStream();
        var logger = new HardwareEncodingTests.ListLogger();

        Assert.True(PicturePng.Write(path, target, logger, TestContext.Current.CancellationToken));

        Assert.Empty(logger.Entries);
        using var picture = new MagickImage(target.ToArray());
        Assert.True(picture.Width > 192, $"{picture.Width} wide");
        var red = picture.GetPixels().GetPixel((int)picture.Width / 4, (int)picture.Height / 2).ToColor()!;
        Assert.True(red.R > 240 && red.G < 20, red.ToString());
    }

    [Fact]
    public void A_missing_picture_file_still_fails()
    {
        // Our own temp file gone is no decode failure: the job stops as before.
        var missing = Path.Combine(fx.NewFolder(), "gone.emf");
        using var target = new MemoryStream();

        Assert.Throws<FileNotFoundException>(() =>
            PicturePng.Write(missing, target, new HardwareEncodingTests.ListLogger(), TestContext.Current.CancellationToken));
    }

    private static byte[] Bytes(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
