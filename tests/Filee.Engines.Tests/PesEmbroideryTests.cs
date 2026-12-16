// Brother PES embroidery designs (issue #2116): the PEC block's colours and stitches decoded, drawn in Brother's PEC
// chart colours as SVG and rendered to PNG through the vector engine. The test designs are written here byte by byte,
// following the layout described in PesEmbroidery.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Vector;
using ImageMagick;

namespace Filee.Engines.Tests;

public class PesEmbroideryTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>A short stitch: dx and dy in one byte each, 7 bits signed.</summary>
    private static byte[] Short(int dx, int dy) => [(byte)(dx & 0x7F), (byte)(dy & 0x7F)];

    /// <summary>A long stitch: dx and dy in two bytes each, 12 bits signed, with <paramref name="flags"/> (0x10 move).</summary>
    private static byte[] Long(int dx, int dy, int flags = 0) =>
        [(byte)(0x80 | flags | (dx >> 8 & 0x0F)), (byte)dx, (byte)(0x80 | flags | (dy >> 8 & 0x0F)), (byte)dy];

    private static readonly byte[] ColorChange = [0xFE, 0xB0, 0x02];

    /// <summary>The PEC block: "LA:" and a name, the colour count less one at 48, the colours, the stitches at 528.</summary>
    private static byte[] Pec(int[] colors, byte[] stitches)
    {
        var block = new byte[528];
        "LA:Badge           "u8.CopyTo(block);
        block[48] = (byte)(colors.Length - 1);
        for (var i = 0; i < colors.Length; i++)
            block[49 + i] = (byte)colors[i];
        return [.. block, .. stitches, 0xFF, 0x00];
    }

    /// <summary>A PES file: "#PES0001", the PEC offset, a few header bytes, then the PEC block.</summary>
    private static byte[] Pes(int[] colors, byte[] stitches)
    {
        const int pec = 22;
        var header = new byte[pec];
        "#PES0001"u8.CopyTo(header);
        BitConverter.GetBytes(pec).CopyTo(header, 8);
        return [.. header, .. Pec(colors, stitches)];
    }

    private static byte[] Square(int size) => [.. Short(size, 0), .. Short(0, size), .. Short(-size, 0), .. Short(0, -size)];

    /// <summary>Two 5 mm squares: Red (number 5) then, after a 10 mm move and a colour change, Blue (number 2).</summary>
    private static byte[] TwoSquares() => Pes([5, 2], [.. Square(50), .. Long(100, 0, 0x10), .. ColorChange, .. Square(50)]);

    [Fact]
    public void Stitches_moves_and_colour_changes_are_decoded_with_their_thread_numbers()
    {
        var (threads, numbers) = PesEmbroidery.Read(TwoSquares());

        Assert.Equal([5, 2], numbers);
        Assert.Equal([(0, 0), (50, 0), (50, -50), (0, -50), (0, 0)], Assert.Single(threads[0]));
        Assert.Equal([(100, 0), (150, 0), (150, -50), (100, -50), (100, 0)], Assert.Single(threads[1]));
        Assert.Equal("#ED171F", PesEmbroidery.ColorOf(5, 0));
        Assert.Equal("#0A55A3", PesEmbroidery.ColorOf(2, 1));
    }

    [Fact]
    public void Long_stitches_carry_twelve_signed_bits_and_y_counts_up()
    {
        var run = Assert.Single(Assert.Single(PesEmbroidery.Read(Pes([1], [.. Long(-2000, 1500), .. Short(-64, 63)])).Threads));

        Assert.Equal([(0, 0), (-2000, -1500), (-2064, -1563)], run);
    }

    [Fact]
    public void A_bare_pec_file_and_numbers_outside_the_chart_still_read()
    {
        var (threads, numbers) = PesEmbroidery.Read([.. "#PEC0001"u8, .. Pec([70], Square(20))]);

        Assert.Single(threads);
        Assert.Equal([70 % 65], numbers);
        Assert.Equal(EmbroiderySvg.Fallback(0), PesEmbroidery.ColorOf(0, 0));
    }

    [Theory]
    [InlineData("#PES0001")] // a PEC offset past the end
    [InlineData("not an embroidery design")]
    public void A_file_that_isnt_a_pes_design_is_refused(string text)
    {
        byte[] data = [.. System.Text.Encoding.ASCII.GetBytes(text), 0xFF, 0xFF, 0xFF, 0x7F, .. new byte[40]];

        var error = Assert.Throws<InvalidDataException>(() => PesEmbroidery.Read(data));

        Assert.Contains("isn't a Brother PES", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_design_becomes_an_svg_and_a_png_in_its_thread_colours()
    {
        var path = Path.Combine(fx.NewFolder(), "badge.pes");
        await File.WriteAllBytesAsync(path, TwoSquares(), TestContext.Current.CancellationToken);
        Assert.Equal("pes", FormatRegistry.Detect(path)?.Id);

        var svgJob = await fx.ConvertAsync([path], new Preset { TargetFormat = "svg" });
        Assert.True(svgJob.State == JobState.Completed, string.Join("; ", svgJob.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var svg = await File.ReadAllTextAsync(svgJob.Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Contains("width=\"21mm\"", svg); // 15 mm of design and 3 mm on each side
        Assert.Contains("linearGradient id=\"g0\"", svg);
        Assert.Contains("linearGradient id=\"g1\"", svg);
        Assert.Contains("stop-color=\"#ff2e3e\"", svg); // Red thread highlight
        Assert.Contains("stop-color=\"#14aaff\"", svg); // Blue thread highlight
        Assert.Contains("<g fill=\"url(#g0)\">", svg);
        Assert.Contains("<g fill=\"url(#g1)\">", svg);
        Assert.DoesNotContain("fill=\"#FFFFFF\"", svg); // no background
        Assert.DoesNotContain("</text>", svg); // no stamp on a transparent output

        var pngJob = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });
        Assert.True(pngJob.State == JobState.Completed, string.Join("; ", pngJob.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var png = new MagickImage(pngJob.Outputs.Single());
        Assert.True(png.Width > png.Height); // two squares side by side
        Assert.True(png.Histogram().Count > 2, "the threads are drawn in colour");
    }

    [Fact]
    public async Task A_file_that_isnt_a_pes_design_fails_with_a_reason()
    {
        var path = Path.Combine(fx.NewFolder(), "notes.pes");
        await File.WriteAllTextAsync(path, new string('x', 600), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "png" });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("PES", job.Files[0].ErrorDetail);
    }
}
