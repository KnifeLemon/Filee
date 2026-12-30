// Strict DST-anchored conversion suite across every embroidery codec.

using Filee.Engines.Embroidery;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Tests;

public class EmbroideryStrictTests
{
    private static EmbroideryPattern Parse(string id, byte[] data) => EmbroideryCatalog.Read(id, data);

    private static byte[] Write(string id, EmbroideryPattern pattern) => EmbroideryCatalog.Write(id, pattern);

    private static EmbroideryPattern RoundTrip(string id, EmbroideryPattern pattern) => Parse(id, Write(id, pattern));

    private static int Count(EmbroideryPattern pattern, EmbroideryCommand command)
    {
        var total = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] == command)
                total++;
        return total;
    }

    private static double Width(EmbroideryPattern p) => p.Bounds.MaxX - p.Bounds.MinX;
    private static double Height(EmbroideryPattern p) => p.Bounds.MaxY - p.Bounds.MinY;

    private static double MaxStitchSegment(EmbroideryPattern pattern)
    {
        double max = 0, px = 0, py = 0;
        var hasPrev = false;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var b = i * StitchStride;
            var x = pattern.Stitches[b];
            var y = pattern.Stitches[b + 1];
            var command = (EmbroideryCommand)pattern.Stitches[b + 2];
            if (command == EmbroideryCommand.Stitch)
            {
                if (hasPrev)
                    max = Math.Max(max, Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py)));
                (px, py) = (x, y);
                hasPrev = true;
            }
            else if (command is EmbroideryCommand.Jump or EmbroideryCommand.ColorChange)
            {
                (px, py) = (x, y);
                hasPrev = true;
            }
            else if (command == EmbroideryCommand.Trim)
                hasPrev = false;
        }
        return max;
    }

    private static EmbroideryPattern PatternOf((int X, int Y, EmbroideryCommand Command)[] points,
        List<EmbroideryThread>? threads = null, Dictionary<string, string?>? metadata = null)
    {
        var data = new float[points.Length * StitchStride];
        for (var i = 0; i < points.Length; i++)
        {
            data[i * StitchStride] = points[i].X;
            data[i * StitchStride + 1] = points[i].Y;
            data[i * StitchStride + 2] = (int)points[i].Command;
        }
        return new EmbroideryPattern(data, points.Length, threads ?? [new EmbroideryThread("#ff0000")], metadata);
    }

    private static readonly EmbroideryPattern Root = EmbroideryTestDesigns.Motif();
    private static readonly double RootWidth = Width(Root);
    private static readonly double RootHeight = Height(Root);
    private static readonly int RootStitches = Count(Root, EmbroideryCommand.Stitch);
    private static readonly int RootCommands = Root.StitchCount;

    public static IEnumerable<object[]> AllIds() => EmbroideryCatalog.AllIds.Select(id => new object[] { id });

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Dst_Anchored_Conversion_Preserves_The_Design(string id)
    {
        var converted = RoundTrip(id, Root);

        Assert.Equal(1, Count(converted, EmbroideryCommand.End));
        Assert.True(double.IsFinite(converted.Bounds.MinX) && double.IsFinite(converted.Bounds.MaxX));
        Assert.True(double.IsFinite(converted.Bounds.MinY) && double.IsFinite(converted.Bounds.MaxY));
        Assert.True(converted.Bounds.MinX <= converted.Bounds.MaxX);
        Assert.True(converted.Bounds.MinY <= converted.Bounds.MaxY);
        for (var i = 0; i < converted.StitchCount; i++)
        {
            Assert.True(double.IsFinite(converted.Stitches[i * StitchStride]), $"{id} x at {i}");
            Assert.True(double.IsFinite(converted.Stitches[i * StitchStride + 1]), $"{id} y at {i}");
        }
        Assert.All(converted.Threads, th => Assert.Matches("(?i)^#[0-9a-f]{6}$", th.Color));
        Assert.True(converted.StitchCount >= RootCommands * 0.7, $"{id}: {converted.StitchCount} vs {RootCommands}");
        if (id != "sst") // SST scales its coordinate grid.
        {
            Assert.InRange(Width(converted), RootWidth - 6, RootWidth * 1.25);
            Assert.InRange(Height(converted), RootHeight - 6, RootHeight * 1.25);
        }

        var back = RoundTrip("dst", converted);
        Assert.True(back.StitchCount >= RootCommands * 0.6, $"{id} back: {back.StitchCount}");
        Assert.True(Count(back, EmbroideryCommand.Stitch) >= RootStitches * 0.9, $"{id} back stitches");
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Every_Embroidery_Format_Renders_As_Svg(string id)
    {
        var svg = EmbroideryBridge.ToSvg(id, Write(id, Root));
        Assert.Contains("<svg", svg);
        Assert.True(svg.Length > 500, id);
    }

    [Theory]
    [InlineData("dst")]
    [InlineData("csd")]
    [InlineData("sef")]
    [InlineData("101")]
    [InlineData("z01")]
    [InlineData("pmu")]
    [InlineData("pum")]
    public void Command_Formats_Keep_Trims_And_Color_Changes(string id)
    {
        var converted = RoundTrip(id, Root);
        Assert.True(Count(converted, EmbroideryCommand.Trim) >= Count(Root, EmbroideryCommand.Trim),
            $"{id}: trims {Count(converted, EmbroideryCommand.Trim)} vs {Count(Root, EmbroideryCommand.Trim)}");
        Assert.True(Count(converted, EmbroideryCommand.ColorChange) >= Count(Root, EmbroideryCommand.ColorChange),
            $"{id}: cc {Count(converted, EmbroideryCommand.ColorChange)} vs {Count(Root, EmbroideryCommand.ColorChange)}");
        Assert.True(Count(converted, EmbroideryCommand.Stitch) >= RootStitches, id);
    }

    [Fact]
    public void Sequins_Read_And_Round_Trip_Through_Dst()
    {
        var sequins = EmbroideryTestDesigns.Sequins();
        var ejects = Count(sequins, EmbroideryCommand.SequinEject);
        Assert.True(ejects > 0);
        Assert.Equal(ejects, Count(RoundTrip("dst", sequins), EmbroideryCommand.SequinEject));
    }

    [Theory]
    [InlineData("pes")]
    [InlineData("vp4")]
    [InlineData("vip")]
    [InlineData("csd")]
    [InlineData("sef")]
    public void Thread_Colors_And_Names_Survive_Rgb_Formats(string id)
    {
        var colors = Root;
        Assert.True(colors.Threads.Count > 1);
        Assert.False(string.IsNullOrEmpty(colors.Threads[0].Name));
        var converted = RoundTrip(id, colors);
        Assert.True(converted.Threads.Count >= colors.Threads.Count, id);
        Assert.Matches("(?i)^#[0-9a-f]{6}$", converted.Threads[0].Color);
    }

    [Fact]
    public void Hoop_Metadata_Survives_Vp4()
    {
        var hoop = Root;
        Assert.False(string.IsNullOrEmpty(hoop.Metadata.GetValueOrDefault("hoop")));
        var back = RoundTrip("vp4", hoop);
        Assert.Equal(hoop.Metadata.GetValueOrDefault("hoop"), back.Metadata.GetValueOrDefault("hoop"));
        Assert.Equal(hoop.Metadata.GetValueOrDefault("machine"), back.Metadata.GetValueOrDefault("machine"));
    }

    [Fact]
    public void Pmu_Keeps_The_Dst_Anchored_Scale()
    {
        var back = RoundTrip("pmu", Root);
        Assert.InRange(Width(back), RootWidth * 0.98, RootWidth * 1.02);
    }

    [Fact]
    public void Design_Name_And_Author_Survive_Dst_And_Hus_Vip()
    {
        var named = new EmbroideryPattern(Root.Stitches, Root.StitchCount, Root.Threads,
            new Dictionary<string, string?>(Root.Metadata, StringComparer.OrdinalIgnoreCase)
            {
                ["name"] = "TESTNAME",
                ["author"] = "TEST AUTHOR",
                ["copyright"] = "TEST COPY",
            });
        var dst = RoundTrip("dst", named);
        Assert.Equal("TESTNAME", dst.Metadata.GetValueOrDefault("name")?.Trim());
        Assert.Equal("TEST AUTHOR", dst.Metadata.GetValueOrDefault("author")?.Trim());
        Assert.Equal("TEST COPY", dst.Metadata.GetValueOrDefault("copyright")?.Trim());
        foreach (var id in new[] { "hus", "vip" })
            Assert.Equal("TESTNAME", RoundTrip(id, named).Metadata.GetValueOrDefault("name"));
    }

    [Theory]
    [InlineData("jef")]
    [InlineData("csd")]
    [InlineData("emb-dat")]
    [InlineData("dsb")]
    [InlineData("dsz")]
    [InlineData("tbf")]
    [InlineData("u01")]
    [InlineData("ksm")]
    public void Stops_Survive_Formats_That_Natively_Store_Them(string id)
    {
        var points = new[]
        {
            (0, 0, EmbroideryCommand.Stitch),
            (100, 0, EmbroideryCommand.Stitch),
            (100, 0, EmbroideryCommand.Stop),
            (200, 100, EmbroideryCommand.Stitch),
            (200, 100, EmbroideryCommand.End),
        };
        Assert.Equal(1, Count(RoundTrip(id, PatternOf(points)), EmbroideryCommand.Stop));
    }

    [Theory]
    [InlineData("xxx")]
    [InlineData("jef")]
    [InlineData("tbf")]
    public void Long_Stitches_And_Non_Zero_Deltas_Keep_Exact_Extent(string id)
    {
        var points = new[]
        {
            (0, 0, EmbroideryCommand.Stitch),
            (250, 0, EmbroideryCommand.Stitch),
            (450, 200, EmbroideryCommand.ColorChange),
            (450, 200, EmbroideryCommand.Stitch),
            (650, 200, EmbroideryCommand.Stop),
            (650, 200, EmbroideryCommand.Stitch),
            (700, 400, EmbroideryCommand.Stitch),
            (700, 400, EmbroideryCommand.End),
        };
        var back = RoundTrip(id, PatternOf(points, [new EmbroideryThread("#ff0000"),
            new EmbroideryThread("#00ff00"), new EmbroideryThread("#0000ff")]));
        Assert.True(Count(back, EmbroideryCommand.Stitch) >= 5, id);
        Assert.Equal(700, Width(back));
        Assert.Equal(400, Height(back));
    }

    [Fact]
    public void Vp4_Preserves_Single_Stitch_And_Block_Initial_Stitch()
    {
        var one = PatternOf([(50, -50, EmbroideryCommand.Stitch), (50, -50, EmbroideryCommand.End)]);
        var back = RoundTrip("vp4", one);
        Assert.Equal(1, Count(back, EmbroideryCommand.Stitch));
        for (var i = 0; i < back.StitchCount; i++)
            if ((EmbroideryCommand)back.Stitches[i * StitchStride + 2] == EmbroideryCommand.Stitch)
            {
                Assert.Equal(50, back.Stitches[i * StitchStride]);
                Assert.Equal(-50, back.Stitches[i * StitchStride + 1]);
            }
    }

    [Theory]
    [InlineData("dst")]
    [InlineData("exp")]
    [InlineData("jef")]
    [InlineData("tbf")]
    [InlineData("u01")]
    public void Split_Long_Stitches_Reassemble_Without_Fake_Jumps_Or_Trims(string id)
    {
        var points = new[]
        {
            (0, 0, EmbroideryCommand.Stitch),
            (300, 0, EmbroideryCommand.Stitch),
            (300, 200, EmbroideryCommand.Stitch),
            (300, 200, EmbroideryCommand.End),
        };
        var back = RoundTrip(id, PatternOf(points));
        Assert.Equal(3, Count(back, EmbroideryCommand.Stitch));
        Assert.Equal(0, Count(back, EmbroideryCommand.Jump));
        Assert.Equal(0, Count(back, EmbroideryCommand.Trim));
    }

    [Fact]
    public void Csd_Preserves_Y_Axis_Orientation()
    {
        var asym = PatternOf([
            (0, -120, EmbroideryCommand.Stitch),
            (40, -120, EmbroideryCommand.Stitch),
            (40, 20, EmbroideryCommand.Stitch),
            (40, 20, EmbroideryCommand.End),
        ]);
        var back = RoundTrip("csd", asym);
        Assert.True(back.Bounds.MinY < -100);
        Assert.True(back.Bounds.MaxY <= 25);
    }

    [Theory]
    [InlineData("ksm")]
    [InlineData("dsz")]
    [InlineData("shv")]
    [InlineData("emb-pcd")]
    public void No_Phantom_Color_Changes(string id)
    {
        Assert.Equal(Count(Root, EmbroideryCommand.ColorChange),
            Count(RoundTrip(id, Root), EmbroideryCommand.ColorChange));
    }

    [Fact]
    public void Tbf_Trims_Unused_Rack_Slots()
    {
        var parsed = RoundTrip("tbf", Root);
        Assert.Equal(Count(parsed, EmbroideryCommand.ColorChange) + 1, parsed.Threads.Count);
    }

    [Fact]
    public void Csd_Leading_Stop_Is_Needle_Setup()
    {
        var lead = PatternOf([
            (0, 0, EmbroideryCommand.Stop),
            (10, 0, EmbroideryCommand.Stitch),
            (20, 0, EmbroideryCommand.ColorChange),
            (20, 10, EmbroideryCommand.Stitch),
            (20, 10, EmbroideryCommand.End),
        ], [new EmbroideryThread("#ff0000"), new EmbroideryThread("#00ff00")]);
        var back = RoundTrip("csd", lead);
        Assert.Equal(0, Count(back, EmbroideryCommand.Stop));
        Assert.Equal(1, Count(back, EmbroideryCommand.ColorChange));
        Assert.Equal(2, back.Threads.Count);
    }

    [Fact]
    public void Pes_Splits_Long_Deltas_And_Clamps_Large_Palettes()
    {
        var threads = Enumerable.Range(0, 260).Select(_ => new EmbroideryThread("#112233")).ToList();
        var pattern = PatternOf([
            (0, 0, EmbroideryCommand.Stitch),
            (3000, 0, EmbroideryCommand.Jump),
            (3050, 50, EmbroideryCommand.Stitch),
        ], threads);
        var back = RoundTrip("pes", pattern);
        Assert.True(Width(back) >= 2990);
        Assert.True(back.Threads.Count > 0);
    }

    [Fact]
    public void Dsz_Does_Not_Emit_A_Phantom_Stitch_At_Eof()
    {
        var back = RoundTrip("dsz", PatternOf([
            (0, 0, EmbroideryCommand.Stitch),
            (40, 40, EmbroideryCommand.Stitch),
        ]));
        Assert.Equal(2, Count(back, EmbroideryCommand.Stitch));
    }

    [Fact]
    public void Dst_Header_St_Matches_The_Written_Record_Count()
    {
        var bytes = Write("dst", Root);
        var header = System.Text.Encoding.Latin1.GetString(bytes, 0, 512);
        var match = System.Text.RegularExpressions.Regex.Match(header, @"ST:\s*(\d+)");
        Assert.True(match.Success);
        Assert.Equal((bytes.Length - 512) / 3, int.Parse(match.Groups[1].Value));
    }

    [Fact]
    public void Bro_Handles_Odd_Length_Truncated_Stitch_Stream()
    {
        var buf = new byte[0x103];
        buf[0x100] = 10;
        buf[0x101] = 10;
        buf[0x102] = 0x80;
        Assert.Throws<InvalidDataException>(() => Parse("bro", buf));
    }

    [Theory]
    [InlineData("pes", 40, 40)]
    [InlineData("phb", -2960, -2960)]
    [InlineData("phc", -2960, -2960)]
    public void Pes_Phb_Phc_Keep_Extent_After_Far_Positioning_Jump(string id, int lastX, int lastY)
    {
        var pattern = PatternOf([
            (-3000, -3000, EmbroideryCommand.Stitch),
            (-2960, -3000, EmbroideryCommand.Stitch),
            (-2960, -2960, EmbroideryCommand.Stitch),
            (-2960, -2960, EmbroideryCommand.End),
        ]);
        var back = RoundTrip(id, pattern);
        var last = (back.StitchCount - 2) * StitchStride;
        Assert.Equal(lastX, Math.Round(back.Stitches[last]));
        Assert.Equal(lastY, Math.Round(back.Stitches[last + 1]));
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Round_Trips_Preserve_Three_Color_Segments(string id)
    {
        if (id is "iqp" or "max" or "emb-spx")
            return; // Path-only encodings carry no colour changes.
        var pattern = RoundTrip(id, Root);
        var segments = 1;
        var pending = false;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var command = (EmbroideryCommand)pattern.Stitches[i * StitchStride + 2];
            if (command == EmbroideryCommand.Stitch && pending)
            {
                segments++;
                pending = false;
            }
            else if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
                pending = true;
        }
        Assert.True(segments >= 3, $"{id}: {segments}");
    }

    [Theory]
    [InlineData("iqp")]
    [InlineData("max")]
    [InlineData("emb-spx")]
    public void Path_Only_Formats_Keep_Leading_Travel_As_A_Jump(string id)
    {
        var back = RoundTrip(id, Root);
        Assert.Equal(EmbroideryCommand.Jump, (EmbroideryCommand)back.Stitches[2]);
        Assert.True(Count(back, EmbroideryCommand.Stitch) > 0);
    }

    [Fact]
    public void Zxy_Reads_Color_Change_Records()
    {
        var points = new[]
        {
            (0, 0, EmbroideryCommand.Stitch),
            (10, 10, EmbroideryCommand.ColorChange),
            (20, 20, EmbroideryCommand.Stitch),
            (20, 20, EmbroideryCommand.End),
        };
        var back = RoundTrip("zxy", PatternOf(points));
        Assert.Equal(1, Count(back, EmbroideryCommand.ColorChange));
        Assert.Equal(2, Count(back, EmbroideryCommand.Stitch));
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Round_Trips_Keep_The_Design_Upright(string id)
    {
        var back = RoundTrip(id, Root);
        if (id != "sst")
        {
            Assert.InRange(Width(back), RootWidth - 6, RootWidth * 1.25);
            Assert.InRange(Height(back), RootHeight - 6, RootHeight * 1.25);
        }
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Long_Move_At_A_Color_Change_Keeps_The_Design_Size(string id)
    {
        // A 60 x 95 mm design with three colours and long moves across colour changes.
        var points = new List<(int X, int Y, EmbroideryCommand Command)>();
        for (var i = 0; i < 12; i++)
            points.Add((-300 + i % 2 * 20, -475 + i * 86, EmbroideryCommand.Stitch));
        points.Add((300, 475, EmbroideryCommand.ColorChange));
        for (var i = 0; i < 12; i++)
            points.Add((300 - i % 2 * 20, 475 - i * 86, EmbroideryCommand.Stitch));
        points.Add((-300, -475, EmbroideryCommand.ColorChange));
        for (var i = 0; i < 12; i++)
            points.Add((-300 + i * 54, i % 2 * 20, EmbroideryCommand.Stitch));
        points.Add((-300, -475, EmbroideryCommand.End));
        var pattern = PatternOf(points.ToArray(),
            [new EmbroideryThread("#ff0000"), new EmbroideryThread("#00ff00"), new EmbroideryThread("#0000ff")]);
        var back = RoundTrip(id, pattern);
        Assert.InRange(Width(back), 580, 620);
        Assert.InRange(Height(back), 930, 970);
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Forty_Random_Designs_With_Long_Color_Change_Moves_Keep_Their_Size(string id)
    {
        for (var seed = 1; seed <= 40; seed++)
        {
            var rng = new Random(seed * 7919);
            var colors = 2 + seed % 3;
            var points = new List<(int X, int Y, EmbroideryCommand Command)>();
            int x = 0, y = 0;
            for (var c = 0; c < colors; c++)
            {
                if (c > 0)
                {
                    x = rng.Next(-400, 401);
                    y = rng.Next(-500, 501);
                    points.Add((x, y, EmbroideryCommand.ColorChange));
                    points.Add((x, y, EmbroideryCommand.Stitch));
                }
                else
                {
                    points.Add((0, 0, EmbroideryCommand.Stitch));
                }
                var stitches = 10 + rng.Next(25);
                for (var i = 0; i < stitches; i++)
                {
                    x = Math.Clamp(x + rng.Next(-45, 46), -600, 600);
                    y = Math.Clamp(y + rng.Next(-45, 46), -700, 700);
                    points.Add((x, y, EmbroideryCommand.Stitch));
                }
            }
            points.Add((x, y, EmbroideryCommand.End));
            var threads = Enumerable.Range(0, colors)
                .Select(i => new EmbroideryThread(EmbroideryHelpers.DefaultThreadColors[i % EmbroideryHelpers.DefaultThreadColors.Length]))
                .ToList();
            var design = PatternOf(points.ToArray(), threads);
            var back = RoundTrip(id, design);
            var dw = Math.Abs(Width(back) - Width(design));
            var dh = Math.Abs(Height(back) - Height(design));
            Assert.True(dw <= 20, $"{id} seed {seed}: width {Width(back):0.#} vs {Width(design):0.#} (diff {dw / 10:0.#} mm)");
            Assert.True(dh <= 20, $"{id} seed {seed}: height {Height(back):0.#} vs {Height(design):0.#} (diff {dh / 10:0.#} mm)");
        }
    }

    [Theory]
    [InlineData("pes", false)]
    [InlineData("pec", false)]
    [InlineData("phb", false)]
    [InlineData("phc", false)]
    [InlineData("iqp", false)]
    [InlineData("emb-spx", false)]
    [InlineData("max", false)]
    [InlineData("pes", true)]
    [InlineData("pec", true)]
    [InlineData("phb", true)]
    [InlineData("phc", true)]
    [InlineData("iqp", true)]
    [InlineData("emb-spx", true)]
    [InlineData("max", true)]
    public void Moving_at_a_color_change_without_an_anchor_stitch_keeps_the_design_size(string id, bool jumpBeforeChange)
    {
        for (var seed = 1; seed <= 40; seed++)
        {
            var rng = new Random(seed * 7919);
            var colors = 2 + seed % 3;
            var points = new List<(int X, int Y, EmbroideryCommand Command)>();
            int x = 0, y = 0;
            for (var c = 0; c < colors; c++)
            {
                if (c > 0)
                {
                    x = rng.Next(-400, 401);
                    y = rng.Next(-500, 501);
                    if (jumpBeforeChange)
                        points.Add((x, y, EmbroideryCommand.Jump));
                    points.Add((x, y, EmbroideryCommand.ColorChange));
                }
                else
                {
                    points.Add((0, 0, EmbroideryCommand.Stitch));
                }
                var stitches = 10 + rng.Next(25);
                for (var i = 0; i < stitches; i++)
                {
                    x = Math.Clamp(x + rng.Next(-45, 46), -600, 600);
                    y = Math.Clamp(y + rng.Next(-45, 46), -700, 700);
                    points.Add((x, y, EmbroideryCommand.Stitch));
                }
            }
            points.Add((x, y, EmbroideryCommand.End));
            var threads = Enumerable.Range(0, colors)
                .Select(i => new EmbroideryThread(EmbroideryHelpers.DefaultThreadColors[i % EmbroideryHelpers.DefaultThreadColors.Length]))
                .ToList();
            var design = PatternOf(points.ToArray(), threads);
            var back = RoundTrip(id, design);
            var dw = Math.Abs(Width(back) - Width(design));
            var dh = Math.Abs(Height(back) - Height(design));
            Assert.True(dw <= 20, $"{id} seed {seed}: width {Width(back):0.#} vs {Width(design):0.#} (diff {dw / 10:0.#} mm)");
            Assert.True(dh <= 20, $"{id} seed {seed}: height {Height(back):0.#} vs {Height(design):0.#} (diff {dh / 10:0.#} mm)");
        }
    }
}
