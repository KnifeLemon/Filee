// Strict codec tests covering every ported embroidery format and shared stitch helpers.

using Filee.Engines.Embroidery;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Tests;

public class EmbroideryCodecTests
{
    public static TheoryData<string> CodecIds()
    {
        var data = new TheoryData<string>();
        foreach (var codec in EmbroideryCatalog.Formats)
            data.Add(codec.Id);
        return data;
    }

    private static EmbroideryPattern TwoSquares()
    {
        var buf = new EmbroideryStitchBuffer(32);

        // Two 10 mm squares in two threads, separated by a jump and a colour change.
        (int X, int Y, EmbroideryCommand C)[] path =
        [
            (0, 0, EmbroideryCommand.Stitch), (100, 0, EmbroideryCommand.Stitch),
            (100, 100, EmbroideryCommand.Stitch), (0, 100, EmbroideryCommand.Stitch),
            (0, 0, EmbroideryCommand.Stitch), (150, 0, EmbroideryCommand.Jump),
            (150, 0, EmbroideryCommand.ColorChange), (250, 0, EmbroideryCommand.Stitch),
            (250, 100, EmbroideryCommand.Stitch), (150, 100, EmbroideryCommand.Stitch),
            (150, 0, EmbroideryCommand.Stitch), (150, 0, EmbroideryCommand.End),
        ];
        foreach (var (x, y, c) in path)
            buf.Push(x, y, c);
        return new EmbroideryPattern(buf.ToArray(), buf.Count,
            [new EmbroideryThread("#FF0000", "Red"), new EmbroideryThread("#0000FF", "Blue")],
            new Dictionary<string, string?> { ["name"] = "badge" });
    }

    private static int Count(EmbroideryPattern pattern, EmbroideryCommand command)
    {
        var total = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] == command)
                total++;
        return total;
    }

    private static void AssertValid(EmbroideryPattern pattern)
    {
        Assert.True(pattern.StitchCount > 0);
        for (var i = 0; i < pattern.StitchCount * StitchStride; i++)
            Assert.True(double.IsFinite(pattern.Stitches[i]));
        Assert.True(double.IsFinite(pattern.Bounds.MinX));
        Assert.True(double.IsFinite(pattern.Bounds.MinY));
        Assert.True(double.IsFinite(pattern.Bounds.MaxX));
        Assert.True(double.IsFinite(pattern.Bounds.MaxY));
    }

    [Theory]
    [MemberData(nameof(CodecIds))]
    public void Every_Codec_Writes_And_Reads_Back(string id)
    {
        Assert.True(EmbroideryCatalog.TryGet(id, out var codec));
        var pattern = TwoSquares();
        var bytes = EmbroideryCatalog.Write(id, pattern);
        Assert.NotEmpty(bytes);
        var back = codec.Read(bytes);
        AssertValid(back);

        // Formats add tie-in stitches or split jumps, but never lose the two-square design.
        var stitches = Count(back, EmbroideryCommand.Stitch);
        Assert.InRange(stitches, 8, 26);
        Assert.InRange(Math.Abs(back.Bounds.MaxX - back.Bounds.MinX), 245, 255);
        Assert.InRange(Math.Abs(back.Bounds.MaxY - back.Bounds.MinY), 95, 105);
    }

    [Fact]
    public void Every_Ported_Format_Converts_To_Every_Other()
    {
        var pattern = TwoSquares();
        foreach (var from in EmbroideryCatalog.Formats)
        {
            var encoded = EmbroideryCatalog.Write(from.Id, pattern);
            var decoded = from.Read(encoded);
            AssertValid(decoded);
            foreach (var to in EmbroideryCatalog.Formats)
            {
                var output = EmbroideryCatalog.Write(to.Id, decoded);
                var result = to.Read(output);
                AssertValid(result);
                Assert.InRange(Count(result, EmbroideryCommand.Stitch), 8, 40);
                Assert.InRange(Math.Abs(result.Bounds.MaxX - result.Bounds.MinX), 245, 255);
                Assert.InRange(Math.Abs(result.Bounds.MaxY - result.Bounds.MinY), 95, 105);
            }
        }
    }

    // Trim interpolation ported from Embrocad's helpers.test.ts.
    [Fact]
    public void InterpolateTrims_Promotes_Jump_Run_At_Needle_Position()
    {
        var input = Build(
            (0, 0, EmbroideryCommand.Stitch),
            (10, 0, EmbroideryCommand.Jump),
            (20, 0, EmbroideryCommand.Jump),
            (30, 0, EmbroideryCommand.Jump));

        // Three jumps promote one trim anchored before the run.
        var (data, count) = EmbroideryStitchTools.InterpolateTrims(input, 4, 3, null, false);

        Assert.Equal(5, count);
        Assert.Equal(EmbroideryCommand.Trim, (EmbroideryCommand)data[StitchStride + 2]);
        Assert.Equal(0, data[StitchStride]);
        Assert.Equal(EmbroideryCommand.Jump, (EmbroideryCommand)data[4 * StitchStride + 2]);
    }

    [Fact]
    public void InterpolateTrims_Distance_Limit_Anchors_Trim_Before_Run()
    {
        var input = Build((0, 0, EmbroideryCommand.Stitch), (500, 0, EmbroideryCommand.Jump));
        var (data, count) = EmbroideryStitchTools.InterpolateTrims(input, 2, null, 30, false);

        Assert.Equal(3, count);
        Assert.Equal(EmbroideryCommand.Trim, (EmbroideryCommand)data[StitchStride + 2]);
        Assert.Equal(0, data[StitchStride]);
        Assert.True(double.IsFinite(data[StitchStride + 1]));
    }

    [Fact]
    public void InterpolateTrims_Clipping_Keeps_Travel_Jumps_And_One_Trim()
    {
        var input = Build(
            (0, 0, EmbroideryCommand.Stitch),
            (10, 0, EmbroideryCommand.Jump), (20, 0, EmbroideryCommand.Jump),
            (30, 0, EmbroideryCommand.Jump), (30, 0, EmbroideryCommand.Stitch));
        var clipped = EmbroideryStitchTools.InterpolateTrims(input, 5, 3, null, true);

        Assert.Equal(6, clipped.Count);
        Assert.Equal(EmbroideryCommand.Trim, (EmbroideryCommand)clipped.Data[StitchStride + 2]);
        Assert.Equal(EmbroideryCommand.Jump, (EmbroideryCommand)clipped.Data[4 * StitchStride + 2]);
        Assert.Equal(EmbroideryCommand.Stitch, (EmbroideryCommand)clipped.Data[5 * StitchStride + 2]);

        var longRun = new List<(double X, double Y, EmbroideryCommand C)> { (0, 0, EmbroideryCommand.Stitch) };
        for (var i = 1; i <= 6; i++)
            longRun.Add((i * 20, 0, EmbroideryCommand.Jump));
        var merged = EmbroideryStitchTools.InterpolateTrims(Build([.. longRun]), longRun.Count, null, 30, false);
        Assert.Equal(1, Count(new EmbroideryPattern(merged.Data, merged.Count), EmbroideryCommand.Trim));
    }

    [Fact]
    public void CoalesceSplitLongStitches_Merges_Even_Splits_Only()
    {
        var input = Build(
            (-100, 0, EmbroideryCommand.Jump), (-200, 0, EmbroideryCommand.Jump),
            (-200, 0, EmbroideryCommand.Stitch), (-234, 101, EmbroideryCommand.Jump),
            (-269, 203, EmbroideryCommand.Jump), (-303, 304, EmbroideryCommand.Jump),
            (-337, 405, EmbroideryCommand.Stitch), (-237, 408, EmbroideryCommand.Jump),
            (-137, 412, EmbroideryCommand.Jump), (-37, 415, EmbroideryCommand.Stitch),
            (73, 435, EmbroideryCommand.Jump), (93, 439, EmbroideryCommand.Stitch),
            (214, 489, EmbroideryCommand.Jump), (224, 489, EmbroideryCommand.Stitch),
            (304, 529, EmbroideryCommand.Jump), (384, 569, EmbroideryCommand.Jump),
            (399, 576, EmbroideryCommand.Stitch), (459, 576, EmbroideryCommand.Jump),
            (519, 576, EmbroideryCommand.Jump), (579, 576, EmbroideryCommand.Stitch),
            (581, 578, EmbroideryCommand.Jump), (577, 574, EmbroideryCommand.Jump),
            (579, 576, EmbroideryCommand.Jump), (800, 576, EmbroideryCommand.Jump),
            (800, 576, EmbroideryCommand.Stitch), (800, 576, EmbroideryCommand.End));

        var result = EmbroideryStitchTools.CoalesceSplitLongStitches(input, 26, 121);
        var commands = new List<EmbroideryCommand>();
        for (var i = 0; i < result.Count; i++)
            commands.Add((EmbroideryCommand)result.Data[i * StitchStride + 2]);

        Assert.Equal(
        [
            EmbroideryCommand.Jump, EmbroideryCommand.Jump, EmbroideryCommand.Stitch,
            EmbroideryCommand.Stitch, EmbroideryCommand.Stitch, EmbroideryCommand.Jump,
            EmbroideryCommand.Stitch, EmbroideryCommand.Jump, EmbroideryCommand.Stitch,
            EmbroideryCommand.Jump, EmbroideryCommand.Jump, EmbroideryCommand.Stitch,
            EmbroideryCommand.Jump, EmbroideryCommand.Jump, EmbroideryCommand.Stitch,
            EmbroideryCommand.Jump, EmbroideryCommand.Jump, EmbroideryCommand.Jump,
            EmbroideryCommand.Jump, EmbroideryCommand.Stitch, EmbroideryCommand.End,
        ], commands);
        Assert.Equal(-337, result.Data[3 * StitchStride]);
        Assert.Equal(405, result.Data[3 * StitchStride + 1]);
        Assert.Equal(-37, result.Data[4 * StitchStride]);
        Assert.Equal(415, result.Data[4 * StitchStride + 1]);
    }

    // LZ/Huffman literal blocks must handle arbitrary streams and empty input.
    [Fact]
    public void LzHuffman_EncodeLiteralStream_RoundTrips_Arbitrary_Bytes()
    {
        var raw = new byte[1024];
        for (var i = 0; i < raw.Length; i++)
            raw[i] = (byte)((i * 37 + 11) & 0xff);
        var decoded = EmbroideryLzHuffman.Expand(EmbroideryLzHuffman.EncodeLiteralStream(raw), raw.Length);
        Assert.Equal(raw.Length, decoded.Count);
        for (var i = 0; i < raw.Length; i++)
            Assert.Equal(raw[i], decoded[i]);
        Assert.Empty(EmbroideryLzHuffman.Expand(EmbroideryLzHuffman.EncodeLiteralStream([]), 0));
    }

    [Fact]
    public void ParseDstHeader_Reads_Name_Author_And_Thread_Colours()
    {
        var data = new byte[512];
        var header = "LA:BADGE           \rAU:Fahad           \rCO:001\rTC:FF0000,Red,1\r";
        for (var i = 0; i < header.Length; i++)
            data[i] = (byte)header[i];
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var threads = new List<EmbroideryThread>();
        ParseDstHeader(data, metadata, threads);

        Assert.Equal("BADGE", metadata["name"]);
        Assert.Equal("Fahad", metadata["author"]);
        Assert.Equal("001", metadata["CO"]);
        Assert.Single(threads);
        Assert.Equal("#FF0000", threads[0].Color);
        Assert.Equal("Red", threads[0].Name);
        Assert.Equal("1", threads[0].Catalog);
    }

    [Fact]
    public void ColourHelpers_Handle_Short_Hex_And_Nearest_Palette()
    {
        Assert.Equal((255, 0, 0), HexToRgb("#f00"));
        Assert.Equal("#00FF80", RgbToHex(0, 255, 128));
        Assert.Equal("#FF0000", NormalizeHexColor("f00"));
        Assert.Equal("#FF0000", NormalizeHexColor("not-a-colour"));
        Assert.Equal(0, EmbroideryWriterHelpers.NearestPaletteIndex(
            new EmbroideryThread("#000000"), EmbroideryPalettes.Hus));
        Assert.Equal(3, EmbroideryWriterHelpers.NearestPaletteIndex(
            new EmbroideryThread("#ff0000"), EmbroideryPalettes.Hus));
    }

    // Helper converting test triples into flat stitch buffers.
    private static float[] Build(params (double X, double Y, EmbroideryCommand C)[] triples)
    {
        var buf = new EmbroideryStitchBuffer(triples.Length);
        foreach (var (x, y, c) in triples)
            buf.Push(x, y, c);
        return buf.ToArray();
    }
}
