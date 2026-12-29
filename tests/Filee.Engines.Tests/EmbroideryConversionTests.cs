// DST, JEF and PES read and write each other: each writer's file reads back to the same stitch shape, and every
// embroidery format converts to every other one through the converter.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Embroidery;
using Filee.Engines.Vector;

namespace Filee.Engines.Tests;

public class EmbroideryConversionTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>Two 10 mm squares in two threads, 5 mm apart, as a design has them.</summary>
    private static EmbroiderySource TwoSquares() => new(
        [
            [[(0, 0), (100, 0), (100, 100), (0, 100), (0, 0)]],
            [[(150, 0), (250, 0), (250, 100), (150, 100), (150, 0)]],
        ],
        ["#FF0000", "#0000FF"],
        "badge");

    private static byte[] Write(string format, EmbroiderySource source) => format switch
    {
        "dst" => DstWriter.Write(source),
        "jef" => JefWriter.Write(source),
        "pes" => PesWriter.Write(source),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    private static List<List<List<(int X, int Y)>>> Read(string format, byte[] data) => format switch
    {
        "dst" => DstEmbroidery.Read(data),
        "jef" => JefEmbroidery.Read(data).Threads,
        "pes" => PesEmbroidery.Read(data).Threads,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>
    /// Each run compared from its own start: PES positions the design in the hoop, so its absolute coordinates
    /// move, while the stitched shape must stay the same.
    /// </summary>
    private static void AssertSameShape(List<List<List<(int X, int Y)>>> expected, List<List<List<(int X, int Y)>>> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var t = 0; t < expected.Count; t++)
        {
            Assert.Equal(expected[t].Count, actual[t].Count);
            for (var r = 0; r < expected[t].Count; r++)
                Assert.Equal(FromStart(expected[t][r]), FromStart(actual[t][r]));
        }

        static List<(int X, int Y)> FromStart(List<(int X, int Y)> run) =>
            [.. run.Select(p => (p.X - run[0].X, p.Y - run[0].Y))];
    }

    [Theory]
    [InlineData("dst")]
    [InlineData("jef")]
    [InlineData("pes")]
    public void A_design_round_trips_through_its_writer(string format)
    {
        var threads = Read(format, Write(format, TwoSquares()));

        Assert.Equal(2, threads.Count);
        AssertSameShape(TwoSquares().Threads, threads);
    }

    [Theory]
    [InlineData("dst", "jef")]
    [InlineData("dst", "pes")]
    [InlineData("jef", "dst")]
    [InlineData("jef", "pes")]
    [InlineData("pes", "dst")]
    [InlineData("pes", "jef")]
    public async Task Every_embroidery_format_converts_to_every_other(string from, string to)
    {
        var path = Path.Combine(fx.NewFolder(), $"badge.{from}");
        await File.WriteAllBytesAsync(path, Write(from, TwoSquares()), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = to });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = job.Outputs.Single();
        Assert.Equal(to, FormatRegistry.Detect(output)?.Id);
        var threads = Read(to, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        Assert.Equal(2, threads.Count);
        AssertSameShape(TwoSquares().Threads, threads);

        var expectedNotice = (from, to) switch
        {
            ("dst", "jef" or "pes") => "notice.dst_no_colors",
            ("jef" or "pes", "dst") => "notice.dst_drops_colors",
            _ => null,
        };
        Assert.Equal(expectedNotice, job.Files.Single().NoticeKey);
    }

    /// <summary>One open line that starts at (0, 0), and a second thread far off to one side, past one jump's reach.</summary>
    private static EmbroiderySource OffCentre() => new(
        [[[(0, 0), (90, 5)]], [[(600, -301), (700, -340), (800, -370), (900, -400)]]],
        ["#FF0000", "#0000FF"],
        "badge");

    [Fact]
    public void A_jef_header_counts_the_two_byte_units_of_its_stitches()
    {
        foreach (var design in new[] { TwoSquares(), OffCentre() })
        {
            var jef = JefWriter.Write(design);
            var count = BinaryPrimitives.ReadInt32LittleEndian(jef.AsSpan(28));

            // Jumps and colour changes are a command and a move, two units each; the end is one.
            Assert.Equal((jef.Length - BinaryPrimitives.ReadInt32LittleEndian(jef)) / 2, count);
        }
    }

    [Fact]
    public void A_jef_design_lies_around_the_middle_of_the_hoop_as_its_header_says()
    {
        var jef = JefWriter.Write(OffCentre());
        var halfWidth = BinaryPrimitives.ReadInt32LittleEndian(jef.AsSpan(36));
        var halfHeight = BinaryPrimitives.ReadInt32LittleEndian(jef.AsSpan(40));
        var points = JefEmbroidery.Read(jef).Threads.SelectMany(t => t).SelectMany(r => r).ToList();

        Assert.Equal((450, 203), (halfWidth, halfHeight)); // 900 x 405
        Assert.Equal((-450, 450), (points.Min(p => p.X), points.Max(p => p.X)));
        Assert.Equal((-203, 202), (points.Min(p => p.Y), points.Max(p => p.Y)));
        AssertSameShape(OffCentre().Threads, JefEmbroidery.Read(jef).Threads);
    }

    [Fact]
    public void A_pes_design_is_as_wide_as_all_its_points_and_starts_at_its_corner()
    {
        var pes = PesWriter.Write(OffCentre());
        var block = pes.AsSpan(22 + 512);
        var points = PesEmbroidery.Read(pes).Threads.SelectMany(t => t).SelectMany(r => r).ToList();

        Assert.Equal(900, BinaryPrimitives.ReadUInt16LittleEndian(block[8..]));
        Assert.Equal(405, BinaryPrimitives.ReadUInt16LittleEndian(block[10..]));
        Assert.Equal((0, 900), (points.Min(p => p.X), points.Max(p => p.X)));
        Assert.Equal((-405, 0), (points.Min(p => p.Y), points.Max(p => p.Y)));
    }

    [Fact]
    public void A_pec_header_pads_with_spaces()
    {
        var pec = PesWriter.Write(TwoSquares()).AsSpan(22);

        Assert.Equal(new string(' ', 12), Encoding.ASCII.GetString(pec.Slice(20, 12)));
        Assert.Equal(new string(' ', 12), Encoding.ASCII.GetString(pec.Slice(36, 12)));
        Assert.Equal(1, pec[48]); // two colours, less one
    }

    [Fact]
    public void A_jef_date_is_the_same_in_every_calendar()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
            var date = Encoding.ASCII.GetString(JefWriter.Write(TwoSquares()), 8, 14);
            Assert.True(DateTime.TryParseExact(date, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var written));
            Assert.InRange(written, DateTime.Now.AddDays(-1), DateTime.Now.AddDays(1)); // not the Buddhist year 25xx
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("dst", "LA:badge           ")]
    [InlineData("pes", "LA:badge           ")]
    public async Task The_name_in_the_header_has_no_extension(string to, string expected)
    {
        var path = Path.Combine(fx.NewFolder(), "badge.jef");
        await File.WriteAllBytesAsync(path, JefWriter.Write(TwoSquares()), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = to });

        var bytes = await File.ReadAllBytesAsync(job.Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Equal(expected, Encoding.ASCII.GetString(bytes, to == "pes" ? 22 : 0, 19));
    }

    [Fact]
    public async Task A_dxf_has_one_line_per_run_not_a_box_per_stitch()
    {
        var path = Path.Combine(fx.NewFolder(), "badge.jef");
        await File.WriteAllBytesAsync(path, JefWriter.Write(TwoSquares()), TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "dxf" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var lines = await File.ReadAllLinesAsync(job.Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Equal(3, lines.Count(l => l.Trim() == "LWPOLYLINE")); // the two squares and the background
    }

    [Theory]
    [InlineData("jef")]
    [InlineData("pes")]
    public async Task Converting_dst_with_sequins_notes_dropped_colors_and_sequins(string to)
    {
        var path = Path.Combine(fx.NewFolder(), "sequins.dst");
        var bytes = new List<byte>();
        var header = "LA:SEQUINS         \rST:0000004\rCO:  0\r";
        bytes.AddRange(header.Select(c => (byte)c));
        bytes.AddRange(Enumerable.Repeat((byte)' ', 512 - header.Length));
        // One stitch, sequin mode on, sequin drop, sequin mode off, stitch, end.
        bytes.AddRange([0x01, 0x00, 0x03]); // (1,0) stitch
        bytes.AddRange([0x00, 0x00, 0x43]); // sequin mode on
        bytes.AddRange([0x01, 0x00, 0x83]); // sequin drop
        bytes.AddRange([0x00, 0x00, 0x43]); // sequin mode off
        bytes.AddRange([0x01, 0x00, 0x03]); // (1,0) stitch
        bytes.AddRange([0x00, 0x00, 0xF3]); // end
        await File.WriteAllBytesAsync(path, [.. bytes], TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = to });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal("notice.dst_no_colors_or_sequins", job.Files.Single().NoticeKey);
    }

    [Fact]
    public async Task A_design_without_a_stitch_is_refused_rather_than_written_empty()
    {
        var path = Path.Combine(fx.NewFolder(), "sequins.dst");
        // Sequin mode on, one sequin, mode off, end.
        byte[] records = [0x00, 0x00, 0x43, 0x01, 0x00, 0x83, 0x00, 0x00, 0x43, 0x00, 0x00, 0xF3];
        await File.WriteAllBytesAsync(path, [.. "LA:SEQUINS"u8, .. Enumerable.Repeat((byte)' ', 502), .. records], TestContext.Current.CancellationToken);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "pes" });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("no stitches", job.Files.Single().ErrorDetail);
        Assert.Empty(job.Outputs);
    }

    public static IEnumerable<object[]> AllEmbroideryIds() => EmbroideryCatalog.AllIds.Select(id => new object[] { id });

    [Theory]
    [MemberData(nameof(AllEmbroideryIds))]
    public void A_design_is_not_turned_upside_down(string format)
    {
        // The letter F: its long bar is at the top, where Y is largest.
        var letter = new EmbroiderySource([[[(0, 0), (0, 100), (0, 200), (100, 200)]], [[(0, 100), (60, 100)]]], ["#FF0000", "#0000FF"], "F");

        var read = EmbroideryBridge.ToSource(EmbroideryCatalog.Read(format, EmbroideryCatalog.Write(format, EmbroideryBridge.FromSource(letter))));

        var points = read.Threads.SelectMany(t => t).SelectMany(r => r).ToList();
        var bottom = points.Min(p => p.Y);
        Assert.Equal(points.Max(p => p.Y), points.MaxBy(p => p.X).Y);
        Assert.True(points.Max(p => p.X) > points.Where(p => p.Y == bottom).Max(p => p.X));
    }
}
