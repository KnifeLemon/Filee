// DST, JEF and PES read and write each other: each writer's file reads back to the same stitch shape, and every
// embroidery format converts to every other one through the converter.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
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
}
