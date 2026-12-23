// "Rasterize PDF" (#2417): every page of a PDF becomes one picture, written into a new PDF at the page's own size.
// The PDFs are built in the test; the output is checked with PDFsharp (pages, sizes), PdfPig (no text, one image per
// page) and by rendering it again where the coloured witnesses of the source page show up.
using System.Globalization;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PDFtoImage;
using SkiaSharp;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class PdfRasterizeTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    private static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Fill(double r, double g, double b, double x, double y, double w, double h) =>
        $"{F(r)} {F(g)} {F(b)} rg {F(x)} {F(y)} {F(w)} {F(h)} re f ";

    /// <summary>Builds a PDF: each page has its media box, an optional crop box, a /Rotate and a content stream.</summary>
    private static string Pdf(string path, params (double Width, double Height, double[]? Crop, int Rotate, string Content)[] pages)
    {
        var count = pages.Length;
        var fontId = 3 + count * 2;
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", "" };
        var kids = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var pageId = 3 + i * 2;
            var contentId = pageId + 1;
            kids.Add($"{pageId} 0 R");
            var page = pages[i];
            var crop = page.Crop is null ? "" : $" /CropBox [{string.Join(" ", page.Crop.Select(v => F(v)))}]";
            var rotate = page.Rotate == 0 ? "" : $" /Rotate {page.Rotate}";
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(page.Width)} {F(page.Height)}]{crop}{rotate} /Contents {contentId} 0 R /Resources << /Font << /Helv {fontId} 0 R >> >> >>");
            objects.Add(RawPdf.Stream("", page.Content));
        }
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(" ", kids)}] /Count {count} >>";
        objects.Add(Helvetica);
        return RawPdf.Write(path, objects.ToArray());
    }

    private static Preset Rasterize(int dpi = 72, string range = "")
    {
        var preset = new Preset { TargetFormat = "pdf" };
        preset.Pdf.Rasterize = true;
        preset.Output.FileNamePattern = "{name}_raster";
        preset.Pdf.RenderDpi = dpi;
        preset.Pdf.PageRange = range;
        return preset;
    }

    private static string Detail(ConversionJob job) =>
        string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));

#pragma warning disable CA1416 // PDFtoImage annotates its calls for mobile platforms; these tests run on the desktop
    private static SKBitmap Render(string path, int page, int dpi) =>
        Conversion.ToImages(File.ReadAllBytes(path), [page], null, new RenderOptions(Dpi: dpi, BackgroundColor: SKColors.White)).First();
#pragma warning restore CA1416

    private static void AssertColor(SKBitmap bitmap, int x, int y, byte r, byte g, byte b)
    {
        var c = bitmap.GetPixel(x, y);
        Assert.True(Math.Abs(c.Red - r) <= 8 && Math.Abs(c.Green - g) <= 8 && Math.Abs(c.Blue - b) <= 8,
            $"pixel ({x},{y}) is {c}, expected about {r},{g},{b}");
    }

    private static (int X, int Y) Centre(SKBitmap bitmap, byte r, byte g, byte b)
    {
        long sumX = 0, sumY = 0, count = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var c = bitmap.GetPixel(x, y);
                if (Math.Abs(c.Red - r) <= 20 && Math.Abs(c.Green - g) <= 20 && Math.Abs(c.Blue - b) <= 20)
                {
                    sumX += x;
                    sumY += y;
                    count++;
                }
            }
        }
        Assert.True(count > 0, $"the rendered page has no pixels of {r},{g},{b}");
        return ((int)(sumX / count), (int)(sumY / count));
    }

    [Fact]
    public async Task A_single_page_with_text_becomes_one_image_page()
    {
        var folder = fx.NewFolder();
        var input = Pdf(Path.Combine(folder, "page.pdf"), (300, 200, null, 0,
            Fill(1, 0, 0, 20, 20, 60, 40) + Fill(0, 0, 1, 240, 140, 40, 40) + "BT /Helv 14 Tf 0 g 20 160 Td (HELLO-RASTER) Tj ET"));
        using (var original = PigDocument.Open(input))
            Assert.Contains("HELLO-RASTER", original.GetPage(1).Text);

        var job = await fx.ConvertAsync([input], Rasterize());

        Assert.True(job.State == JobState.Completed, Detail(job));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("page_raster.pdf", Path.GetFileName(output));
        using var doc = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Equal(1, doc.PageCount);
        Assert.Equal(300, doc.Pages[0].Width.Point, 2);
        Assert.Equal(200, doc.Pages[0].Height.Point, 2);
        using var paper = PigDocument.Open(output);
        var page = paper.GetPage(1);
        Assert.Equal("", page.Text.Trim()); // no text layer left
        var image = Assert.Single(page.GetImages());
        Assert.Equal(300, image.WidthInSamples);
        Assert.Equal(200, image.HeightInSamples);
        using var render = Render(output, 0, 72);
        AssertColor(render, 50, 160, 255, 0, 0);     // red box, bottom left of the page
        AssertColor(render, 260, 40, 0, 0, 255);     // blue box, top right
        AssertColor(render, 150, 100, 255, 255, 255); // paper
    }

    [Fact]
    public async Task Pages_keep_their_order_sizes_and_dpi()
    {
        var folder = fx.NewFolder();
        var input = Pdf(Path.Combine(folder, "mixed.pdf"),
            (300, 200, null, 0, Fill(1, 0, 0, 100, 80, 60, 40)),
            (200, 300, null, 0, Fill(0, 0, 1, 80, 120, 40, 60)),
            (612.5, 792.25, null, 0, Fill(0, 0.5, 0, 280, 350, 60, 50)));

        var job = await fx.ConvertAsync([input], Rasterize(144));

        Assert.True(job.State == JobState.Completed, Detail(job));
        var outputs = job.Outputs.ToList();
        using var doc = PdfReader.Open(Assert.Single(job.Outputs), PdfDocumentOpenMode.Import);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal(300, doc.Pages[0].Width.Point, 2);
        Assert.Equal(200, doc.Pages[0].Height.Point, 2);
        Assert.Equal(200, doc.Pages[1].Width.Point, 2);
        Assert.Equal(300, doc.Pages[1].Height.Point, 2);
        // The page keeps the fractional size it had: at 144 DPI a picture is 1225 x 1585 pixels, which back-calculated
        // would be 612.5 x 792.5 points. The page must still say 792.25.
        Assert.Equal(612.5, doc.Pages[2].Width.Point, 2);
        Assert.Equal(792.25, doc.Pages[2].Height.Point, 2);
        using var paper = PigDocument.Open(outputs[0]);
        var firstImage = Assert.Single(paper.GetPage(1).GetImages());
        Assert.Equal(600, firstImage.WidthInSamples);
        Assert.Equal(400, firstImage.HeightInSamples);
        var thirdImage = Assert.Single(paper.GetPage(3).GetImages());
        Assert.Equal(1225, thirdImage.WidthInSamples);
        Assert.InRange(thirdImage.HeightInSamples, 1584, 1585);
        using var first = Render(outputs[0], 0, 72);
        using var second = Render(outputs[0], 1, 72);
        using var third = Render(outputs[0], 2, 72);
        AssertColor(first, 130, 100, 255, 0, 0);
        AssertColor(second, 100, 150, 0, 0, 255);
        AssertColor(third, 310, 792 - 375, 0, 128, 0);
    }

    [Fact]
    public async Task CropBox_and_rotation_are_kept_as_the_page_shows_them()
    {
        var folder = fx.NewFolder();
        var crop = Pdf(Path.Combine(folder, "crop.pdf"), (400, 400, [50, 50, 350, 350], 0,
            Fill(1, 0, 0, 60, 60, 40, 40) + Fill(0, 0, 1, 300, 300, 30, 30)));
        var cropJob = await fx.ConvertAsync([crop], Rasterize());
        Assert.True(cropJob.State == JobState.Completed, Detail(cropJob));
        using (var doc = PdfReader.Open(Assert.Single(cropJob.Outputs), PdfDocumentOpenMode.Import))
        {
            Assert.Equal(300, doc.Pages[0].Width.Point, 2);
            Assert.Equal(300, doc.Pages[0].Height.Point, 2);
        }
        AssertSameAsTheSourceShows(crop, cropJob.Outputs.Single());

        var rotated = Pdf(Path.Combine(folder, "rotated.pdf"), (300, 200, null, 90,
            Fill(1, 0, 0, 10, 10, 40, 30) + Fill(0, 0, 1, 240, 160, 40, 30)));
        var rotatedJob = await fx.ConvertAsync([rotated], Rasterize());
        Assert.True(rotatedJob.State == JobState.Completed, Detail(rotatedJob));
        using (var doc = PdfReader.Open(Assert.Single(rotatedJob.Outputs), PdfDocumentOpenMode.Import))
        {
            Assert.Equal(200, doc.Pages[0].Width.Point, 2);
            Assert.Equal(300, doc.Pages[0].Height.Point, 2);
        }
        AssertSameAsTheSourceShows(rotated, rotatedJob.Outputs.Single());
    }

    private static void AssertSameAsTheSourceShows(string source, string output)
    {
        using var before = Render(source, 0, 72);
        using var after = Render(output, 0, 72);
        Assert.Equal(before.Width, after.Width);
        Assert.Equal(before.Height, after.Height);
        // The coloured boxes are the witnesses: wherever the page shows one, the image page shows it at the same place.
        foreach (var (r, g, b) in new (byte R, byte G, byte B)[] { (255, 0, 0), (0, 0, 255) })
        {
            var (x, y) = Centre(before, r, g, b);
            AssertColor(after, x, y, r, g, b);
        }
    }

    [Fact]
    public async Task A_page_range_picks_the_pages_in_order()
    {
        var folder = fx.NewFolder();
        var input = Pdf(Path.Combine(folder, "two.pdf"),
            (200, 100, null, 0, Fill(1, 0, 0, 90, 60, 20, 20)),
            (300, 150, null, 0, Fill(0, 0, 1, 140, 70, 20, 20)));

        var job = await fx.ConvertAsync([input], Rasterize(range: "2"));

        Assert.True(job.State == JobState.Completed, Detail(job));
        using var doc = PdfReader.Open(Assert.Single(job.Outputs), PdfDocumentOpenMode.Import);
        Assert.Equal(1, doc.PageCount);
        Assert.Equal(300, doc.Pages[0].Width.Point, 2);
    }

    [Fact]
    public async Task Damaged_pdfs_and_oversized_pages_are_refused_without_output()
    {
        var folder = fx.NewFolder();
        var damaged = Path.Combine(folder, "damaged.pdf");
        await File.WriteAllTextAsync(damaged, "this is not a PDF", TestContext.Current.CancellationToken);
        var bad = await fx.ConvertAsync([damaged], Rasterize());
        Assert.NotEqual(JobState.Completed, bad.State);
        Assert.Empty(bad.Outputs);
        Assert.Equal("this is not a PDF", await File.ReadAllTextAsync(damaged, TestContext.Current.CancellationToken));

        var wide = Pdf(Path.Combine(folder, "wide.pdf"), (20000, 100, null, 0, ""));
        var tooWide = await fx.ConvertAsync([wide], Rasterize());
        Assert.NotEqual(JobState.Completed, tooWide.State);
        Assert.Empty(tooWide.Outputs);
        Assert.Contains("too large to rasterize", FailedDetail(tooWide), StringComparison.OrdinalIgnoreCase);

        var tall = Pdf(Path.Combine(folder, "tall.pdf"), (5000, 50, null, 0, ""));
        var tooManyPixels = await fx.ConvertAsync([tall], Rasterize(1200));
        Assert.NotEqual(JobState.Completed, tooManyPixels.State);
        Assert.Empty(tooManyPixels.Outputs);
        Assert.Contains("too large to rasterize at 1200 DPI", FailedDetail(tooManyPixels), StringComparison.OrdinalIgnoreCase);

        // 13,334 x 13,334 pixels are more than 256 megapixels' worth a page may have at 120 DPI, with sides that fit.
        var big = Pdf(Path.Combine(folder, "big.pdf"), (10000, 10000, null, 0, ""));
        var tooMuch = await fx.ConvertAsync([big], Rasterize(120));
        Assert.NotEqual(JobState.Completed, tooMuch.State);
        Assert.Empty(tooMuch.Outputs);
        Assert.Contains("too many pixels", FailedDetail(tooMuch), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Pages_that_are_many_pixels_only_together_are_all_drawn()
    {
        // Three pages of 100 megapixels each: a long document, in few pages.
        var folder = fx.NewFolder();
        var input = Pdf(Path.Combine(folder, "together.pdf"),
            (7200, 7200, null, 0, ""), (7200, 7200, null, 0, ""), (7200, 7200, null, 0, ""));

        var job = await fx.ConvertAsync([input], Rasterize(100));

        Assert.True(job.State == JobState.Completed, Detail(job));
        using var doc = PdfReader.Open(Assert.Single(job.Outputs), PdfDocumentOpenMode.Import);
        Assert.Equal(3, doc.PageCount);
    }

    [Fact]
    public async Task Split_files_keep_the_numbers_of_their_pages_and_hold_pictures_only()
    {
        var folder = fx.NewFolder();
        var input = Pdf(Path.Combine(folder, "three.pdf"),
            (200, 100, null, 0, "BT /Helv 14 Tf 0 g 20 60 Td (ONE) Tj ET"),
            (210, 100, null, 0, "BT /Helv 14 Tf 0 g 20 60 Td (TWO) Tj ET"),
            (220, 100, null, 0, "BT /Helv 14 Tf 0 g 20 60 Td (THREE) Tj ET"));
        var plain = new Preset { TargetFormat = "pdf", Pdf = { SplitPages = true, PageRange = "2-3" }, Output = { FileNamePattern = "{name}_raster" } };
        var preset = Rasterize(range: "2-3");
        preset.Pdf.SplitPages = true;

        var expected = await fx.ConvertAsync([input], plain);
        var names = expected.Outputs.Select(Path.GetFileName).ToArray();
        foreach (var output in expected.Outputs)
            File.Delete(output);
        var job = await fx.ConvertAsync([input], preset);

        Assert.True(job.State == JobState.Completed, Detail(job));
        Assert.Equal(names, job.Outputs.Select(Path.GetFileName));
        Assert.Equal([210, 220], job.Outputs.Select(output =>
        {
            using var paper = PigDocument.Open(output);
            Assert.Empty(paper.GetPage(1).Text);
            return (int)Math.Round(paper.GetPage(1).Width);
        }));
    }

    [Fact]
    public async Task A_page_with_a_photo_becomes_a_jpeg_and_a_page_of_text_stays_lossless()
    {
        var folder = fx.NewFolder();
        // Noise, as in a photo: lossless it is several times the size of a JPEG.
        var photo = Path.Combine(folder, "photo.jpg");
        using (var bitmap = new SKBitmap(600, 400))
        {
            var random = new Random(7);
            bitmap.Pixels = Enumerable.Range(0, 600 * 400).Select(_ => new SKColor((byte)random.Next(90, 160), (byte)random.Next(90, 160), (byte)random.Next(90, 160))).ToArray();
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
            await File.WriteAllBytesAsync(photo, data.ToArray(), TestContext.Current.CancellationToken);
        }
        var scan = Assert.Single((await fx.ConvertAsync([photo], new Preset { TargetFormat = "pdf" })).Outputs);
        var text = Pdf(Path.Combine(folder, "text.pdf"), (300, 200, null, 0, "BT /Helv 14 Tf 0 g 20 160 Td (SHARP) Tj ET"));

        var scanned = await fx.ConvertAsync([scan], Rasterize(150));
        var written = await fx.ConvertAsync([text], Rasterize(150));

        Assert.True(scanned.State == JobState.Completed, Detail(scanned));
        Assert.Contains("/DCTDecode", await File.ReadAllTextAsync(Assert.Single(scanned.Outputs), System.Text.Encoding.Latin1, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("/DCTDecode", await File.ReadAllTextAsync(Assert.Single(written.Outputs), System.Text.Encoding.Latin1, TestContext.Current.CancellationToken));
    }

    private static string FailedDetail(ConversionJob job) => job.Files.Single(f => f.State == FileState.Failed).ErrorDetail;

    [Fact]
    public async Task Flatten_keeps_its_selectable_text()
    {
        var folder = fx.NewFolder();
        var input = Pdf(Path.Combine(folder, "text.pdf"), (300, 200, null, 0, "BT /Helv 14 Tf 0 g 20 160 Td (STILL-TEXT) Tj ET"));
        var preset = new Preset { TargetFormat = "pdf" };
        preset.Pdf.Flatten = true;

        var job = await fx.ConvertAsync([input], preset);

        Assert.True(job.State == JobState.Completed, Detail(job));
        using var paper = PigDocument.Open(Assert.Single(job.Outputs));
        Assert.Contains("STILL-TEXT", paper.GetPage(1).Text);
    }
}
