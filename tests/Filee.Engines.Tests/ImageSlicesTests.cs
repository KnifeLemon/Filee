// Deterministic mechanics of "Web page slices" (#1701): tile geometry, exact ratios, padding, overlap, limits and
// the route through HTML / MHTML / tall pictures. Real public-page verification is separate from these fixtures.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;
using Xunit;

namespace Filee.Engines.Tests;

public sealed class ImageSlicesTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Theory]
    [InlineData("2.35:1", 600, 255, 12)]
    [InlineData("16:9", 600, 338, 9)]
    [InlineData("9:16", 600, 1067, 3)]
    [InlineData("4:3", 600, 450, 7)]
    [InlineData("3:4", 600, 800, 4)]
    [InlineData("1:1", 600, 600, 5)]
    public void Plan_covers_a_tall_page_with_exact_ratio_tiles(string ratio, int width, int tileHeight, int tiles)
    {
        var geometry = ImageSlicer.Plan(600, 3000, new ImageSlicesOptions { Ratio = ratio });
        Assert.Equal(width, geometry.Width);
        Assert.Equal(tileHeight, geometry.TileHeight);
        Assert.Equal(tiles, geometry.Count);
        Assert.Equal(0, geometry.Tops[0]);
        Assert.Equal((tiles - 1) * geometry.Step, geometry.Tops[^1]);
        Assert.True(geometry.Tops[^1] < 3000);
        Assert.True(geometry.Tops[^1] + geometry.TileHeight >= 3000);
        Assert.Equal(tileHeight / (double)width, geometry.TileHeight / (double)geometry.Width, 0.01);
    }

    [Fact]
    public void Plan_pads_a_short_picture_with_one_tile_of_the_exact_ratio()
    {
        var geometry = ImageSlicer.Plan(600, 200, new ImageSlicesOptions { Ratio = "16:9" });
        Assert.Equal(1, geometry.Count);
        Assert.Equal(600, geometry.Width);
        Assert.Equal(338, geometry.TileHeight);
        Assert.Equal([0], geometry.Tops);
    }

    [Fact]
    public void Plan_applies_overlap_and_scale()
    {
        var plain = ImageSlicer.Plan(600, 3000, new ImageSlicesOptions { Ratio = "16:9" });
        var overlapped = ImageSlicer.Plan(600, 3000, new ImageSlicesOptions { Ratio = "16:9", OverlapPercent = 20 });
        Assert.Equal(plain.TileHeight, overlapped.TileHeight);
        Assert.Equal((int)Math.Round(overlapped.TileHeight * 0.2), overlapped.TileHeight - overlapped.Step);
        Assert.True(overlapped.Count > plain.Count);
        // Overlap keeps every source row visible in at least one tile.
        Assert.True(overlapped.Tops[^1] < 3000);

        var scaled = ImageSlicer.Plan(600, 3000, new ImageSlicesOptions { Ratio = "16:9", ScalePercent = 50 });
        Assert.Equal(300, scaled.Width);
        Assert.Equal(169, scaled.TileHeight);
        Assert.Equal(3000 / 2, scaled.Height);
    }

    [Fact]
    public void Plan_refuses_invalid_ratio_empty_picture_and_too_many_tiles()
    {
        Assert.Equal("error.slices_invalid_ratio", Assert.Throws<ConversionRefusedException>(
            () => ImageSlicer.Plan(600, 900, new ImageSlicesOptions { Ratio = "many" })).ErrorKey);
        Assert.Equal("error.slices_empty_picture", Assert.Throws<ConversionRefusedException>(
            () => ImageSlicer.Plan(0, 900, new ImageSlicesOptions())).ErrorKey);
        var refused = Assert.Throws<ConversionRefusedException>(
            () => ImageSlicer.Plan(600, 100_000, new ImageSlicesOptions { Ratio = "2.35:1", MaxTiles = 40 }));
        Assert.Equal("error.too_many_slices", refused.ErrorKey);
    }

    [Fact]
    public void Plan_caps_a_huge_page_to_keep_memory_bounded()
    {
        var geometry = ImageSlicer.Plan(20_000, 100_000, new ImageSlicesOptions { Ratio = "2.35:1" });
        Assert.InRange((long)geometry.Width * geometry.Height, 1, ImageSlicer.MaxSourcePixels);
        Assert.InRange(geometry.Count, 1, ImageSlicesOptions.DefaultMaxTiles);
        Assert.InRange(geometry.TileHeight, 1, ImageSlicer.MaxTileSide);
    }

    [Fact]
    public async Task Slicing_a_tall_png_writes_exact_ratio_tiles_and_pads_the_last_one()
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "page.png");
        // 600 x 2500 with a unique colour band every 100 rows, so coverage and order can be checked by pixels.
        using (var image = new MagickImage(MagickColors.White, 600, 2500))
        {
            for (var band = 0; band < 25; band++)
            {
                var colour = new MagickColor((byte)(band * 10), (byte)(255 - band * 10), 128);
                using var strip = new MagickImage(colour, 600, 100);
                image.Composite(strip, 0, band * 100, CompositeOperator.Copy);
            }
            image.Write(source, MagickFormat.Png);
        }

        var preset = new Preset
        {
            Id = "slice-16-9",
            Name = "Slice 16:9",
            TargetFormat = "png",
            Image = { Slices = new ImageSlicesOptions { Ratio = "16:9", Background = "#123456" } },
            Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}_slices" },
        };
        var job = await fx.ConvertAsync([source], preset);
        Assert.Equal(JobState.Completed, job.State);
        var tiles = job.Outputs.OrderBy(p => p, StringComparer.Ordinal).ToList();
        var geometry = ImageSlicer.Plan(600, 2500, preset.Image.Slices!);
        Assert.Equal(geometry.Count, tiles.Count);
        Assert.All(tiles, path => Assert.StartsWith(Path.Combine(folder, "page_slices"), path));

        var expectedBg = new MagickColor("#123456");
        for (var i = 0; i < tiles.Count; i++)
        {
            using var tile = new MagickImage(tiles[i]);
            Assert.Equal((uint)geometry.Width, tile.Width);
            Assert.Equal((uint)geometry.TileHeight, tile.Height);
            var top = geometry.Tops[i];
            var visible = Math.Min(geometry.TileHeight, geometry.Height - top);
            // First pixel of the tile comes from the source row at its top edge.
            var expectedRow = new MagickColor((byte)(top / 100 * 10), (byte)(255 - top / 100 * 10), 128);
            AssertPixel(tile, 5, 0, expectedRow);
            if (visible < geometry.TileHeight)
                AssertPixel(tile, 5, (int)visible + 10, expectedBg);
        }
        Assert.Empty(Directory.GetFiles(Path.Combine(folder, "page_slices"), "*.tmp"));

        // Ordinary PNG conversion stays one file and never slices.
        var plain = await fx.ConvertAsync([source], new Preset { TargetFormat = "png" });
        Assert.Equal(JobState.Completed, plain.State);
        using var still = new MagickImage(Assert.Single(plain.Outputs));
        Assert.Equal(600u, still.Width);
        Assert.Equal(2500u, still.Height);
    }

    [Fact]
    public async Task Html_and_mhtml_pages_take_the_render_then_slice_route()
    {
        var folder = fx.NewFolder();
        var html = Path.Combine(folder, "article.html");
        File.WriteAllText(html, "<html><head><meta charset=\"utf-8\"><title>Long article</title></head><body><p>Article</p></body></html>");
        var mhtml = Path.Combine(folder, "saved.mhtml");
        File.WriteAllText(mhtml, "From: <Saved>\r\nMIME-Version: 1.0\r\nContent-Type: multipart/related; boundary=\"----filee\"\r\n\r\n" +
            "------filee\r\nContent-Type: text/html; charset=\"utf-8\"\r\n\r\n<html><body><h1>Saved page</h1></body></html>\r\n------filee--\r\n");
        // Real public HTML / MHTML rendering is checked separately; this test keeps the route deterministic without
        // depending on rhwp's speed on a loaded machine.
        var catalog = new ConverterCatalog([new PageRenderer(), new MagickImageConverter()]);
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "slice-16-9");
        foreach (var source in new[] { html, mhtml })
        {
            var job = await fx.ConvertAsync([source], preset, catalog);
            Assert.Equal(JobState.Completed, job.State);
            var tiles = job.Outputs.OrderBy(p => p, StringComparer.Ordinal).ToList();
            Assert.True(tiles.Count > 1, "A long article should become several tiles");
            Assert.All(tiles, path =>
            {
                using var tile = new MagickImage(path);
                Assert.Equal(1240u, tile.Width);
                Assert.Equal(698u, tile.Height);
                Assert.Equal(16d / 9, tile.Width / (double)tile.Height, 0.02);
            });
        }
    }

    /// <summary>Stands in for Filee's built-in page → PNG render, producing a tall PNG of a known size.</summary>
    private sealed class PageRenderer : IConverter
    {
        public string Id => "page-renderer";
        public string DisplayName => "Page renderer";
        public int MaxParallelism => 1;
        public IReadOnlyList<ConversionEdge> Edges { get; } = [new("html", "png"), new("mhtml", "png")];
        public EngineStatus GetStatus() => EngineStatus.Available();

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var path = step.Output.Allocate("png") ?? throw new InvalidOperationException("No output path.");
            using var image = new MagickImage(MagickColors.White, 1240, 1753);
            using var band = new MagickImage(MagickColors.Teal, 1240, 400);
            image.Composite(band, 0, 40, CompositeOperator.Copy);
            image.Write(path, MagickFormat.Png);
            return Task.FromResult<IReadOnlyList<string>>([path]);
        }
    }

    [Fact]
    public async Task Cancellation_stops_slicing_and_leaves_no_partial_tiles()
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "tall.png");
        using (var image = new MagickImage(MagickColors.SkyBlue, 300, 8000))
            image.Write(source, MagickFormat.Png);
        var preset = new Preset
        {
            Id = "slice-1-1",
            TargetFormat = "png",
            Image = { Slices = new ImageSlicesOptions { Ratio = "1:1" } },
            Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}_slices" },
        };
        var job = await fx.ConvertAsync([source], preset, onJob: j => j.Cancel());
        Assert.NotEqual(JobState.Completed, job.State);
        var outDir = Path.Combine(folder, "tall_slices");
        Assert.False(Directory.Exists(outDir) && Directory.GetFiles(outDir).Length > 0);
    }

    private static void AssertPixel(MagickImage image, int x, int y, MagickColor expected)
    {
        using var pixels = image.GetPixels();
        var actual = pixels.GetPixel(x, y).ToColor()!;
        Assert.Equal(expected.R, actual.R);
        Assert.Equal(expected.G, actual.G);
        Assert.Equal(expected.B, actual.B);
    }
}
