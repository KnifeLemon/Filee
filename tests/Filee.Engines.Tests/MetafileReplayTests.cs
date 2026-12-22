// EMF → WMF and WMF → EMF (Metafiles/MetafileReplay): metafiles written record by record in code are replayed into the
// other format and drawn by Filee's own renderer beside the original; text stays text in the font the file names, masks
// become pictures with alpha, raster operations come out as they look, and hostile files are refused or done quickly.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Drawings;
using Filee.Engines.Metafiles;
using SkiaSharp;

namespace Filee.Engines.Tests;

public sealed class MetafileReplayTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const uint Red = 0x0000FF, Green = 0x00FF00, Blue = 0xFF0000, White = 0xFFFFFF, Yellow = 0x00FFFF; // COLORREF: 0x00BBGGRR

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] Wmf(byte[] data, MetafileLimits? limits = null) => MetafileReplay.Convert(data, MetafileFormat.Wmf, limits, Token);

    private static byte[] Emf(byte[] data, MetafileLimits? limits = null) => MetafileReplay.Convert(data, MetafileFormat.Emf, limits, Token);

    /// <summary>The metafile on white at <paramref name="dpi"/>.</summary>
    private static SKBitmap Draw(byte[] data, float dpi = 192)
    {
        var (bitmap, _) = Metafile.Render(data, dpi, cancellationToken: Token);
        using (bitmap)
        {
            var page = new SKBitmap(bitmap.Width, bitmap.Height);
            using var canvas = new SKCanvas(page);
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bitmap, 0, 0);
            return page;
        }
    }

    /// <summary>Both draw the same, but for a share of pixels (edges).</summary>
    private static void Same(byte[] expected, byte[] actual, double share = 0.02, float dpi = 192)
    {
        Assert.NotEqual(Metafile.Detect(expected), Metafile.Detect(actual));
        var (a, b) = (Metafile.Size(expected)!.Value, Metafile.Size(actual)!.Value);
        Assert.InRange(b.Width, a.Width - 0.2f, a.Width + 0.2f);
        Assert.InRange(b.Height, a.Height - 0.2f, a.Height + 0.2f);
        using var before = Draw(expected, dpi);
        using var after = Draw(actual, dpi);
        var (width, height) = (Math.Min(before.Width, after.Width), Math.Min(before.Height, after.Height));
        var different = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (p, q) = (before.GetPixel(x, y), after.GetPixel(x, y));
                different += Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) > 120 ? 1 : 0;
            }
        }
        Assert.True(different <= width * height * share, $"{different} of {width * height} pixels differ");
    }

    /// <summary>The records of an EMF by type.</summary>
    private static List<int> Types(byte[] emf)
    {
        var types = new List<int>();
        for (var at = 0; at < emf.Length; at += BinaryPrimitives.ReadInt32LittleEndian(emf.AsSpan(at + 4)))
            types.Add(BinaryPrimitives.ReadInt32LittleEndian(emf.AsSpan(at)));
        return types;
    }

    /// <summary>The records of a placeable WMF by function.</summary>
    private static List<int> Functions(byte[] wmf)
    {
        var functions = new List<int>();
        for (var at = 40; at < wmf.Length; at += BinaryPrimitives.ReadInt32LittleEndian(wmf.AsSpan(at)) * 2)
            functions.Add(BinaryPrimitives.ReadUInt16LittleEndian(wmf.AsSpan(at + 4)));
        return functions;
    }

    private static bool Holds(byte[] file, byte[] bytes) => file.AsSpan().IndexOf(bytes) >= 0;

    // ───────────────────────── What is drawn ─────────────────────────

    /// <summary>Shapes, lines of each kind, a curve path, clip regions, a window mapping and a bitmap.</summary>
    private static EmfBuilder Shapes() => new EmfBuilder(400, 300)
        .Brush(1, Red).Select(1).Pen(2, 0, 4, Blue).Select(2)
        .Rectangle(10, 10, 110, 80)
        .Ellipse(130, 10, 230, 80)
        .Add(44, 250, 10, 380, 80, 40, 40) // ROUNDRECT
        .Pen(3, 1, 1, Green).Select(3).Add(18, 1) // a dashed pen, SETBKMODE TRANSPARENT
        .Add(27, 10, 100).Add(54, 390, 100)
        .Pen(4, 0, 0, 0).Select(4)
        .Add(27, 10, 110).Add(54, 390, 130)
        .Select(EmfBuilder.NullPen).Brush(5, Yellow).Select(5)
        .Add(33).Add(30, 20, 150, 120, 200) // SAVEDC, INTERSECTCLIPRECT
        .Ellipse(10, 140, 200, 260)
        .Add(34, -1)
        .Add(33).Add(59).Ellipse(220, 140, 320, 240).Add(60).Add(67, 5) // a clip path
        .Brush(6, Green).Select(6).Rectangle(200, 190, 400, 300)
        .Add(34, -1)
        .StretchDib(330, 150, 60, 40, new uint[,] { { 0xFF0000, 0x00FF00 }, { 0x0000FF, 0xFFFF00 } });

    [Fact]
    public void An_emf_becomes_a_wmf_that_draws_the_same()
    {
        var source = Shapes().ToArray();
        var wmf = Wmf(source);
        Same(source, wmf);
        // Vector drawing: polygons and lines, and the one bitmap.
        Assert.Contains(0x0324, Functions(wmf));
        Assert.Single(Functions(wmf), f => f == 0x0F43);
    }

    [Fact]
    public void A_wmf_becomes_an_emf_that_draws_the_same()
    {
        var source = new WmfBuilder(4000, 3000, 1000)
            .Pen(0, 40, Blue).Select(0).Brush(Red).Select(1)
            .Rectangle(100, 100, 1100, 800)
            .Add(0x0418, 800, 2300, 100, 1300) // ELLIPSE
            .Polygon((2500, 800), (3000, 100), (3600, 800))
            .Add(0x0817, 2000, 3500, 1200, 3000, 1800, 3200, 1200, 2600) // ARC
            .Add(0x001E).Add(0x0416, 2000, 1500, 1200, 200).Brush(Green).Select(2) // SAVEDC, INTERSECTCLIPRECT
            .Add(0x0418, 2600, 2000, 1000, 100)
            .Add(0x0127, -1)
            .Add(0x0214, 2800, 100).Add(0x0213, 2900, 3900) // MOVETO, LINETO
            .ToArray();
        var emf = Emf(source);
        Same(source, emf);
        Assert.DoesNotContain(Types(emf), t => t is 76 or 77 or 81 or 114); // no bitmaps
        // And back.
        Same(emf, Wmf(emf));
    }

    [Fact]
    public void A_file_of_the_format_asked_for_stays_as_it_is()
    {
        var emf = Shapes().ToArray();
        Assert.Same(emf, Emf(emf));
    }

    [Fact]
    public void Patterns_gradients_and_turned_drawing_come_through()
    {
        int F(float v) => BitConverter.SingleToInt32Bits(v);
        var emf = new EmfBuilder(400, 300);
        emf = MetafileTests.MonoBrush(emf, 1, 8, 8, y => (byte)(y < 4 ? 0xF0 : 0x0F)).Select(1).Add(24, unchecked((int)Red)).Add(25, unchecked((int)Yellow))
            .Rectangle(10, 10, 150, 100)
            .Brush(2, Blue, style: 2, hatch: 4).Select(2).Rectangle(170, 10, 300, 100)
            .Add(35, F(0.9f), F(0.4f), F(-0.6f), F(1.1f), F(150), F(120)) // SETWORLDTRANSFORM: turned and skewed
            .Brush(3, Green).Select(3).Pen(4, 0, 12, 0).Select(4)
            .Rectangle(20, 20, 160, 90)
            .Add(35, F(1), 0, 0, F(1), F(290), F(180));
        // A gradient across (EMR_GRADIENTFILL, two vertices) from red to blue.
        emf.Add(118, 0, 0, 0, 0, 2, 1, 0, 0, 0, unchecked((int)0x0000FF00), 0, 100, 100, 0, unchecked((int)0x0000FF00), 0, 1, 0);
        var source = emf.ToArray();
        // At 96 dpi, where the pattern of a picture and of a brush are of one size.
        Same(source, Wmf(source), 0.04, 96);
        var triangles = MetafileTests.GradientTriangles(96, 2);
        Same(triangles, Wmf(triangles), 0.04);
    }

    // ───────────────────────── Text ─────────────────────────

    [Fact]
    public void Text_stays_text_in_the_font_the_file_names()
    {
        var source = new EmfBuilder(400, 100).Add(18, 1).Add(24, unchecked((int)Red))
            .Font(1, 32, "Filee No Such Font", 700).Select(1)
            .Text(10, 10, "Harbour", [30, 25, 20, 25, 25, 25, 20])
            .ToArray();
        var wmf = Wmf(source);
        Assert.Contains(0x0A32, Functions(wmf));
        Assert.True(Holds(wmf, "Harbour"u8.ToArray()));
        Assert.True(Holds(wmf, "Filee No Such Font"u8.ToArray()));
        Same(source, wmf, 0.03);

        var emf = Emf(wmf);
        Assert.Contains(84, Types(emf));
        Assert.True(Holds(emf, Encoding.Unicode.GetBytes("Harbour")));
        Assert.True(Holds(emf, Encoding.Unicode.GetBytes("Filee No Such Font")));
        Same(wmf, emf, 0.03);
    }

    [Fact]
    public void Glyph_numbers_and_clipped_text_go_as_outlines()
    {
        // ETO_GLYPH_INDEX: numbers of a font's glyphs say nothing in another file.
        var source = new EmfBuilder(400, 100).Add(18, 1).Font(1, 32, "Arial").Select(1).Text(10, 10, "$%&", options: 0x0010).ToArray();
        Assert.DoesNotContain(0x0A32, Functions(Wmf(source)));
        var clipped = new EmfBuilder(400, 100).Add(18, 1).Add(30, 0, 0, 60, 100).Font(1, 32, "Arial").Select(1).Text(10, 10, "Harbour").ToArray();
        var wmf = Wmf(clipped);
        Assert.DoesNotContain(0x0A32, Functions(wmf));
        Same(clipped, wmf);
    }

    // ───────────────────────── Bitmaps and raster operations ─────────────────────────

    /// <summary>EMR_STRETCHDIBITS with another raster operation.</summary>
    private static EmfBuilder Blit(EmfBuilder emf, int x, int y, int width, int height, uint[,] pixels, uint rop)
    {
        // The record StretchDib makes, its operation changed.
        var one = new EmfBuilder(1, 1).StretchDib(x, y, width, height, pixels).ToArray();
        var length = BinaryPrimitives.ReadInt32LittleEndian(one.AsSpan(108 + 4));
        var payload = one[(108 + 8)..(108 + length)];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(68 - 8), rop);
        return emf.Raw(81, payload);
    }

    private const uint SrcAnd = 0x008800C6, SrcPaint = 0x00EE0086, SrcInvert = 0x00660046;

    [Theory]
    [InlineData(SrcPaint)]
    [InlineData(SrcInvert)]
    public void A_mask_and_its_picture_are_one_picture_with_alpha(uint second)
    {
        var emf = new EmfBuilder(200, 100).Select(EmfBuilder.NullPen).Brush(1, Green).Select(1).Rectangle(0, 0, 100, 100);
        // White stays, black is cut out for the picture's red half.
        Blit(emf, 50, 20, 100, 60, new uint[,] { { 0xFFFFFF, 0x000000 }, { 0x000000, 0xFFFFFF } }, SrcAnd);
        Blit(emf, 50, 20, 100, 60, new uint[,] { { 0x000000, 0xFF0000 }, { 0xFF0000, 0x000000 } }, second);
        var source = emf.ToArray();
        // Through a WMF, which has the same two operations, and back.
        var wmf = Wmf(source);
        Assert.Equal(2, Functions(wmf).Count(f => f == 0x0F43));
        var back = Emf(wmf);
        Assert.Single(Types(back), 114); // ALPHABLEND
        foreach (var file in new[] { wmf, back })
        {
            using var drawn = Draw(file, 96);
            Assert.Equal(SKColors.Lime, drawn.GetPixel(60, 30));
            Assert.Equal(SKColors.Red, drawn.GetPixel(130, 30));
            Assert.Equal(SKColors.Red, drawn.GetPixel(70, 70));
            Assert.Equal(SKColors.White, drawn.GetPixel(130, 70));
        }
    }

    [Fact]
    public void Operations_on_what_is_under_them_look_as_they_do()
    {
        var emf = new EmfBuilder(200, 100).Select(EmfBuilder.NullPen).Brush(1, Red).Select(1).Rectangle(0, 0, 120, 100)
            .Add(20, 7).Brush(2, White).Select(2).Rectangle(60, 20, 110, 80).Add(20, 13); // R2_XORPEN: red inverted
        Blit(emf, 10, 10, 20, 20, new uint[,] { { 0x00FF00 } }, SrcPaint); // a picture without a mask before it
        Blit(emf, 10, 60, 20, 20, new uint[,] { { 0x000000 } }, SrcAnd); // a mask without a picture after it
        emf.Brush(3, Blue).Select(3).Rectangle(130, 10, 190, 90);
        var source = emf.ToArray();
        var wmf = Wmf(source);
        foreach (var file in new[] { source, wmf, Emf(wmf) })
        {
            using var drawn = Draw(file, 96);
            Assert.Equal(SKColors.Red, drawn.GetPixel(45, 50));
            Assert.Equal(SKColors.Cyan, drawn.GetPixel(85, 50));
            Assert.Equal(SKColors.Yellow, drawn.GetPixel(20, 20));
            Assert.Equal(SKColors.Black, drawn.GetPixel(20, 70));
            Assert.Equal(SKColors.Blue, drawn.GetPixel(160, 50));
        }
    }

    [Fact]
    public async Task A_translucent_fill_of_an_emf_is_a_lighter_one_in_a_wmf()
    {
        var folder = fx.NewFolder();
        var svg = Path.Combine(folder, "a.svg");
        await File.WriteAllTextAsync(svg, """<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100"><circle cx="50" cy="50" r="40" fill="#0000ff" fill-opacity="0.25"/></svg>""", Token);
        var job = await fx.ConvertAsync([svg], new Preset { TargetFormat = "emf" });
        var emf = await File.ReadAllBytesAsync(job.Outputs.Single(), Token);
        using var drawn = Draw(Wmf(emf), 96);
        var middle = drawn.GetPixel(50, 50);
        Assert.InRange(middle.Red, 185, 197);
        Assert.Equal(255, middle.Blue);
        Assert.Equal(SKColors.White, drawn.GetPixel(12, 12));
    }

    [Fact]
    public void Drawing_far_outside_the_page_is_cut_off_where_wmf_ends()
    {
        var source = new EmfBuilder(400, 300).Select(EmfBuilder.NullPen).Brush(1, Red).Select(1)
            .Polygon((-2_000_000, 100), (200, 100), (2_000_000, 2_000_000), (-2_000_000, 200))
            .StretchDib(-100_000, 20, 200_000, 40, new uint[,] { { 0x00FF00, 0x0000FF } })
            .ToArray();
        Same(source, Wmf(source));
    }

    // ───────────────────────── Converter ─────────────────────────

    [Theory]
    [InlineData("emf", "wmf")]
    [InlineData("wmf", "emf")]
    public async Task Metafiles_convert_without_libreoffice(string from, string to)
    {
        var data = Shapes().ToArray();
        var source = Path.Combine(fx.NewFolder(), "drawing." + from);
        await File.WriteAllBytesAsync(source, from == "emf" ? data : Wmf(data), Token);
        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = to });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Same(await File.ReadAllBytesAsync(source, Token), await File.ReadAllBytesAsync(job.Outputs.Single(), Token));
        Assert.Equal("drawing", Assert.Single(new RoutePlanner(fx.Converters).Plan(from, to)!.Steps).Converter.Id);
    }

    [Fact]
    public async Task An_emf_plus_only_file_is_checked_off_and_refused()
    {
        var path = Path.Combine(fx.NewFolder(), "plus.emf");
        await File.WriteAllBytesAsync(path, new EmfBuilder(100, 100).EmfPlusHeader(dual: false).ToArray(), Token);
        Assert.NotNull(new DrawingConverter().FirstUnsupported(path, "emf"));
        Assert.Throws<NotSupportedException>(() => Wmf(File.ReadAllBytes(path)));
        await File.WriteAllBytesAsync(path, new EmfBuilder(100, 100).EmfPlusHeader(dual: true).ToArray(), Token);
        Assert.Null(new DrawingConverter().FirstUnsupported(path, "emf"));
        await File.WriteAllBytesAsync(path, new byte[100], Token);
        Assert.Null(new DrawingConverter().FirstUnsupported(path, "emf"));
    }

    // ───────────────────────── Hostile files ─────────────────────────

    [Fact]
    public void Files_past_the_limits_are_refused_and_clips_cost_no_hours()
    {
        var many = new EmfBuilder(200, 200).Select(EmfBuilder.NullPen);
        for (var i = 0; i < 3_000; i++)
            many.Ellipse(i % 100, i / 100, i % 100 + 90, i / 100 + 90); // an outline of many points in a WMF
        Assert.Throws<ConversionRefusedException>(() => Wmf(many.ToArray(), new MetafileLimits { MaxFileBytes = 90_000 }));

        // Stars whose edges all cross, each cut by another: path operations would take minutes.
        static (int, int)[] Star(int points, int shift) =>
            [.. Enumerable.Range(0, points).Select(i => i * (points / 2 - 1) % points * 2 * Math.PI / points).Select(a => ((int)(500 + shift + 480 * Math.Cos(a)), (int)(500 + 480 * Math.Sin(a))))];
        var stars = new EmfBuilder(1000, 1000).Select(EmfBuilder.NullPen).Brush(1, Red).Select(1)
            .Add(59).Polygon(Star(151, 0)).Add(60).Add(67, 5);
        for (var i = 0; i < 200; i++)
            stars.Polygon(Star(i % 2 == 0 ? 45 : 401, i % 20));
        var source = stars.ToArray();
        var watch = Stopwatch.StartNew();
        try
        {
            Wmf(source, new MetafileLimits { MaxFileBytes = 60_000_000 });
        }
        catch (ConversionRefusedException)
        {
            // Too large as pictures: refused, as quickly.
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"took {watch.Elapsed}");
    }
}
