// DVD subtitles read with OCR (.iso → SRT / TXT): subpicture units decoded from an MPEG program stream built here (the
// form FFmpeg copies a DVD subtitle track into), their times, places and colours; the palette and tracks from ffprobe;
// which tracks are read and how their files are named; and the captions through SubtitleOcr with a stand-in recognizer.
// No FFmpeg or Tesseract needed.

using System.Buffers.Binary;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Media;
using Filee.Engines.Ocr;
using Filee.Engines.Subtitles;

namespace Filee.Engines.Tests;

/// <summary>Builds DVD subpicture units (SPU) and wraps them in an MPEG-2 program stream, as FFmpeg's vob muxer does.</summary>
internal static class SpuBuilder
{
    /// <summary>
    /// One subpicture unit: <paramref name="pixels"/> (values 0–3, row by row) at (<paramref name="x"/>, <paramref name="y"/>),
    /// shown <paramref name="startDelay"/> after its time stamp and hidden at <paramref name="stopDelay"/> (none: no stop
    /// command). Pixel values take palette entries <paramref name="colors"/> and transparencies <paramref name="alphas"/>
    /// (both for values 0, 1, 2, 3).
    /// </summary>
    public static byte[] Unit(int[,] pixels, int x, int y, (byte, byte, byte, byte) colors, (byte, byte, byte, byte) alphas,
        TimeSpan startDelay, TimeSpan? stopDelay)
    {
        int height = pixels.GetLength(0), width = pixels.GetLength(1);
        var top = Field(pixels, 0);
        var bottom = Field(pixels, 1);
        var data = new List<byte> { 0, 0, 0, 0 };
        data.AddRange(top);
        data.AddRange(bottom);
        var control = data.Count;
        var stopAt = control + 4 + 3 + 3 + 7 + 5 + 1 + 1;
        // First sequence: colours, contrast, area, field offsets, start.
        Add16(data, Delay(startDelay));
        Add16(data, stopDelay is null ? control : stopAt);
        data.AddRange([0x03, (byte)(colors.Item4 << 4 | colors.Item3), (byte)(colors.Item2 << 4 | colors.Item1)]);
        data.AddRange([0x04, (byte)(alphas.Item4 << 4 | alphas.Item3), (byte)(alphas.Item2 << 4 | alphas.Item1)]);
        int x2 = x + width - 1, y2 = y + height - 1;
        data.AddRange([0x05, (byte)(x >> 4), (byte)((x & 0x0F) << 4 | x2 >> 8), (byte)x2, (byte)(y >> 4), (byte)((y & 0x0F) << 4 | y2 >> 8), (byte)y2]);
        data.Add(0x06);
        Add16(data, 4);
        Add16(data, 4 + top.Count);
        data.Add(0x01);
        data.Add(0xFF);
        if (stopDelay is { } stop)
        {
            Add16(data, Delay(stop));
            Add16(data, stopAt);
            data.Add(0x02);
            data.Add(0xFF);
        }
        var unit = data.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(unit, (ushort)unit.Length);
        BinaryPrimitives.WriteUInt16BigEndian(unit.AsSpan(2), (ushort)control);
        return unit;
    }

    private static int Delay(TimeSpan delay) => (int)Math.Round(delay.TotalSeconds * 90_000 / 1024);

    private static void Add16(List<byte> data, int value) => data.AddRange([(byte)(value >> 8), (byte)value]);

    /// <summary>The run-length coded lines of one field (0: even lines, 1: odd), each padded to a byte.</summary>
    private static List<byte> Field(int[,] pixels, int parity)
    {
        var nibbles = new List<int>();
        int height = pixels.GetLength(0), width = pixels.GetLength(1);
        for (var y = parity; y < height; y += 2)
        {
            var x = 0;
            while (x < width)
            {
                var value = pixels[y, x];
                var run = 1;
                while (x + run < width && pixels[y, x + run] == value && run < 255)
                    run++;
                // The rest of the line in one code (a run of 0).
                var code = x + run == width && run > 3 ? value : run << 2 | value;
                var length = x + run == width && run > 3 ? 4 : run < 4 ? 1 : run < 16 ? 2 : run < 64 ? 3 : 4;
                for (var i = length - 1; i >= 0; i--)
                    nibbles.Add(code >> (i * 4) & 0x0F);
                x += run;
            }
            if (nibbles.Count % 2 == 1)
                nibbles.Add(0);
        }
        var bytes = new List<byte>();
        for (var i = 0; i < nibbles.Count; i += 2)
            bytes.Add((byte)(nibbles[i] << 4 | nibbles[i + 1]));
        return bytes;
    }

    /// <summary>
    /// A program stream of <paramref name="units"/> on sub-stream <paramref name="stream"/>, each cut into packets of at
    /// most <paramref name="chunk"/> bytes, the first one time-stamped.
    /// </summary>
    public static byte[] Stream(IEnumerable<(TimeSpan Pts, byte[] Unit)> units, int chunk = 2000, byte stream = 0x20)
    {
        var output = new List<byte>();
        foreach (var (time, unit) in units)
        {
            var pts = (long)Math.Round(time.TotalSeconds * 90_000);
            for (var at = 0; at < unit.Length; at += chunk)
            {
                // MPEG-2 pack header, no stuffing.
                output.AddRange([0, 0, 1, 0xBA, 0x44, 0, 4, 0, 4, 1, 1, 0x89, 0xC3, 0xF8]);
                var piece = unit.AsSpan(at, Math.Min(chunk, unit.Length - at));
                byte[] header = at == 0
                    ? [0x81, 0x80, 5, (byte)(0x21 | (pts >> 29) & 0x0E), (byte)(pts >> 22), (byte)((pts >> 14) & 0xFE | 1),
                       (byte)(pts >> 7), (byte)((pts << 1) & 0xFE | 1)]
                    : [0x81, 0x00, 0];
                var length = header.Length + 1 + piece.Length;
                output.AddRange([0, 0, 1, 0xBD, (byte)(length >> 8), (byte)length]);
                output.AddRange(header);
                output.Add(stream);
                output.AddRange(piece.ToArray());
            }
        }
        output.AddRange([0, 0, 1, 0xB9]);
        return [.. output];
    }

    /// <summary>A white word on a black outline: value 1 inside, 2 around it, 0 (transparent) elsewhere.</summary>
    public static int[,] Word(int width, int height, int margin)
    {
        var pixels = new int[height, width];
        for (var y = margin; y < height - margin; y++)
        {
            for (var x = margin; x < width - margin; x++)
                pixels[y, x] = y == margin || y == height - margin - 1 || x == margin || x == width - margin - 1 ? 2 : 1;
        }
        return pixels;
    }

    /// <summary>The usual DVD palette use: entry 0 white, 1 black; text (value 1) white on a black outline (value 2).</summary>
    public static readonly uint[] Palette = [0xFFFFFF, 0x000000, 0x808080, .. Enumerable.Repeat(0x000000u, 13)];

    public static readonly (byte, byte, byte, byte) Colors = (1, 0, 1, 2);
    public static readonly (byte, byte, byte, byte) Opaque = (0, 15, 15, 8);
}

public class DvdSubtitleTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly TimeSpan Two = TimeSpan.FromSeconds(2);

    private static List<PgsCaption> Read(byte[] stream, IReadOnlyList<uint>? palette = null) =>
        [.. DvdSubtitleReader.Read(stream, palette ?? SpuBuilder.Palette)];

    [Fact]
    public void A_subpicture_becomes_a_timed_caption_cut_to_its_text()
    {
        // 60 × 20 at (330, 500), the word 2 pixels in from every side; shown 0.1 s after its stamp, hidden 3 s later.
        var unit = SpuBuilder.Unit(SpuBuilder.Word(60, 20, 2), 330, 500, SpuBuilder.Colors, SpuBuilder.Opaque,
            TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(3.1));

        var caption = Assert.Single(Read(SpuBuilder.Stream([(Two, unit)])));

        // Delays count in 1024ths of 90 kHz: about a hundredth of a second.
        Assert.Equal(2.1, caption.Start.TotalSeconds, 1);
        Assert.Equal(5.1, caption.End.TotalSeconds, 1);
        var bitmap = Assert.Single(caption.Objects);
        Assert.Equal((332, 502, 56, 16), (bitmap.X, bitmap.Y, bitmap.Width, bitmap.Height));
        // The outline (value 2) is black and opaque, the inside (value 1) white and opaque.
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, bitmap.Rgba[..4]);
        var inside = (5 * bitmap.Width + 5) * 4;
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, bitmap.Rgba[inside..(inside + 4)]);
    }

    [Fact]
    public void Both_fields_and_every_run_length_code_decode_in_place()
    {
        // Rows of different runs: 1–3 (one nibble), 4–15 (two), 16–63 (three), 64–255 (four), and the rest of a line.
        var pixels = new int[6, 300];
        int[][] runs = [[1, 2, 3, 294], [5, 15, 280], [20, 63, 217], [64, 200, 36], [100, 200], [7, 293]];
        for (var y = 0; y < 6; y++)
        {
            var x = 0;
            for (var r = 0; r < runs[y].Length; r++)
            {
                for (var k = 0; k < runs[y][r]; k++)
                    pixels[y, x++] = (r + y) % 3 + 1;
            }
        }
        var unit = SpuBuilder.Unit(pixels, 0, 0, (0, 1, 2, 3), (15, 15, 15, 15), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        uint[] palette = [0x000000, 0x0000FF, 0x00FF00, 0xFF0000, .. Enumerable.Repeat(0u, 12)];

        var bitmap = Assert.Single(Assert.Single(Read(SpuBuilder.Stream([(Two, unit)]), palette)).Objects);

        Assert.Equal((300, 6), (bitmap.Width, bitmap.Height));
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 300; x++)
            {
                var color = palette[pixels[y, x]];
                var d = (y * 300 + x) * 4;
                Assert.True((bitmap.Rgba[d], bitmap.Rgba[d + 1], bitmap.Rgba[d + 2]) == ((byte)(color >> 16), (byte)(color >> 8), (byte)color),
                    $"pixel {x},{y}");
            }
        }
    }

    [Fact]
    public void A_unit_cut_over_packets_is_put_back_together_and_other_streams_are_left_out()
    {
        var unit = SpuBuilder.Unit(SpuBuilder.Word(200, 40, 1), 100, 450, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero,
            TimeSpan.FromSeconds(2));
        Assert.True(unit.Length > 150);
        var other = SpuBuilder.Unit(SpuBuilder.Word(20, 10, 1), 0, 0, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero,
            TimeSpan.FromSeconds(1));
        byte[] stream = [.. SpuBuilder.Stream([(Two, unit)], chunk: 50), .. SpuBuilder.Stream([(Two, other)], stream: 0x21)];

        var caption = Assert.Single(Read(stream));
        Assert.Equal((198, 38), (caption.Objects[0].Width, caption.Objects[0].Height));
    }

    [Fact]
    public void A_caption_without_stop_ends_at_the_next_one_and_an_overlap_is_cut()
    {
        var word = SpuBuilder.Word(30, 10, 1);
        var open = SpuBuilder.Unit(word, 10, 10, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, null);
        var tooLong = SpuBuilder.Unit(word, 10, 10, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        var last = SpuBuilder.Unit(word, 10, 10, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, null);

        var captions = Read(SpuBuilder.Stream([(Two, open), (TimeSpan.FromSeconds(3), tooLong), (TimeSpan.FromSeconds(6), last)]));

        Assert.Equal([(2.0, 3.0), (3.0, 6.0), (6.0, 6.0 + DvdSubtitleReader.DefaultDuration.TotalSeconds)],
            captions.Select(c => (Math.Round(c.Start.TotalSeconds, 2), Math.Round(c.End.TotalSeconds, 2))));
    }

    [Fact]
    public void Clears_and_damaged_units_are_left_out_without_failing()
    {
        var word = SpuBuilder.Word(30, 10, 1);
        // Every value transparent: a subpicture that only clears the screen.
        var clear = SpuBuilder.Unit(word, 10, 10, SpuBuilder.Colors, (0, 0, 0, 0), TimeSpan.Zero, null);
        var damaged = SpuBuilder.Unit(word, 10, 10, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, null);
        BinaryPrimitives.WriteUInt16BigEndian(damaged.AsSpan(2), (ushort)(damaged.Length + 100));
        var good = SpuBuilder.Unit(word, 10, 10, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        byte[] garbage = [0, 0, 1, 0xBD, 0xFF, 0xFF, 1, 2, 3];

        var captions = Read([.. SpuBuilder.Stream([(Two, clear), (TimeSpan.FromSeconds(3), damaged), (TimeSpan.FromSeconds(4), good)]), .. garbage]);

        Assert.Equal(4.0, Assert.Single(captions).Start.TotalSeconds, 2);
        Assert.Empty(Read([]));
        Assert.Empty(Read(garbage));
    }

    [Fact]
    public void Without_a_palette_the_text_is_white_on_a_black_outline()
    {
        var unit = SpuBuilder.Unit(SpuBuilder.Word(20, 10, 0), 0, 0, (9, 9, 9, 9), SpuBuilder.Opaque, TimeSpan.Zero, TimeSpan.FromSeconds(1));

        var bitmap = Read(SpuBuilder.Stream([(Two, unit)]), []).Single().Objects.Single();

        Assert.Equal(new byte[] { 0, 0, 0, 255 }, bitmap.Rgba[..4]);
        var inside = (5 * bitmap.Width + 5) * 4;
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, bitmap.Rgba[inside..(inside + 4)]);
    }

    /// <summary>What ffprobe prints for the subtitle track of a DVD title read by the dvdvideo demuxer (-show_data).</summary>
    private const string Probe = """
        {
            "streams": [
                {
                    "index": 3,
                    "codec_name": "dvd_subtitle",
                    "codec_type": "subtitle",
                    "extradata": "\n00000000: 7061 6c65 7474 653a 2066 6566 6566 652c  palette: fefefe,\n00000010: 2030 3030 3030 302c 2030 3030 3030 302c   000000, 000000,\n00000020: 2030 3030 3030 302c 2030 3030 3030 302c   000000, 000000,\n00000030: 2030 3030 3030 302c 2030 3030 3030 302c   000000, 000000,\n00000040: 2030 3030 3030 302c 2030 3030 3030 302c   000000, 000000,\n00000050: 2030 3030 3030 302c 2030 3030 3030 302c   000000, 000000,\n00000060: 2030 3030 3030 302c 2030 3030 3030 302c   000000, 000000,\n00000070: 2030 3030 3030 302c 2030 3030 3030 302c   000000, 000000,\n00000080: 2030 3030 3030 300a                       000000.\n",
                    "extradata_size": 136,
                    "tags": { "language": "eng" }
                },
                { "index": 4, "codec_name": "dvd_subtitle", "codec_type": "subtitle", "tags": { "language": "fre" } },
                { "index": 5, "codec_name": "dvb_subtitle", "codec_type": "subtitle" }
            ],
            "format": { "duration": "180.000000" }
        }
        """;

    [Fact]
    public void The_tracks_and_the_palette_come_from_ffprobe()
    {
        var (tracks, length) = DvdSubtitles.Parse(Probe);

        Assert.Equal(TimeSpan.FromMinutes(3), length);
        Assert.Equal([3, 4], tracks.Select(t => t.Index));
        Assert.Equal(["eng", "fre"], tracks.Select(t => t.Language));
        Assert.Equal(16, tracks[0].Palette.Count);
        Assert.Equal(0xFEFEFEu, tracks[0].Palette[0]);
        Assert.All(tracks[0].Palette.Skip(1), c => Assert.Equal(0u, c));
        // No extradata: no palette, the reader's usual layout instead.
        Assert.Empty(tracks[1].Palette);
        Assert.Empty(DvdSubtitles.Palette("size: 720x576\n"));
    }

    [Theory]
    [InlineData("fre", "fra")]
    [InlineData("fra", "fra")]
    [InlineData("fr", "fra")]
    [InlineData("ger", "deu")]
    [InlineData("ENG", "eng")]
    [InlineData("und", null)]
    [InlineData(null, null)]
    [InlineData("xx", null)]
    public void A_track_is_read_in_its_own_language(string? language, string? ocr) =>
        Assert.Equal(ocr, DvdSubtitles.OcrLanguageOf(language));

    [Fact]
    public void Without_a_choice_the_tracks_in_the_ocr_language_are_read_or_else_the_first()
    {
        string?[] languages = ["eng", "fre", null, "fre"];

        Assert.Equal([1, 3], DvdSubtitles.Preselected(languages, ["fra"]));
        Assert.Equal([0, 1, 3], DvdSubtitles.Preselected(languages, ["eng", "fra"]));
        Assert.Equal([0], DvdSubtitles.Preselected(languages, ["deu"]));
        Assert.Empty(DvdSubtitles.Preselected([], ["eng"]));

        DvdSubtitles.Track[] tracks = [new(3, "eng", []), new(4, "fre", []), new(5, null, [])];
        Assert.Equal([4], DvdSubtitles.Chosen(tracks, null, ["fra"]).Select(t => t.Index));
        // The window's choice wins, even a track the preset's language wouldn't pick.
        Assert.Equal([3, 5], DvdSubtitles.Chosen(tracks, new DvdChoice(2, [], [3, 5]), ["fra"]).Select(t => t.Index));
        Assert.Empty(DvdSubtitles.Chosen(tracks, new DvdChoice(2, [0], []), ["fra"]));
    }

    [Fact]
    public void Several_tracks_are_named_by_language()
    {
        Assert.Equal([null], DvdSubtitles.Suffixes([new(3, "eng", [])]));
        Assert.Equal([".eng", ".fre"], DvdSubtitles.Suffixes([new(3, "eng", []), new(4, "FRE", [])]));
        Assert.Equal([".fre1", ".eng", ".fre2", ".track1", ".track2"],
            DvdSubtitles.Suffixes([new(3, "fre", []), new(4, "eng", []), new(5, "fre", []), new(6, null, []), new(7, "und", [])]));
    }

    [Fact]
    public void Ffmpeg_copies_every_track_in_one_read_of_the_title_with_its_own_times()
    {
        var input = MediaInput.DvdVideo(@"D:\DVD\film.iso", 2);
        DvdSubtitles.Track[] tracks = [new(3, "eng", []), new(5, "fre", [])];

        var arguments = MediaInput.Arguments(DvdSubtitles.ExtractArguments(input, tracks, ["a.vob", "b.vob"]));

        var joined = string.Join(' ', arguments);
        Assert.Contains(@"-f dvdvideo -title 2 -i D:\DVD\film.iso", joined);
        Assert.Contains("-map 0:3 -c copy -f vob -muxpreload 0 -muxdelay 0 a.vob", joined);
        Assert.Contains("-map 0:5 -c copy -f vob -muxpreload 0 -muxdelay 0 b.vob", joined);
        Assert.Single(arguments, a => a == "-i");
    }

    [Fact]
    public void Only_a_dvd_image_itself_becomes_subtitles()
    {
        // BIN/CUE becomes an ISO as well: without the limit every .cue was offered SRT, by way of a whole disc image.
        Assert.Equal(["iso"], new TesseractConverter().Edges.Single(e => e is { From: "iso", To: "srt" }).Sources!);
        Assert.Equal(["iso"], new VisionConverter().Edges.Single(e => e is { From: "iso", To: "srt" }).Sources!);
        // A DVD folder's IFO (#2192) the same way: only the one dropped.
        Assert.Equal(["ifo"], new TesseractConverter().Edges.Single(e => e is { From: "ifo", To: "srt" }).Sources!);
        Assert.Equal(["ifo"], new VisionConverter().Edges.Single(e => e is { From: "ifo", To: "srt" }).Sources!);
        Assert.Contains(new TesseractConverter().Edges, e => e is { From: "ifo", To: "txt", DirectOnly: true });

        var planner = fx.Catalog.CreatePlanner(fx.Catalog.All.Select(c => c.Id).ToArray());
        Assert.NotNull(planner.Plan("cue", "iso"));
        Assert.NotNull(planner.Plan("iso", "ass"));
        Assert.NotNull(planner.Plan("ifo", "ass"));
        Assert.NotNull(planner.Plan("ifo", "txt"));
        Assert.Null(planner.Plan("cue", "srt"));
        Assert.Null(planner.Plan("cue", "ass"));
    }

    [Fact]
    public async Task Dvd_captions_become_an_srt_with_their_times_through_the_ocr_pipeline()
    {
        var folder = fx.NewFolder();
        var word = SpuBuilder.Word(60, 20, 2);
        var stream = SpuBuilder.Stream([
            (TimeSpan.FromSeconds(2), SpuBuilder.Unit(word, 100, 500, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, TimeSpan.FromSeconds(3))),
            (TimeSpan.FromSeconds(8), SpuBuilder.Unit(word, 100, 500, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, TimeSpan.FromSeconds(4))),
            (TimeSpan.FromSeconds(20), SpuBuilder.Unit(word, 100, 500, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, TimeSpan.FromSeconds(1))),
        ]);
        var output = Path.Combine(folder, "film.fre.srt");
        var step = new ConversionStep(Path.Combine(folder, "film.iso"), "iso", "srt", new Preset { TargetFormat = "srt" },
            new SuffixRecorder(output), folder);
        string[] texts = ["Bonjour", "Les éléphants volent", "   "];

        var written = await SubtitleOcr.ConvertCaptionsAsync(step, DvdSubtitleReader.Read(stream, SpuBuilder.Palette, TestContext.Current.CancellationToken), null, ".fre",
            (_, names, onDone, _) =>
            {
                onDone(names.Count);
                return Task.FromResult<IReadOnlyList<string>>([.. texts.Take(names.Count)]);
            }, null, TestContext.Current.CancellationToken);

        Assert.Equal([output], written);
        Assert.Equal(".fre", ((SuffixRecorder)step.Output).Suffix);
        var cues = SubtitleReader.Read("srt", await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken)).Cues;
        // The third caption read nothing: left out.
        Assert.Equal([("Bonjour", 2.0, 5.0), ("Les éléphants volent", 8.0, 12.0)],
            cues.Select(c => (c.Text, Math.Round(c.Start.TotalSeconds, 1), Math.Round(c.End.TotalSeconds, 1))));

        // Pictures with no text at all: nothing written, so the track is left out.
        var none = await SubtitleOcr.ConvertCaptionsAsync(step with { Output = new SuffixRecorder(Path.Combine(folder, "none.srt")) },
            DvdSubtitleReader.Read(stream, SpuBuilder.Palette, TestContext.Current.CancellationToken), null, null,
            (_, names, _, _) => Task.FromResult<IReadOnlyList<string>>([.. names.Select(_ => "")]), null, TestContext.Current.CancellationToken);
        Assert.Null(none);
    }

    /// <summary>Gives one path and remembers the suffix it was asked for.</summary>
    private sealed class SuffixRecorder(string path) : IOutputAllocator
    {
        public string? Suffix { get; private set; }

        public string? Allocate(string extension, string? suffix = null)
        {
            Suffix = suffix;
            return path;
        }
    }
}
