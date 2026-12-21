// Lossy photos → PDF go in as JPEG (#1873): stored losslessly, a 1.7 MB phone photo made a 13 MB PDF. The steps say
// "jpg" and the frame is read from a PNG (ImageMagick reads by content, not by the format the step names).

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Pdf;
using ImageMagick;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class HeicPdfTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>A photo-like picture (soft colour fields with sensor noise), optionally half see-through, as a PNG.</summary>
    private string Photo(bool transparent = false)
    {
        using var image = new MagickImage("plasma:", 480, 360);
        image.AddNoise(NoiseType.Gaussian, 0.5);
        if (transparent)
        {
            image.Alpha(AlphaAction.Set);
            image.Evaluate(Channels.Alpha, EvaluateOperator.Multiply, 0.5);
        }
        var path = Path.Combine(fx.NewFolder(), "photo.png");
        image.Write(path, MagickFormat.Png);
        return path;
    }

    /// <summary>The picture as a PDF, through PDFsharp's image → PDF step from <paramref name="from"/>.</summary>
    private async Task<string> ToPdfAsync(string picture, string from)
    {
        var dir = fx.NewFolder();
        var output = Path.Combine(dir, "photo.pdf");
        var step = new ConversionStep(picture, from, "pdf", new Preset { TargetFormat = "pdf" }, new SinglePath(output), dir);
        var written = await new PdfSharpConverter().ConvertAsync(step, null, TestContext.Current.CancellationToken);
        return written.Single();
    }

    /// <summary>The pictures on every page of the PDF.</summary>
    private static List<PdfDictionary> Pictures(PdfDocument document) =>
        [.. document.Pages.Cast<PdfPage>().SelectMany(page => page.Resources.Elements.GetDictionary("/XObject")!.Elements.Values)
            .Select(item => (PdfDictionary)((PdfReference)item!).Value)];

    private static string FilterOf(string pdf)
    {
        using var document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
        return Pictures(document).Single().Elements.GetName("/Filter");
    }

    [Theory]
    [InlineData("jpg", "/DCTDecode")]
    [InlineData("png", "/FlateDecode")]
    [InlineData("avif", "/FlateDecode")]
    [InlineData("webp", "/FlateDecode")]
    public async Task Lossy_photos_go_into_the_pdf_as_jpeg_others_losslessly(string from, string filter)
    {
        Assert.Equal(filter, FilterOf(await ToPdfAsync(Photo(), from)));
    }

    [Theory]
    [InlineData("jpg", true)]
    [InlineData("png", false)]
    [InlineData("avif", false)]
    [InlineData("webp", false)]
    [InlineData("tiff", false)]
    public void Only_jpeg_is_a_lossy_photo(string format, bool lossy) =>
        Assert.Equal(lossy, PdfSharpConverter.IsLossyPhoto(format));

    private sealed class SinglePath(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }
}
