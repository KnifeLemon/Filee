// A TIFF's smaller copies (a map's overviews, a scanner's preview) and masks aren't pages: every reader of a TIFF leaves
// them out, and the readers of one picture open the page, not a preview stored before it.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using Filee.Engines.Ocr;
using ImageMagick;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public sealed class TiffPagesTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly (int, int, uint)[] PreviewFirst = [(100, 75, 1), (400, 300, 0)];

    private string Tiff(IReadOnlyList<(int, int, uint)> pictures, bool bigEndian = false, bool big = false)
    {
        var path = Path.Combine(fx.NewFolder(), "map.tif");
        File.WriteAllBytes(path, GraphicsBuilders.Tiff(pictures, bigEndian, big));
        return path;
    }

    private static string Sizes(IEnumerable<IMagickImage<byte>> images) => string.Join(" ", images.Select(i => $"{i.Width}x{i.Height}"));

    /// <summary>The pictures of a file (width × height : tag 254) and those that are its pages.</summary>
    public static TheoryData<string, string> Files => new()
    {
        { "400x300:0 200x150:1 100x75:1", "400x300" }, // a map with overviews
        { "100x75:1 400x300:0", "400x300" }, // a preview before the page
        { "400x300:0 400x300:4 200x150:1 200x150:5", "400x300" }, // a mask, and a copy of each
        { "400x300:2 100x75:3 300x400:2 75x100:3", "400x300 300x400" }, // two pages, each with a preview
        { "400x300:0 300x400:0", "400x300 300x400" },
        { "400x300:1 100x75:1", "400x300 100x75" }, // no page at all: nothing is left out
    };

    [Theory]
    [MemberData(nameof(Files))]
    public void Only_the_pages_of_a_tiff_are_read(string pictures, string pages)
    {
        var all = pictures.Split(' ').Select(p => p.Split('x', ':')).Select(p => (int.Parse(p[0]), int.Parse(p[1]), uint.Parse(p[2]))).ToList();
        foreach (var (bigEndian, big) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            using var images = ImageReader.Read(Tiff(all, bigEndian, big), "tiff", new Preset { TargetFormat = "png" }, TestContext.Current.CancellationToken);
            Assert.Equal(pages, Sizes(images));
        }
    }

    [Fact]
    public void A_tiff_whose_pictures_run_in_a_circle_keeps_them_all()
    {
        var bytes = GraphicsBuilders.Tiff([(400, 300, 0), (100, 75, 1)]);
        bytes.AsSpan(4, 4).CopyTo(bytes.AsSpan(bytes.Length - 4)); // the last directory points to the first
        var path = Path.Combine(fx.NewFolder(), "circle.tif");
        File.WriteAllBytes(path, bytes);

        Assert.Equal([0, 1], TiffPages.Of(path, 2));
        Assert.Null(TiffPages.First(path).FrameIndex);
    }

    [Fact]
    public async Task A_map_with_overviews_becomes_one_picture_and_one_pdf_page()
    {
        var map = Tiff([(400, 300, 0), (200, 150, 1), (100, 75, 1)]);

        var png = await fx.ConvertAsync([map], new Preset { TargetFormat = "png" });
        var pdf = await fx.ConvertAsync([map], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.Completed, png.State);
        using var picture = new MagickImage(Assert.Single(png.Outputs));
        Assert.Equal((400u, 300u), (picture.Width, picture.Height));
        Assert.Equal(JobState.Completed, pdf.State);
        using var document = PdfReader.Open(Assert.Single(pdf.Outputs), PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
    }

    [Fact]
    public async Task A_multi_page_tiff_gets_the_pages_only()
    {
        var job = await fx.ConvertAsync([Tiff(PreviewFirst), Tiff([(300, 400, 0), (300, 400, 4)])],
            new Preset { TargetFormat = "tiff", Image = { MultiPageTiff = true } });

        Assert.Equal(JobState.Completed, job.State);
        using var result = new MagickImageCollection(Assert.Single(job.Outputs));
        Assert.Equal("400x300 300x400", Sizes(result));
    }

    [Fact]
    public void Text_recognition_gets_the_pages_only()
    {
        var path = Tiff([(100, 75, 1), (400, 300, 2), (300, 400, 2)]);
        var folder = fx.NewFolder();

        Assert.Equal([400u, 300u], VisionConverter.Pictures(path, "tiff", folder).Select(p => p.Width));

        var copy = Path.Combine(folder, "picture.tif");
        TesseractConverter.CopyPages(path, copy);
        using var pages = new MagickImageCollection(copy);
        Assert.Equal("400x300 300x400", Sizes(pages));

        // Without copies or masks, Tesseract reads the file as it is.
        var plain = EngineFixture.MakeMultiPageTiff(fx.NewFolder(), 2);
        TesseractConverter.CopyPages(plain, Path.Combine(folder, "plain.tif"));
        Assert.Equal(File.ReadAllBytes(plain), File.ReadAllBytes(Path.Combine(folder, "plain.tif")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pixelate_and_blur_look_for_text_on_the_page(bool previewFirst)
    {
        var path = Tiff(previewFirst ? PreviewFirst : [.. PreviewFirst.Reverse()]);

        using var upright = OrientedPicture.Of(path);

        Assert.Equal((400, 300), (upright.Width, upright.Height));
        using var pictures = new MagickImageCollection(upright.Path); // Tesseract would add the words of every picture
        Assert.Equal("400x300", Sizes(pictures));
    }

    [Fact]
    public void Readers_of_one_picture_skip_a_preview_before_the_page()
    {
        var path = Tiff(PreviewFirst);

        using var tile = CompressionEstimator.ReadTile(path, new ImageOptions(), out _);
        Assert.Equal((400u, 300u), (tile.Width, tile.Height));

        var converter = new MagickImageConverter();
        var page = converter.EstimateBytes(Tiff([(400, 300, 0)]), "tiff", "png");
        Assert.True(page > 0);
        Assert.Equal(page, converter.EstimateBytes(path, "tiff", "png"));
    }
}
