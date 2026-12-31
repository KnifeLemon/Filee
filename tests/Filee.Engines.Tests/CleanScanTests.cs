// "Clean scan" (#1512) on generated photos of pages only (no sample files): a shadow gradient and uneven light, a page
// turned 3° and 7°, thin 1 px lines, a red stamp. The page is straightened, the paper becomes white, thin lines survive
// black and white, the stamp keeps its colour in colour, and three phone photos make a small three-page PDF.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using Filee.Engines.Pdf;
using ImageMagick;
using ImageMagick.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class CleanScanTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly MagickColor Paper = new("#F2EEE4");

    /// <summary>
    /// A page as a phone photographs it: a long bar near the top (for measuring the tilt), "text" rows of short bars,
    /// thin lines, optionally a red stamp; turned by <paramref name="tilt"/>°, then darkened by a shadow across it and
    /// a lamp's uneven light.
    /// </summary>
    private static MagickImage Page(int width = 1240, int height = 1754, double tilt = 0, bool stamp = false, bool shadow = true)
    {
        var page = new MagickImage(Paper, (uint)width, (uint)height);
        var ink = new Drawables().FillColor(new MagickColor("#1A1A1A")).DisableStrokeAntialias()
            .Rectangle(width * 0.15, height * 0.12, width * 0.85, height * 0.12 + 20);
        for (var row = 0; row < 12; row++)
        {
            var y = height * 0.35 + row * 40;
            for (var word = 0; word < 8; word++)
            {
                var x = width * 0.12 + word * width * 0.095;
                ink.Rectangle(x, y, x + width * 0.07, y + 14);
            }
        }
        ink.Draw(page);
        // Thin lines: black and mid-grey, 1 px.
        for (var i = 0; i < 4; i++)
        {
            var y = height * 0.72 + i * 30;
            new Drawables().DisableStrokeAntialias().StrokeWidth(1).StrokeColor(new MagickColor(i % 2 == 0 ? "#000000" : "#555555"))
                .Line(width * 0.1, y, width * 0.9, y).Draw(page);
        }
        if (stamp)
        {
            new Drawables().FillColor(new MagickColor("#D02828")).StrokeColor(new MagickColor("#D02828"))
                .Circle(width * 0.75, height * 0.88, width * 0.75 + 70, height * 0.88).Draw(page);
        }
        if (tilt != 0)
        {
            page.BackgroundColor = Paper;
            page.Rotate(tilt);
            page.Crop(new MagickGeometry((uint)width, (uint)height) { }, Gravity.Center);
            page.ResetPage();
        }
        if (shadow)
        {
            using var falloff = new MagickImage("gradient:white-#4A4A4A", (uint)height, (uint)width);
            falloff.Rotate(-90); // dark on the right
            page.Composite(falloff, CompositeOperator.Multiply);
            using var lamp = new MagickImage("radial-gradient:white-#B4B4B4", (uint)width, (uint)height);
            page.Composite(lamp, CompositeOperator.Multiply);
        }
        return page;
    }

    private static MagickImage Cleaned(MagickImage page, CleanScanMode mode)
    {
        ImageEncoder.ApplyOptions(page, new ImageOptions { CleanScan = mode }, "png");
        return page;
    }

    /// <summary>The slope of the long bar near the top, in degrees: its top edge at 30 % and at 70 % of the width.</summary>
    private static double Tilt(IMagickImage<byte> image)
    {
        using var grey = image.Clone();
        grey.Grayscale();
        var (width, height) = ((int)grey.Width, (int)grey.Height);
        var pixels = grey.GetPixels().ToByteArray(PixelMapping.RGB)!;
        int TopOfBar(int x)
        {
            for (var y = 0; y < height * 0.3; y++)
                if (pixels[(y * width + x) * 3] < 100)
                    return y;
            throw new Xunit.Sdk.XunitException($"no bar in column {x}");
        }
        int left = (int)(width * 0.3), right = (int)(width * 0.7);
        return Math.Atan2(TopOfBar(right) - TopOfBar(left), right - left) * 180 / Math.PI;
    }

    private static double Mean(IMagickImage<byte> image, int x, int y, int size = 24)
    {
        using var patch = image.CloneArea(new MagickGeometry(x, y, (uint)size, (uint)size));
        patch.Grayscale();
        return patch.GetPixels().ToByteArray(PixelMapping.RGB)!.Average(b => (double)b);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(-7)]
    public void A_turned_page_comes_out_straight(double degrees)
    {
        using var page = Page(tilt: degrees);
        Assert.InRange(Math.Abs(Tilt(page)), degrees * 0.7, 90); // the test picture is turned

        using var cleaned = Cleaned(page, CleanScanMode.Grey);

        Assert.InRange(Tilt(cleaned), -0.5, 0.5);
    }

    [Theory]
    [InlineData(CleanScanMode.Colour)]
    [InlineData(CleanScanMode.Grey)]
    [InlineData(CleanScanMode.BlackAndWhite)]
    public void The_shadowed_paper_becomes_white_in_every_corner(CleanScanMode mode)
    {
        using var page = Page(tilt: 3);
        static IEnumerable<double> Corners(IMagickImage<byte> image)
        {
            var (w, h) = ((int)image.Width, (int)image.Height);
            return new[] { (6, 6), (w - 30, 6), (6, h - 30), (w - 30, h - 30) }.Select(c => Mean(image, c.Item1, c.Item2));
        }
        var shadowed = Corners(page).Min();
        Assert.True(shadowed < 130, $"the darkest corner is {shadowed:0}"); // the photo has a real shadow

        using var cleaned = Cleaned(page, mode);

        Assert.All(Corners(cleaned), mean => Assert.True(mean > 235, $"{mode}: a corner is {mean:0}"));
    }

    [Fact]
    public void Thin_lines_survive_black_and_white()
    {
        using var cleaned = Cleaned(Page(), CleanScanMode.BlackAndWhite);

        var (width, height) = ((int)cleaned.Width, (int)cleaned.Height);
        var pixels = cleaned.GetPixels().ToByteArray(PixelMapping.RGB)!;
        Assert.All(pixels, value => Assert.True(value is 0 or 255));
        // Rows in the lower part that are black for most of their length: the four 1 px lines, grey ones too.
        var lines = 0;
        for (var y = (int)(height * 0.65); y < height; y++)
        {
            var black = 0;
            for (var x = 0; x < width; x++)
                if (pixels[(y * width + x) * 3] == 0)
                    black++;
            if (black > width * 0.6 && (y == 0 || RowBlack(pixels, width, y - 1) <= width * 0.6))
                lines++;
        }
        Assert.Equal(4, lines);
    }

    private static int RowBlack(byte[] pixels, int width, int y) => Enumerable.Range(0, width).Count(x => pixels[(y * width + x) * 3] == 0);

    [Fact]
    public void A_red_stamp_keeps_its_colour_in_colour_and_turns_grey_in_grey()
    {
        using var colour = Cleaned(Page(stamp: true), CleanScanMode.Colour);
        using var grey = Cleaned(Page(stamp: true), CleanScanMode.Grey);

        foreach (var (image, red) in new[] { (colour, true), (grey, false) })
        {
            // The stamp's centre, where the page was trimmed by no more than its border.
            var (x, y) = ((int)(image.Width * 0.75), (int)(image.Height * 0.88));
            var pixel = image.GetPixels().GetPixel(x, y).ToColor()!;
            var reddish = pixel.R - Math.Max(pixel.G, pixel.B);
            if (red)
                Assert.True(reddish > 80, $"stamp is {pixel}");
            else
                Assert.True(Math.Abs(reddish) < 8, $"stamp is {pixel}");
        }
    }

    /// <summary>The photo as a page of a PDF, through PDFsharp's image → PDF step with the "Clean scan" preset.</summary>
    private async Task<string> ToPdfAsync(string photo, Preset preset)
    {
        var dir = fx.NewFolder();
        var output = Path.Combine(dir, Path.GetFileNameWithoutExtension(photo) + ".pdf");
        var step = new ConversionStep(photo, "jpg", "pdf", preset, new SinglePath(output), dir);
        return (await new PdfSharpConverter().ConvertAsync(step, null, TestContext.Current.CancellationToken)).Single();
    }

    private static List<PdfDictionary> Pictures(PdfDocument document) =>
        [.. document.Pages.Cast<PdfPage>().Select(page => page.Resources.Elements.GetDictionary("/XObject")!.Elements.Values.Single())
            .Select(item => (PdfDictionary)((PdfReference)item!).Value)];

    private string Photo(string name, int width, int height, int seed)
    {
        using var page = Page(width, height, tilt: seed % 2 == 0 ? 3 : -2, stamp: true);
        page.AddNoise(NoiseType.Gaussian, 0.3); // sensor noise
        var path = Path.Combine(fx.NewFolder(), name);
        page.Quality = 92;
        page.Write(path, MagickFormat.Jpeg);
        return path;
    }

    [Fact]
    public async Task Three_phone_photos_make_a_small_pdf_in_their_order()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "clean-scan");
        string[] photos = [Photo("1.jpg", 2480, 3508, 0), Photo("2.jpg", 3508, 2480, 1), Photo("3.jpg", 2480, 3508, 2)];
        var pages = new List<PdfMergeInput>();
        foreach (var photo in photos)
            pages.Add(new(await ToPdfAsync(photo, preset), Path.GetFileName(photo)));
        var merged = Path.Combine(fx.NewFolder(), "scan.pdf");

        await new PdfSharpConverter().MergeAsync(pages, merged, sourceBookmarks: false, paper: null, TestContext.Current.CancellationToken);

        using var document = PdfReader.Open(merged, PdfDocumentOpenMode.Import);
        var pictures = Pictures(document);
        Assert.Equal(3, pictures.Count);
        var sizes = pictures.Select(p => (Width: p.Elements.GetInteger("/Width"), Height: p.Elements.GetInteger("/Height"))).ToList();
        Assert.Equal([false, true, false], sizes.Select(s => s.Width > s.Height)); // portrait, landscape, portrait
        Assert.All(sizes, s => Assert.InRange(Math.Max(s.Width, s.Height), 1500, 2339)); // scaled down, never above A4 at 200 dpi
        Assert.All(pictures, p => Assert.Equal("/DCTDecode", p.Elements.GetName("/Filter")));
        Assert.All(pictures, p => Assert.Equal("/DeviceGray", p.Elements.GetName("/ColorSpace")));
        var length = new FileInfo(merged).Length;
        Assert.True(length < 1_500_000, $"three pages are {length} bytes");
        // A4 paper, each page its own way up: not the photo's 72 or 96 dpi, which made pages 60-80 cm tall.
        var paper = document.Pages.Cast<PdfPage>().Select(page => (Width: (int)Math.Round(page.Width.Point), Height: (int)Math.Round(page.Height.Point))).ToList();
        Assert.Equal([(595, 842), (842, 595), (595, 842)], paper);
    }

    [Fact]
    public async Task Black_and_white_pages_are_one_bit_in_the_pdf()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "clean-scan");
        preset.Image.CleanScan = CleanScanMode.BlackAndWhite;

        var grey = new FileInfo(await ToPdfAsync(Photo("g.jpg", 1240, 1754, 0), BuiltInData.CreatePresets().Single(p => p.Id == "clean-scan"))).Length;
        var pdf = await ToPdfAsync(Photo("bw.jpg", 1240, 1754, 0), preset);

        using (var document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import))
            Assert.Equal(1, Pictures(document).Single().Elements.GetInteger("/BitsPerComponent"));
        Assert.True(new FileInfo(pdf).Length < grey, $"black and white {new FileInfo(pdf).Length} bytes, grey {grey}");
        // Shown the right way round, not inverted: white paper, black ink.
        var shown = PdfPreviewDocument.Open(pdf).RenderPage(1, 800, TestContext.Current.CancellationToken);
        using var page = new MagickImage(shown.Png);
        Assert.True(Mean(page, 4, 4, 16) > 240, $"paper is {Mean(page, 4, 4, 16):0}");
        var whole = Mean(page, 0, 0, (int)Math.Min(page.Width, page.Height));
        Assert.True(whole < 250, $"the page is all white ({whole:0}): no ink");
    }

    [Fact]
    public void A_dark_table_around_the_page_is_trimmed_and_paper_filling_the_photo_is_not()
    {
        using var table = new MagickImage(new MagickColor("#3A3530"), 1400, 1900);
        using (var page = Page(shadow: false))
            table.Composite(page, 80, 73);

        using var cleaned = Cleaned(table, CleanScanMode.Grey);
        using var filling = Cleaned(Page(), CleanScanMode.Grey);

        Assert.InRange((int)cleaned.Width, 1240, 1260);
        Assert.InRange((int)cleaned.Height, 1754, 1774);
        Assert.True(Mean(cleaned, 2, 2, 8) > 235, $"corner is {Mean(cleaned, 2, 2, 8):0}");
        Assert.Equal((1240u, 1754u), (filling.Width, filling.Height)); // a shadow across the paper is not a border
    }

    [Fact]
    public void Paper_filling_the_photo_with_its_shadow_in_the_top_left_corner_keeps_its_size()
    {
        using var page = Page();
        page.Flip();
        page.Flop(); // the darkest corner is now the top-left one

        using var cleaned = Cleaned(page, CleanScanMode.Grey);

        Assert.Equal((1240u, 1754u), (cleaned.Width, cleaned.Height));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(-7)]
    public void A_crooked_page_on_a_dark_table_comes_out_straight_with_no_table_left(double degrees)
    {
        var table = new MagickColor("#3A3530");
        using var photo = new MagickImage(table, 1700, 2200);
        using (var page = Page(shadow: false))
            photo.Composite(page, Gravity.Center);
        photo.BackgroundColor = table;
        photo.Rotate(degrees);
        photo.ResetPage();
        photo.Crop(new MagickGeometry(1700, 2200), Gravity.Center);
        photo.ResetPage();

        using var cleaned = Cleaned(photo, CleanScanMode.Grey);

        Assert.InRange(Tilt(cleaned), -0.5, 0.5);
        Assert.InRange((int)cleaned.Width, 1220, 1290);
        Assert.InRange((int)cleaned.Height, 1730, 1810);
        // A strip along each edge, not only the corners: wedges of table would show as dark slivers there.
        var (w, h) = ((int)cleaned.Width, (int)cleaned.Height);
        foreach (var (x, y, sw, sh) in new[] { (3, 3, w - 6, 6), (3, h - 9, w - 6, 6), (3, 3, 6, h - 6), (w - 9, 3, 6, h - 6) })
        {
            using var strip = cleaned.CloneArea(new MagickGeometry(x, y, (uint)sw, (uint)sh));
            var darkest = strip.GetPixels().ToByteArray(PixelMapping.RGB)!.Chunk(3).Select(p => p.Average(b => (double)b))
                .Chunk(Math.Max(sw, sh) / 20).Select(part => part.Average()).Min();
            Assert.True(darkest > 220, $"{degrees}°: the edge strip at {x},{y} has a part at {darkest:0}");
        }
    }

    /// <summary>
    /// The page photographed at an angle on a dark, grainy table (#1603): <paramref name="corners"/> in pixels of the
    /// 1700 × 2200 photo, clockwise from the top left.
    /// </summary>
    private static MagickImage AtAnAngle(params double[] corners)
    {
        var photo = new MagickImage(new MagickColor("#4A3A2C"), 1700, 2200);
        photo.AddNoise(NoiseType.Gaussian, 0.6);
        using var page = Page(shadow: false);
        page.Alpha(AlphaAction.Set);
        page.BackgroundColor = MagickColors.Transparent;
        page.VirtualPixelMethod = VirtualPixelMethod.Transparent;
        page.Distort(new DistortSettings(DistortMethod.Perspective) { Viewport = new MagickGeometry(0, 0, 1700, 2200) },
            [0, 0, corners[0], corners[1], 1240, 0, corners[2], corners[3], 1240, 1754, corners[4], corners[5], 0, 1754, corners[6], corners[7]]);
        page.ResetPage();
        photo.Composite(page, CompositeOperator.Over);
        return photo;
    }

    [Theory]
    [InlineData(420, 300, 1290, 260, 1530, 1950, 180, 1900)] // from below: the top is farther away
    [InlineData(250, 420, 1350, 200, 1480, 1800, 330, 2020)] // turned and from the side
    public void A_page_photographed_at_an_angle_becomes_a_rectangle(double x1, double y1, double x2, double y2, double x3, double y3, double x4, double y4)
    {
        double[] corners = [x1, y1, x2, y2, x3, y3, x4, y4];
        using var photo = AtAnAngle(corners);

        var found = PageCorners.Find(photo);

        Assert.NotNull(found);
        for (var i = 0; i < 4; i++)
        {
            Assert.InRange(found[i].X, corners[i * 2] / 1700 - 0.02, corners[i * 2] / 1700 + 0.02);
            Assert.InRange(found[i].Y, corners[i * 2 + 1] / 2200 - 0.02, corners[i * 2 + 1] / 2200 + 0.02);
        }

        using var cleaned = Cleaned(photo, CleanScanMode.Grey);
        Assert.InRange(Tilt(cleaned), -0.5, 0.5);
        // The text's left and right margins are the same at the top and at the bottom, and no table is left on any side.
        var (w, h) = ((int)cleaned.Width, (int)cleaned.Height);
        foreach (var (x, y, sw, sh) in new[] { (0, 0, w, 6), (0, h - 6, w, 6), (0, 0, 6, h), (w - 6, 0, 6, h) })
        {
            using var strip = cleaned.CloneArea(new MagickGeometry(x, y, (uint)sw, (uint)sh));
            var darkest = strip.GetPixels().ToByteArray(PixelMapping.RGB)!.Chunk(3).Select(p => p.Average(b => (double)b))
                .Chunk(Math.Max(sw, sh) / 20).Select(part => part.Average()).Min();
            Assert.True(darkest > 220, $"the edge strip at {x},{y} has a part at {darkest:0}");
        }
        var pixels = cleaned.GetPixels().ToByteArray(PixelMapping.RGB)!;
        double FirstInk(double from, double to) => Enumerable.Range(20, w / 2)
            .First(x => Enumerable.Range((int)(h * from), (int)(h * (to - from))).Any(y => pixels[(y * w + x) * 3] < 100)) / (double)w;
        Assert.InRange(FirstInk(0.35, 0.4) - FirstInk(0.55, 0.62), -0.015, 0.015);
    }

    [Fact]
    public void A_photo_without_one_clear_page_gives_no_corners()
    {
        using var filling = Page(); // all paper, a shadow across it
        Assert.Null(PageCorners.Find(filling));

        using var white = new MagickImage(new MagickColor("#E4E1DA"), 1700, 2200); // white paper on a white table
        using (var page = Page(shadow: false))
            white.Composite(page, Gravity.Center);
        Assert.Null(PageCorners.Find(white));

        double[] corners = [420, 300, 1290, 260, 1530, 1950, 180, 1900];
        using var shadowed = AtAnAngle(corners); // a hard shadow over the lower half of the page
        using (var shade = new MagickImage(new MagickColor("#5A5A5A"), 1700, 1100))
            shadowed.Composite(shade, 0, 1100, CompositeOperator.Multiply);
        Assert.Null(PageCorners.Find(shadowed));

        using var second = new MagickImage(new MagickColor("#4A3A2C"), 2600, 2200); // a window, brighter and larger
        using (var page = AtAnAngle(corners))
            second.Composite(page, 0, 0);
        new Drawables().FillColor(MagickColors.White).Rectangle(1700, 100, 2500, 2100).Draw(second);
        Assert.Null(PageCorners.Find(second));

        using var cut = AtAnAngle(-150, 300, 1290, 260, 1530, 1950, -200, 1900); // past the photo's edge
        Assert.Null(PageCorners.Find(cut));

        using var plate = new MagickImage(new MagickColor("#4A3A2C"), 1700, 2200); // bright, but not a page's shape
        new Drawables().FillColor(MagickColors.White).Circle(850, 1100, 850, 400).Draw(plate);
        Assert.Null(PageCorners.Find(plate));
    }

    [Fact]
    public void A_white_panel_on_a_printed_page_that_fills_the_photo_is_not_the_page()
    {
        using var flyer = new MagickImage(new MagickColor("#1E468C"), 1700, 2200);
        var draw = new Drawables().FillColor(MagickColors.White).Rectangle(200, 250, 1500, 1950);
        Assert.NotNull(PageCorners.Find(Drawn())); // without print around it, it could be a page on a blue table
        for (var x = 200; x < 1500; x += 40)
            draw.Rectangle(x, 100, x + 22, 160).Rectangle(x, 2050, x + 22, 2110); // the words of its header and footer
        Assert.Null(PageCorners.Find(Drawn()));

        MagickImage Drawn()
        {
            draw.Draw(flyer);
            return flyer;
        }
    }

    [Fact]
    public void A_form_with_a_frame_around_its_text_is_found_whole()
    {
        double[] corners = [420, 300, 1290, 260, 1530, 1950, 180, 1900];
        using var photo = AtAnAngle(corners);
        new Drawables().FillColor(MagickColors.Transparent).StrokeColor(MagickColors.Black).StrokeWidth(8)
            .Polygon(new PointD(480, 380), new PointD(1240, 345), new PointD(1440, 1860), new PointD(270, 1820)).Draw(photo);

        var found = PageCorners.Find(photo);

        Assert.NotNull(found);
        Assert.InRange(found[0].X, 420 / 1700.0 - 0.02, 420 / 1700.0 + 0.02);
        Assert.InRange(found[2].Y, 1950 / 2200.0 - 0.02, 1950 / 2200.0 + 0.02);
    }

    private sealed class SinglePath(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }
}
