// A video's picture subtitles read with OCR into SRT (VideoSubtitleOcr): which track is read, FFmpeg's copy of a Blu-ray
// track, and real FFmpeg runs on MKVs made here with a PGS track and a DVD subtitle track, read with a stand-in
// recognizer; with Tesseract installed, the whole video → SRT conversion.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;
using Filee.Engines.Ocr;
using Filee.Engines.Subtitles;

namespace Filee.Engines.Tests;

public class VideoSubtitleOcrTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly (string Ffmpeg, string Ffprobe)? Tools = FfmpegConverter.Locate();

    private static MediaInfo With(params SubtitleStreamInfo[] subtitles) => new(TimeSpan.FromMinutes(1), null, null, null, subtitles);

    [Fact]
    public void The_track_in_the_ocr_language_is_read_or_else_the_first_picture_track()
    {
        var info = With(new SubtitleStreamInfo(2, "dvb_subtitle", "fre"), new(3, "hdmv_pgs_subtitle", "eng"), new(4, "hdmv_pgs_subtitle", "fre"),
            new(5, "dvd_subtitle", "ger"));

        Assert.Equal(4, VideoSubtitleOcr.TrackFor(info, ["fra"])?.Index);
        Assert.Equal(5, VideoSubtitleOcr.TrackFor(info, ["deu"])?.Index);
        // No track in the preset's language: the first Filee reads (DVB has no reader).
        Assert.Equal(3, VideoSubtitleOcr.TrackFor(info, ["kor"])?.Index);
        Assert.Null(VideoSubtitleOcr.TrackFor(With(new SubtitleStreamInfo(2, "dvb_subtitle", "eng")), ["eng"]));
        Assert.Null(VideoSubtitleOcr.TrackFor(With(), ["eng"]));
    }

    [Fact]
    public void Only_a_video_without_text_subtitles_is_read_with_ocr()
    {
        Assert.False(MediaEncoding.HasTextSubtitles(With(new SubtitleStreamInfo(2, "hdmv_pgs_subtitle", "eng"), new(3, "dvd_subtitle", null))));
        // A text track is taken out as it is, as before.
        Assert.True(MediaEncoding.HasTextSubtitles(With(new SubtitleStreamInfo(2, "hdmv_pgs_subtitle", "eng"), new(3, "subrip", "eng"))));
    }

    [Fact]
    public void Ffmpeg_copies_the_blu_ray_track_as_it_is()
    {
        var arguments = VideoSubtitleOcr.PgsArguments("film.mkv", 3, "t.sup");
        Assert.Equal("-i film.mkv -map 0:3 -c copy -f sup t.sup", string.Join(' ', arguments.SkipWhile(a => a != "-i")));
    }

    [Fact]
    public async Task A_blu_ray_track_of_an_mkv_becomes_an_srt_with_its_times()
    {
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed.");
        var folder = fx.NewFolder();
        var sup = Path.Combine(folder, "track.sup");
        var bitmap = PgsBuilder.RenderTextBitmap("Hello world");
        await File.WriteAllBytesAsync(sup, new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette, [(1, bitmap.Width, bitmap.Height, bitmap.Indices, 0)],
                [(1, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(3))
            .AddDisplaySet(TimeSpan.FromSeconds(4), 0x80, 0, PgsBuilder.DefaultPalette, [(2, bitmap.Width, bitmap.Height, bitmap.Indices, 0)],
                [(2, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(6))
            .ToArray(), TestContext.Current.CancellationToken);
        var mkv = await MuxAsync(folder, sup, "eng");

        var (cues, recognizedIn) = await ReadAsync(folder, mkv, ["First line", "Second line"]);

        Assert.Equal([("First line", 1.0, 3.0), ("Second line", 4.0, 6.0)], cues);
        Assert.Equal("eng", recognizedIn);
    }

    [Fact]
    public async Task A_dvd_track_of_an_mkv_becomes_an_srt_with_its_times()
    {
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed.");
        var folder = fx.NewFolder();
        var vob = Path.Combine(folder, "track.vob");
        var word = SpuBuilder.Word(60, 20, 2);
        await File.WriteAllBytesAsync(vob, SpuBuilder.Stream([
            (TimeSpan.FromSeconds(2), SpuBuilder.Unit(word, 100, 400, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, TimeSpan.FromSeconds(3))),
            (TimeSpan.FromSeconds(8), SpuBuilder.Unit(word, 100, 400, SpuBuilder.Colors, SpuBuilder.Opaque, TimeSpan.Zero, TimeSpan.FromSeconds(4))),
        ]), TestContext.Current.CancellationToken);
        var mkv = await MuxAsync(folder, vob, "fre");

        var (cues, recognizedIn) = await ReadAsync(folder, mkv, ["Bonjour", "Au revoir"]);

        Assert.Equal([("Bonjour", 2.0, 5.0), ("Au revoir", 8.0, 12.0)], cues);
        Assert.Equal("fre", recognizedIn);
    }

    [Fact]
    public async Task With_tesseract_a_blu_ray_rip_converts_to_srt()
    {
        Assert.SkipUnless(Tools is not null && TesseractConverter.Locate() is not null && !new VisionConverter().GetStatus().IsAvailable,
            "FFmpeg or Tesseract is not installed, or Apple Vision reads instead.");
        var folder = fx.NewFolder();
        var sup = Path.Combine(folder, "track.sup");
        var bitmap = PgsBuilder.RenderTextBitmap("Hello world");
        await File.WriteAllBytesAsync(sup, new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette, [(1, bitmap.Width, bitmap.Height, bitmap.Indices, 0)],
                [(1, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(3))
            .ToArray(), TestContext.Current.CancellationToken);
        var mkv = await MuxAsync(folder, sup, "eng");

        var job = await fx.ConvertAsync([mkv], new Preset { TargetFormat = "srt", Pdf = { OcrLanguage = "eng" } });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var cue = Assert.Single(SubtitleReader.Read("srt", await File.ReadAllBytesAsync(job.Outputs.Single(), TestContext.Current.CancellationToken)).Cues);
        // Some Tesseract builds read the first letter wrong ("liollo world"), as in PgsTests.
        Assert.Contains("world", cue.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TimeSpan.FromSeconds(1), cue.Start);
    }

    /// <summary>A 10-second MKV with a black video and <paramref name="subtitles"/> as its one subtitle track.</summary>
    private static async Task<string> MuxAsync(string folder, string subtitles, string language)
    {
        var mkv = Path.Combine(folder, "film.mkv");
        var result = await ProcessRunner.RunAsync(Tools!.Value.Ffmpeg,
            // The subtitles keep their own times (-copyts): the first caption doesn't start the file.
            [.. MediaEncoding.Common, "-copyts", "-f", "lavfi", "-i", "color=black:s=1920x1080:d=10", "-i", subtitles,
             "-map", "0:v", "-map", "1:s", "-c:v", "mpeg2video", "-c:s", "copy", "-metadata:s:s:0", $"language={language}", mkv],
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return mkv;
    }

    /// <summary>Reads the MKV's picture track into an SRT, each caption read as the next of <paramref name="texts"/>.</summary>
    private static async Task<(List<(string Text, double Start, double End)> Cues, string? Language)> ReadAsync(string folder, string mkv,
        string[] texts)
    {
        var (ffmpeg, ffprobe) = Tools!.Value;
        var info = await MediaInfo.ProbeAsync(ffprobe, mkv, TestContext.Current.CancellationToken);
        Assert.False(MediaEncoding.HasTextSubtitles(info));
        var track = VideoSubtitleOcr.TrackFor(info, ["eng"]);
        Assert.NotNull(track);
        var output = Path.Combine(folder, "film.srt");
        var step = new ConversionStep(mkv, "mkv", "srt", new Preset { TargetFormat = "srt" }, new OneOutput(output), folder);
        string? language = null;

        var written = await VideoSubtitleOcr.ConvertAsync(ffmpeg, ffprobe, step, mkv, track, info.Duration ?? TimeSpan.Zero, (track, _) =>
        {
            language = track;
            return Task.FromResult<Recognizer>((_, names, onDone, _) =>
            {
                onDone(names.Count);
                return Task.FromResult<IReadOnlyList<string>>([.. texts.Take(names.Count)]);
            });
        }, null, TestContext.Current.CancellationToken);

        Assert.Equal([output], written);
        var cues = SubtitleReader.Read("srt", await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken)).Cues
            .Select(c => (c.Text, Math.Round(c.Start.TotalSeconds, 1), Math.Round(c.End.TotalSeconds, 1))).ToList();
        return (cues, language);
    }

    private sealed class OneOutput(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }
}
