// Microsoft Paint layered projects (.paint, #2191): Filee reads the HEIF/MIAF container itself and flattens its
// layers as Paint shows them, for PNG, JPG, WebP, PDF and the other picture targets; it also writes a one-layer
// .paint from any picture. The test files are built in code by PaintBuilder.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public class PaintProjectTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Width = 4, Height = 3;

    private static string Errors(ConversionJob job) =>
        string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}"));

    private string Save(byte[] bytes, string name = "drawing.paint")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Pixels(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var bytes = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                var at = (y * width + x) * 4;
                bytes[at] = r;
                bytes[at + 1] = g;
                bytes[at + 2] = b;
                bytes[at + 3] = a;
            }
        }
        return bytes;
    }

    private byte[] TwoLayers(PaintTestOptions? options = null) =>
        PaintBuilder.Build(Width, Height,
        [
            new PaintTestLayer(2, 2, 0, 0, Pixels(2, 2, (x, y) =>
                (x, y) == (0, 0) ? ((byte)255, (byte)0, (byte)0, (byte)128)
                : (x, y) == (1, 1) ? ((byte)0, (byte)255, (byte)0, (byte)255)
                : ((byte)0, (byte)0, (byte)0, (byte)0))),
            new PaintTestLayer(1, 1, 3, 2, [(byte)0, (byte)0, (byte)255, (byte)255]),
        ], options ?? new PaintTestOptions { Fill = (10, 20, 30, 255) });

    private static void AssertRgba(IMagickImage<byte> image, int x, int y, int r, int g, int b, int a, int tolerance = 0)
    {
        using var pixels = image.GetPixels();
        var colour = pixels.GetPixel(x, y)!.ToColor()!;
        Assert.InRange(colour.R, r - tolerance, r + tolerance);
        Assert.InRange(colour.G, g - tolerance, g + tolerance);
        Assert.InRange(colour.B, b - tolerance, b + tolerance);
        Assert.InRange(colour.A, a - tolerance, a + tolerance);
    }

    [Fact]
    public void Read_flat_synthetic_project()
    {
        var path = Save(TwoLayers(), "direct.paint");
        using var image = PaintProject.ReadFlattened(path, TestContext.Current.CancellationToken);
        Assert.Equal((4u, 3u), (image.Width, image.Height));
    }

    [Fact]
    public async Task A_paint_project_converts_to_png_as_paint_shows_it()
    {
        var path = Save(TwoLayers());
        Assert.Equal("paint", FormatRegistry.Detect(path)!.Id);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, Errors(job));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("drawing.png", Path.GetFileName(output));
        using var png = new MagickImage(output);
        Assert.Equal((4u, 3u), (png.Width, png.Height));
        // A half-transparent red layer over the (10,20,30) canvas fill.
        AssertRgba(png, 0, 0, 133, 10, 15, 255);
        // Transparent and opaque pixels of the first layer over the canvas fill.
        AssertRgba(png, 0, 1, 10, 20, 30, 255);
        AssertRgba(png, 1, 0, 10, 20, 30, 255);
        AssertRgba(png, 1, 1, 0, 255, 0, 255);
        // The second layer sits at its own offset.
        AssertRgba(png, 3, 2, 0, 0, 255, 255);
        AssertRgba(png, 2, 2, 10, 20, 30, 255);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("webp")]
    [InlineData("pdf")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("tiff")]
    [InlineData("psd")]
    public async Task A_paint_project_reaches_the_picture_targets(string target)
    {
        var job = await fx.ConvertAsync([Save(TwoLayers())], new Preset { TargetFormat = target });

        Assert.True(job.State == JobState.Completed, Errors(job));
        var output = Assert.Single(job.Outputs);
        Assert.EndsWith("." + target, output);
        Assert.True(new FileInfo(output).Length > 0);
    }

    [Theory]
    [InlineData("RGBA", 8, false, true)]
    [InlineData("ABGR", 8, false, true)]
    [InlineData("BGRA", 16, false, true)]
    [InlineData("RGBA", 16, true, true)]
    [InlineData("BGRA", 8, false, false)]
    public async Task Channel_orders_bit_depths_and_uncompressed_layers_are_read(string order, int bits,
        bool littleEndian, bool compressed)
    {
        var options = new PaintTestOptions
        {
            Order = order,
            BitDepth = bits,
            LittleEndian = littleEndian,
            Compress = compressed,
            OmitCmpC = !compressed,
            Fill = (0, 0, 0, 0),
        };
        var bytes = PaintBuilder.Build(2, 1,
        [
            new PaintTestLayer(2, 1, 0, 0,
            [
                255, 0, 0, 255, // red
                30, 200, 90, 140, // translucent green-blue
            ]),
        ], options);

        var job = await fx.ConvertAsync([Save(bytes)], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, Errors(job));
        using var png = new MagickImage(Assert.Single(job.Outputs));
        AssertRgba(png, 0, 0, 255, 0, 0, 255);
        AssertRgba(png, 1, 0, 30, 200, 90, 140);
    }

    [Fact]
    public async Task A_layer_without_an_alpha_channel_is_opaque()
    {
        var bytes = PaintBuilder.Build(1, 1,
            [new PaintTestLayer(1, 1, 0, 0, [10, 20, 30, 0])],
            new PaintTestOptions { Order = "RGB", Fill = (0, 0, 0, 0) });

        var job = await fx.ConvertAsync([Save(bytes)], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, Errors(job));
        using var png = new MagickImage(Assert.Single(job.Outputs));
        AssertRgba(png, 0, 0, 10, 20, 30, 255);
    }

    [Fact]
    public async Task Smaller_layers_are_placed_at_their_offsets_and_clipped_to_the_canvas()
    {
        var bytes = PaintBuilder.Build(5, 4,
        [
            new PaintTestLayer(3, 3, -1, 1, Pixels(3, 3, (_, _) => ((byte)220, (byte)30, (byte)40, (byte)200))),
            new PaintTestLayer(2, 2, 4, 3, Pixels(2, 2, (_, _) => ((byte)0, (byte)0, (byte)255, (byte)255))),
        ], new PaintTestOptions { Fill = (0, 0, 0, 0) });

        var job = await fx.ConvertAsync([Save(bytes)], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, Errors(job));
        using var png = new MagickImage(Assert.Single(job.Outputs));
        Assert.Equal((5u, 4u), (png.Width, png.Height));
        // The layer spans canvas x 0..1, y 1..3.
        AssertRgba(png, 0, 1, 220, 30, 40, 200);
        AssertRgba(png, 1, 3, 220, 30, 40, 200);
        // Outside the clipped layer and where the off-canvas layer doesn't reach: the transparent fill.
        AssertRgba(png, 0, 0, 0, 0, 0, 0);
        AssertRgba(png, 2, 1, 0, 0, 0, 0);
        AssertRgba(png, 4, 2, 0, 0, 0, 0);
        AssertRgba(png, 3, 3, 0, 0, 0, 0);
    }

    [Fact]
    public async Task Wide_overlay_offsets_and_negative_offsets_are_read()
    {
        var bytes = PaintBuilder.Build(2, 2,
        [
            new PaintTestLayer(2, 2, -1, -1, Pixels(2, 2, (_, _) => ((byte)10, (byte)200, (byte)30, (byte)255))),
            new PaintTestLayer(1, 1, 70_000, 70_000, [(byte)0, (byte)0, (byte)255, (byte)255]),
        ], new PaintTestOptions { Wide = true, Fill = (255, 255, 255, 255) });

        var job = await fx.ConvertAsync([Save(bytes)], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, Errors(job));
        using var png = new MagickImage(Assert.Single(job.Outputs));
        AssertRgba(png, 0, 0, 10, 200, 30, 255);
        AssertRgba(png, 1, 0, 255, 255, 255, 255);
        AssertRgba(png, 0, 1, 255, 255, 255, 255);
        AssertRgba(png, 1, 1, 255, 255, 255, 255);
    }

    [Fact]
    public async Task Exif_items_and_extra_newer_Paint_boxes_are_tolerated()
    {
        var withExif = PaintBuilder.Build(Width, Height, [new PaintTestLayer(Width, Height, 0, 0,
            Pixels(Width, Height, (_, _) => ((byte)1, (byte)2, (byte)3, (byte)255)))], new PaintTestOptions { IncludeExif = true });
        var withoutExif = PaintBuilder.Build(Width, Height, [new PaintTestLayer(Width, Height, 0, 0,
            Pixels(Width, Height, (_, _) => ((byte)1, (byte)2, (byte)3, (byte)255)))], new PaintTestOptions { IncludeExif = false });

        foreach (var path in new[] { Save(withExif), Save(withoutExif) })
        {
            var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });
            Assert.True(job.State == JobState.Completed, Errors(job));
            using var png = new MagickImage(Assert.Single(job.Outputs));
            AssertRgba(png, 0, 0, 1, 2, 3, 255);
        }
    }

    [Fact]
    public async Task An_empty_project_gives_its_canvas_fill()
    {
        var bytes = PaintBuilder.Build(3, 2, [], new PaintTestOptions { Fill = (12, 34, 56, 255) });

        var job = await fx.ConvertAsync([Save(bytes)], new Preset { TargetFormat = "png" });

        Assert.True(job.State == JobState.Completed, Errors(job));
        using var png = new MagickImage(Assert.Single(job.Outputs));
        Assert.Equal((3u, 2u), (png.Width, png.Height));
        AssertRgba(png, 1, 1, 12, 34, 56, 255);
    }

    [Fact]
    public async Task A_paint_project_converts_to_other_pipeline_outputs()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "drawing.paint");
        File.WriteAllBytes(path, TwoLayers());
        var second = Path.Combine(dir, "second.png");
        using (var image = new MagickImage(MagickColors.Teal, 4, 3))
            image.Write(second, MagickFormat.Png);
        var preset = new Preset
        {
            TargetFormat = "png",
            Image = { JoinIntoOne = true, JoinDirection = ImageJoinDirection.Vertical },
        };

        var merged = await fx.ConvertAsync([path, second], preset);

        Assert.True(merged.State == JobState.Completed, Errors(merged));
        using var png = new MagickImage(Assert.Single(merged.Outputs));
        Assert.Equal((4u, 6u), (png.Width, png.Height));
        AssertRgba(png, 3, 2, 0, 0, 255, 255);
        AssertRgba(png, 0, 4, 0, 128, 128, 255);
    }

    [Fact]
    public async Task A_png_becomes_a_paint_project_that_reads_back()
    {
        var dir = fx.NewFolder();
        var source = Path.Combine(dir, "photo.png");
        using (var image = new MagickImage(MagickColors.Transparent, 8, 5))
        {
            image.Draw(new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Red).Rectangle(0, 0, 3, 4));
            using var pixels = image.GetPixels();
            pixels.SetPixel(5, 2, [10, 200, 30, 128]);
            image.Write(source, MagickFormat.Png);
        }

        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = "paint" });

        Assert.True(job.State == JobState.Completed, Errors(job));
        var paint = Assert.Single(job.Outputs);
        Assert.Equal("photo.paint", Path.GetFileName(paint));
        Assert.Equal("paint", FormatRegistry.Detect(paint)!.Id);
        var header = File.ReadAllBytes(paint);
        Assert.True(header.AsSpan().IndexOf("ftyp"u8) > 0);
        Assert.True(header.AsSpan().IndexOf("mif1"u8) > 0);
        Assert.True(header.AsSpan().IndexOf("unci"u8) > 0);
        Assert.True(header.AsSpan().IndexOf("iovl"u8) > 0);
        Assert.True(header.AsSpan().IndexOf("defl"u8) > 0);
        var back = await fx.ConvertAsync([paint], new Preset { TargetFormat = "png", Output = { FileNamePattern = "{name}_back" } });
        Assert.True(back.State == JobState.Completed, Errors(back));
        using var png = new MagickImage(Assert.Single(back.Outputs));
        Assert.Equal((8u, 5u), (png.Width, png.Height));
        AssertRgba(png, 1, 1, 255, 0, 0, 255);
        AssertRgba(png, 5, 2, 10, 200, 30, 128);
        using (var pixels = png.GetPixels())
            Assert.Equal(0, pixels.GetPixel(7, 4)!.ToColor()!.A);
    }

    [Theory]
    [InlineData("not a Microsoft Paint project")]
    public async Task A_file_that_is_not_a_paint_project_says_so(string text)
    {
        var path = Path.Combine(fx.NewFolder(), "fake.paint");
        File.WriteAllText(path, text);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });
        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains("Microsoft Paint", file.ErrorDetail);
    }

    public static TheoryData<string, PaintTestOptions> BadOptions =>
    [
        ("encrypted", new PaintTestOptions { Protected = true }),
        ("algorithm", new PaintTestOptions { Algorithm = "zlib" }),
        ("unit", new PaintTestOptions { UnitType = 1 }),
        ("planar", new PaintTestOptions { Interleave = 0 }),
        ("sampling", new PaintTestOptions { Sampling = 1 }),
        ("deflate", new PaintTestOptions { CorruptDeflate = true }),
        ("dimg", new PaintTestOptions { NoDimg = true }),
        ("pixi", new PaintTestOptions { OmitPixi = true }),
        ("overlay", new PaintTestOptions { OverlayVersion = 1 }),
        ("flags", new PaintTestOptions { OverlayFlags = 0x80 }),
    ];

    [Theory]
    [MemberData(nameof(BadOptions))]
    public async Task Malformed_or_unsupported_paint_projects_fail_with_a_reason(string kind, PaintTestOptions options)
    {
        var path = Save(TwoLayers(options), kind + ".paint");
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });
        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains("Microsoft Paint", file.ErrorDetail);
    }

    [Fact]
    public async Task A_truncated_paint_project_fails()
    {
        var bytes = TwoLayers();
        var path = Save(bytes[..(bytes.Length / 2)]);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });
        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains("Microsoft Paint", file.ErrorDetail);
    }

    [Fact]
    public async Task A_paint_project_whose_canvas_is_too_large_is_refused()
    {
        var bytes = PaintBuilder.Build(65_535, 65_535, []);
        var path = Save(bytes);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });
        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains("too large", file.ErrorDetail);
    }

    [Fact]
    public async Task A_heic_picture_named_paint_is_not_taken_for_a_paint_project()
    {
        var bytes = PaintBuilder.Build(Width, Height, [new PaintTestLayer(Width, Height, 0, 0,
            Pixels(Width, Height, (_, _) => ((byte)1, (byte)2, (byte)3, (byte)255)))],
            new PaintTestOptions { PrimaryItemType = "hvc1" });
        var path = Save(bytes, "picture.paint");
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });
        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains("HEIF", file.ErrorDetail);
    }
}
