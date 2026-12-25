// VobSub subtitles (.idx with its .sub) read with OCR: which pictures of the .sub the index means and when they show, its
// languages and delays, and what is refused. The pairs are built here (SpuBuilder) and converted through Apple Vision's
// route with a stand-in recognizer; no Tesseract needed.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Ocr;
using Filee.Engines.Subtitles;
using ImageMagick;

namespace Filee.Engines.Tests;

/// <summary>Builds the .sub of a VobSub pair and says where each picture went.</summary>
internal sealed class VobSubBuilder
{
    private readonly List<byte> _pictures = [];

    public byte[] Pictures => [.. _pictures];

    /// <summary>
    /// Adds a caption of a word <paramref name="width"/> pixels wide, shown for 2 seconds, stamped <paramref name="clock"/>
    /// seconds, and returns its position.
    /// </summary>
    public int Add(int width, double clock, int track = 0, int chunk = 2000)
    {
        var position = _pictures.Count;
        var unit = SpuBuilder.Unit(SpuBuilder.Word(width, 20, 0), 100, 400, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        // Without the end code: more pictures follow.
        _pictures.AddRange(SpuBuilder.Stream([(TimeSpan.FromSeconds(clock), unit)], chunk, (byte)(0x20 + track))[..^4]);
        return position;
    }

    public const string Header = """
        # VobSub index file, v7 (do not modify this line!)
        size: 720x480
        palette: ffffff, 000000, 808080, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000, 000000
        langidx: 0

        """;

    public static string Entry(string time, int position) => $"timestamp: {time}, filepos: {position:x9}\n";
}

public class VobSubTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static ConverterCatalog Catalog() =>
        new([new VisionConverter(new WidthRecognizer(), new VisionFakes.Tesseract(false)), new SubtitleConverter()]);

    /// <summary>Writes the pair as film.idx and film.sub into a folder of its own.</summary>
    private (string Index, string Pictures) Write(string index, byte[] pictures)
    {
        var folder = fx.NewFolder();
        var pair = (Index: Path.Combine(folder, "film.idx"), Pictures: Path.Combine(folder, "film.sub"));
        File.WriteAllText(pair.Index, index);
        File.WriteAllBytes(pair.Pictures, pictures);
        return pair;
    }

    /// <summary>The captions of the pair as SRT, read in <paramref name="language"/>: their times and what the recognizer said.</summary>
    private async Task<List<(double Start, double End, string Text)>> ReadAsync(string index, byte[] pictures, string language = "eng")
    {
        var preset = new Preset { TargetFormat = "srt", Pdf = { OcrLanguage = language } };
        var job = await fx.ConvertAsync([Write(index, pictures).Index], preset, Catalog());
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return [.. SubtitleReader.Read("srt", File.ReadAllBytes(job.Outputs.Single())).Cues
            .Select(c => (Math.Round(c.Start.TotalSeconds, 1), Math.Round(c.End.TotalSeconds, 1), c.Text))];
    }

    [Fact]
    public async Task The_index_says_which_pictures_are_shown_and_when()
    {
        // The .sub has the clock of the disc, 50 minutes ahead of the rip.
        var pair = new VobSubBuilder();
        var first = pair.Add(40, 3001);
        var second = pair.Add(200, 3010, chunk: 60); // over several packets
        pair.Add(50, 3020); // deleted from the index
        var last = pair.Add(60, 3030);

        var index = VobSubBuilder.Header + "id: en, index: 0\n"
            + VobSubBuilder.Entry("00:00:01:000", first)
            + VobSubBuilder.Entry("00:00:10:000", second)
            + VobSubBuilder.Entry("00:00:10:040", second + 80) // the second packet of that picture
            + VobSubBuilder.Entry("00:00:30:000", last)
            + VobSubBuilder.Entry("00:00:40:000", pair.Pictures.Length) // past the end
            + VobSubBuilder.Entry("00:00:50:000", int.MaxValue);

        Assert.Equal([(1, 3, "40 en-US"), (10, 12, "200 en-US"), (30, 32, "60 en-US")], await ReadAsync(index, pair.Pictures));
    }

    [Fact]
    public async Task Each_language_has_its_own_pictures_and_delays()
    {
        var pair = new VobSubBuilder();
        int english = pair.Add(40, 1), french = pair.Add(60, 1, track: 1), english2 = pair.Add(44, 5), french2 = pair.Add(64, 5, track: 1);

        var index = VobSubBuilder.Header.ReplaceLineEndings("\r\n")
            + "id: en, index: 0\r\n" + VobSubBuilder.Entry("00:00:01:000", english) + "delay: 00:00:10:000\r\n"
            + VobSubBuilder.Entry("00:00:05:000", english2)
            + "id: fr, index: 1\r\ndelay: 00:01:00:500\r\ndelay: -00:00:00:500\r\n"
            + VobSubBuilder.Entry("00:00:01:000", french) + VobSubBuilder.Entry("00:00:05:000", french2)
            + "id: de, index: 2\r\n";

        Assert.Equal([(1, 3, "40 en-US"), (15, 17, "44 en-US")], await ReadAsync(index, pair.Pictures));
        Assert.Equal([(61, 63, "60 fr-FR"), (65, 67, "64 fr-FR")], await ReadAsync(index, pair.Pictures, "fra"));
        // German has no captions: the first language instead.
        Assert.Equal("40 en-US", (await ReadAsync(index, pair.Pictures, "deu"))[0].Text);
    }

    [Fact]
    public async Task Broken_lines_are_passed_over_and_no_caption_starts_before_the_film()
    {
        var pair = new VobSubBuilder();
        var index = VobSubBuilder.Header + "id: --, index: 0\ntimestamp: 00:00\ntimestamp: x, filepos: 0\ndelay: soon\ndelay: -00:01:00:000\n"
            + VobSubBuilder.Entry("00:00:01:000", pair.Add(40, 1));

        Assert.Equal([(0, 2, "40 en-US")], await ReadAsync(index, pair.Pictures));
    }

    /// <summary>A pair with an English and a French caption.</summary>
    private (string Index, string Pictures) WriteTwoLanguages()
    {
        var pair = new VobSubBuilder();
        int english = pair.Add(40, 3001), french = pair.Add(60, 3001, track: 1);
        return Write(VobSubBuilder.Header + "id: en, index: 0\n" + VobSubBuilder.Entry("00:00:01:000", english)
            + "id: fr, index: 1\n" + VobSubBuilder.Entry("00:00:02:000", french), pair.Pictures);
    }

    [Fact]
    public async Task A_pair_becomes_a_subtitle_file_for_each_language_asked_for()
    {
        var (index, pictures) = WriteTwoLanguages();

        // Both files selected, as they lie in the folder: one conversion.
        var both = await fx.ConvertAsync([index, pictures], new Preset { TargetFormat = "srt", Pdf = { OcrLanguage = "eng+fra" } }, Catalog());

        Assert.True(both.State == JobState.Completed, string.Join("; ", both.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal(["film.en.srt", "film.fr.srt"], both.Outputs.Select(o => Path.GetFileName(o)!));
        var cues = both.Outputs.Select(o => SubtitleReader.Read("srt", File.ReadAllBytes(o)).Cues.Single()).ToList();
        Assert.Equal([("40 en-US", 1.0), ("60 fr-FR", 2.0)], cues.Select(c => (c.Text, c.Start.TotalSeconds)));
    }

    [Fact]
    public async Task Overwriting_with_micro_dvd_leaves_the_pictures_alone()
    {
        var (index, pictures) = WriteTwoLanguages();
        var before = File.ReadAllBytes(pictures);

        var job = await fx.ConvertAsync([index], new Preset { TargetFormat = "sub", Output = { Conflict = ConflictPolicy.Overwrite } }, Catalog());

        Assert.Equal("film (2).sub", Path.GetFileName(job.Outputs.Single()));
        Assert.Contains("40 en-US", File.ReadAllText(job.Outputs.Single()));
        Assert.Equal(before, File.ReadAllBytes(pictures));
    }

    [Fact]
    public async Task What_is_no_pair_is_refused_with_what_to_do()
    {
        var (index, pictures) = WriteTwoLanguages();
        async Task<FileResult> ConvertAsync(string path) =>
            (await fx.ConvertAsync([path], new Preset { TargetFormat = "txt" }, Catalog())).Files.Single();

        Assert.Contains("Convert the .idx file", (await ConvertAsync(pictures)).ErrorDetail);

        // A MicroDVD subtitle in the place of the pictures.
        File.WriteAllText(pictures, "{1}{1}25\n{25}{50}Hello\n");
        Assert.Equal("error.idx_no_captions", (await ConvertAsync(index)).ErrorKey);
        Assert.Equal(FileState.Done, (await ConvertAsync(pictures)).State);

        File.Delete(pictures);
        Assert.Equal("error.idx_no_sub", (await ConvertAsync(index)).ErrorKey);
        // Another program's .idx: a Git pack index.
        File.WriteAllBytes(index, [0xFF, 0x74, 0x4F, 0x63, 0, 0, 0, 2]);
        Assert.Equal("error.idx_no_captions", (await ConvertAsync(index)).ErrorKey);
    }

    /// <summary>"Reads" the width of the caption and the main language it was asked to read in.</summary>
    private sealed class WidthRecognizer : ITextRecognizer
    {
        public bool IsAvailable => true;
        public IReadOnlyCollection<string> Languages => ["en-US", "fr-FR", "de-DE"];

        public IReadOnlyList<OcrLine> Recognize(string picture, IReadOnlyList<string> languages, CancellationToken cancellationToken)
        {
            using var info = new MagickImage();
            info.Ping(picture);
            // Prepared for OCR: 16 pixels of padding on each side, doubled in size.
            return [OcrLine.Estimate($"{info.Width / 2 - SubtitleOcr.Padding * 2} {languages[0]}", 0.1, 0.5, 0.8, 0.1)];
        }
    }
}
