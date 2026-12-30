// A multi-page PDF to TIFF used to keep every rendered page in memory until the end (#2682). ImageMagick's pixel
// cache limits are global, so this runs on its own, like the other pixel cache limit test.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Filee.Engines.Tests;

[Collection(PixelCacheLimits.Name)]
public sealed class PdfMultiPageMemoryTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Fact]
    public async Task Multi_page_pdf_to_tiff_streams_its_pages_under_a_limit_that_holds_only_a_few()
    {
        var dir = fx.NewFolder();
        var pdf = Path.Combine(dir, "pages.pdf");
        using (var document = new PdfDocument())
        {
            for (var i = 0; i < 10; i++)
            {
                var page = document.AddPage();
                page.Width = XUnit.FromPoint(1200);
                page.Height = XUnit.FromPoint(1200);
                using var graphics = XGraphics.FromPdfPage(page);
                graphics.DrawRectangle(new XSolidBrush(XColor.FromArgb(20 * i, 0, 0)), 0, 0, 1200, 1200);
            }
            document.Save(pdf);
        }

        var (memory, disk) = (ResourceLimits.Memory, ResourceLimits.Disk);
        ResourceLimits.Memory = 24UL << 20;
        ResourceLimits.Disk = 4UL << 20;
        ConversionJob job;
        try
        {
            job = await fx.ConvertAsync([pdf],
                new Preset { TargetFormat = "tiff", Image = { TiffCompression = TiffCompression.Lzw }, Pdf = { RenderDpi = 72 } });
        }
        finally
        {
            (ResourceLimits.Memory, ResourceLimits.Disk) = (memory, disk);
        }

        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
        using var pages = new MagickImageCollection(Assert.Single(job.Outputs));
        Assert.Equal(10, pages.Count);
        Assert.All(pages, page => Assert.Equal((1200u, 1200u), (page.Width, page.Height)));
        // Each page keeps its own picture, in the order of the PDF.
        Assert.Equal(Enumerable.Range(0, 10).Select(i => (byte)(20 * i)),
            pages.Select(page => page.GetPixels().GetPixel(600, 600).ToColor()!.R));
    }
}
