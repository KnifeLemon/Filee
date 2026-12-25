// A video's picture subtitles read with OCR (VideoSubtitleOcr), into SRT or as text tracks of an MP4, MOV or WebM: which
// tracks are read, FFmpeg's copy of them and the tracks added, and real FFmpeg runs on MKVs made here with a PGS track
// and a DVD subtitle track, read with a stand-in recognizer; with Tesseract installed, the whole conversions.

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
    public void Ffmpeg_copies_every_track_as_it_is_in_one_read()
    {
        var arguments = VideoSubtitleOcr.ExtractArguments("film.mkv", [new(3, "hdmv_pgs_subtitle", "eng"), new(5, "dvd_subtitle", "fre")],
            ["a.sup", "b.vob"]);
        Assert.Equal("-i film.mkv -map 0:3 -c copy -f sup a.sup -map 0:5 -c copy -f vob -muxpreload 0 -muxdelay 0 b.vob",
            string.Join(' ', arguments.SkipWhile(a => a != "-i")));
    }

    [Fact]
    public void A_video_target_reads_the_tracks_in_the_ocr_language_or_else_the_first_or_all_those_chosen()
    {
        var info = With(new SubtitleStreamInfo(2, "subrip", "eng"), new(3, "hdmv_pgs_subtitle", "eng"), new(4, "hdmv_pgs_subtitle", "fre"),
            new(5, "dvd_subtitle", "fre"), new(6, "dvb_subtitle", "fre"));

        Assert.Equal([4, 5], VideoSubtitleOcr.TracksToRead(info, all: false, ["fra"]).Select(t => t.Index));
        Assert.Equal([3], VideoSubtitleOcr.TracksToRead(info, all: false, ["kor"]).Select(t => t.Index));
        // The tracks ticked in "Choose the DVD title" are all that's left of the title: every one is read.
        Assert.Equal([3, 4, 5], VideoSubtitleOcr.TracksToRead(info, all: true, ["kor"]).Select(t => t.Index));
        Assert.Empty(VideoSubtitleOcr.TracksToRead(With(new SubtitleStreamInfo(2, "subrip", "eng")), all: true, ["eng"]));
    }

    [Fact]
    public void A_language_the_video_keeps_as_text_is_not_read_again()
    {
        // A rip with an English SRT and English and French PGS tracks, converted to MP4: the SRT goes in as it is.
        var info = With(new SubtitleStreamInfo(2, "subrip", "eng"), new(3, "hdmv_pgs_subtitle", "eng"), new(4, "hdmv_pgs_subtitle", "fre"));

        Assert.Empty(VideoSubtitleOcr.TracksToRead(info, all: false, ["eng"], into: "mp4"));
        Assert.Equal([4], VideoSubtitleOcr.TracksToRead(info, all: false, ["eng", "fra"], into: "mp4").Select(t => t.Index));
        Assert.Equal([4], VideoSubtitleOcr.TracksToRead(info, all: false, ["kor"], into: "webm").Select(t => t.Index));
        Assert.Equal([4], VideoSubtitleOcr.TracksToRead(info, all: true, ["kor"], into: "mov").Select(t => t.Index));
        // Into SRT the one track is chosen as before (a video with a text track never gets there).
        Assert.Equal([3], VideoSubtitleOcr.TracksToRead(info, all: false, ["eng"]).Select(t => t.Index));
        // The same language however the video writes it (en, eng); a track without a language says nothing.
        Assert.Empty(VideoSubtitleOcr.TracksToRead(With(new SubtitleStreamInfo(2, "ass", "en"), new(3, "dvd_subtitle", "eng")),
            all: true, ["eng"], into: "mp4"));
        Assert.Equal([3], VideoSubtitleOcr.TracksToRead(With(new SubtitleStreamInfo(2, "subrip", "und"), new(3, "hdmv_pgs_subtitle", null)),
            all: false, ["eng"], into: "mp4").Select(t => t.Index));
    }

    [Theory]
    [InlineData("mp4", "mov_text")]
    [InlineData("m4v", "mov_text")]
    [InlineData("mov", "mov_text")]
    [InlineData("webm", "webvtt")]
    [InlineData("mkv", null)]
    [InlineData("avi", null)]
    [InlineData("gif", null)]
    public void Mp4_mov_and_webm_take_the_pictures_read_as_text(string target, string? encoder) =>
        Assert.Equal(encoder, MediaEncoding.TextSubtitleEncoder(target));

    [Fact]
    public void The_tracks_read_are_added_after_the_text_tracks_with_their_languages()
    {
        var arguments = VideoSubtitleOcr.AddArguments("film.mp4", [("a.srt", "fre"), ("b.srt", "und"), ("c.srt", null)], 1, "mp4", "out.mp4");

        Assert.Equal("-i film.mp4 -i a.srt -i b.srt -i c.srt -map 0 -map -0:d -map 1:0 -map 2:0 -map 3:0 -c copy -c:s:1 mov_text "
            + "-metadata:s:s:1 language=fre -c:s:2 mov_text -c:s:3 mov_text -movflags +faststart -f mp4 out.mp4",
            string.Join(' ', arguments.SkipWhile(a => a != "-i")));
        Assert.Contains("webvtt", VideoSubtitleOcr.AddArguments("film.webm", [("a.srt", "eng")], 0, "webm", "out.webm"));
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
    public async Task A_blu_ray_track_goes_into_an_mp4_as_a_text_track()
    {
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed.");
        var (ffmpeg, ffprobe) = Tools!.Value;
        var folder = fx.NewFolder();
        var sup = Path.Combine(folder, "track.sup");
        var bitmap = PgsBuilder.RenderTextBitmap("Hello world");
        await File.WriteAllBytesAsync(sup, new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette, [(1, bitmap.Width, bitmap.Height, bitmap.Indices, 0)],
                [(1, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(3))
            .ToArray(), TestContext.Current.CancellationToken);
        var mkv = await MuxAsync(folder, sup, "fre");
        var mp4 = Path.Combine(folder, "film.mp4");
        var encoded = await ProcessRunner.RunAsync(ffmpeg, [.. MediaEncoding.Common, "-i", mkv, "-map", "0:v", "-c:v", "libx264", mp4],
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.True(encoded.ExitCode == 0, encoded.StandardError);
        var info = await MediaInfo.ProbeAsync(ffprobe, mkv, TestContext.Current.CancellationToken);
        var step = new ConversionStep(mkv, "mkv", "mp4", new Preset { TargetFormat = "mp4" }, new OneOutput(mp4), folder);

        var added = await VideoSubtitleOcr.AddAsTextAsync(ffmpeg, ffprobe, step, mkv, mp4, 0, info.Subtitles, info.Duration ?? TimeSpan.Zero,
            (_, _) => Task.FromResult<Recognizer>((_, names, onDone, _) =>
            {
                onDone(names.Count);
                return Task.FromResult<IReadOnlyList<string>>(["Bonjour le monde"]);
            }), null, TestContext.Current.CancellationToken);

        Assert.True(added);
        var track = Assert.Single((await MediaInfo.ProbeAsync(ffprobe, mp4, TestContext.Current.CancellationToken)).Subtitles);
        Assert.Equal(("mov_text", "fre"), (track.Codec, track.Language));
        // Read back out of the MP4: the text with its times.
        var srt = Path.Combine(folder, "back.srt");
        var back = await ProcessRunner.RunAsync(ffmpeg, [.. MediaEncoding.Common, "-i", mp4, "-map", "0:s:0", "-c:s", "srt", srt],
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.True(back.ExitCode == 0, back.StandardError);
        var cue = Assert.Single(SubtitleReader.Read("srt", await File.ReadAllBytesAsync(srt, TestContext.Current.CancellationToken)).Cues);
        Assert.Equal(("Bonjour le monde", 1.0, 3.0), (cue.Text, Math.Round(cue.Start.TotalSeconds, 1), Math.Round(cue.End.TotalSeconds, 1)));
    }

    /// <summary>
    /// A film with chapters: FFmpeg writes them into a MOV or MP4 as a data track, and into a MOV it refuses to copy
    /// that track again.
    /// </summary>
    [Theory]
    [InlineData("mov")]
    [InlineData("mp4")]
    public async Task A_film_with_chapters_gets_its_subtitles_and_keeps_the_chapters_once(string target)
    {
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed.");
        var (ffmpeg, ffprobe) = Tools!.Value;
        var token = TestContext.Current.CancellationToken;
        var folder = fx.NewFolder();
        var sup = Path.Combine(folder, "track.sup");
        var bitmap = PgsBuilder.RenderTextBitmap("Hello world");
        await File.WriteAllBytesAsync(sup, new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette, [(1, bitmap.Width, bitmap.Height, bitmap.Indices, 0)],
                [(1, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(3))
            .ToArray(), token);
        var mkv = await MuxAsync(folder, sup, "fre");
        var chapters = Path.Combine(folder, "chapters.txt");
        await File.WriteAllTextAsync(chapters, ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=2000\ntitle=One\n"
            + "[CHAPTER]\nTIMEBASE=1/1000\nSTART=2000\nEND=4000\ntitle=Two\n", token);
        var film = Path.Combine(folder, $"film.{target}");
        var encoded = await ProcessRunner.RunAsync(ffmpeg, [.. MediaEncoding.Common, "-i", mkv, "-i", chapters, "-map", "0:v", "-map_metadata", "1",
            "-map_chapters", "1", "-c:v", "libx264", film], TimeSpan.FromMinutes(1), token);
        Assert.True(encoded.ExitCode == 0, encoded.StandardError);
        var info = await MediaInfo.ProbeAsync(ffprobe, mkv, token);
        var step = new ConversionStep(mkv, "mkv", target, new Preset { TargetFormat = target }, new OneOutput(film), folder);

        var added = await VideoSubtitleOcr.AddAsTextAsync(ffmpeg, ffprobe, step, mkv, film, 0, info.Subtitles, info.Duration ?? TimeSpan.Zero,
            (_, _) => Task.FromResult<Recognizer>((_, names, onDone, _) =>
            {
                onDone(names.Count);
                return Task.FromResult<IReadOnlyList<string>>(["Bonjour le monde"]);
            }), null, token);

        Assert.True(added);
        // French, in the one spelling FFmpeg knows for a MOV.
        Assert.Equal(target == "mov" ? "fra" : "fre", Assert.Single((await MediaInfo.ProbeAsync(ffprobe, film, token)).Subtitles).Language);
        var probe = await ProcessRunner.RunAsync(ffprobe, ["-v", "error", "-show_chapters", "-show_entries", "stream=codec_type", "-of", "csv=p=0", film],
            TimeSpan.FromMinutes(1), token);
        var lines = probe.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(["One", "Two"], lines.Where(l => l.EndsWith("One") || l.EndsWith("Two")).Select(l => l[^3..]));
        Assert.Single(lines, l => l.TrimEnd(',') == "data"); // the chapters' own track, not a copy next to it
    }

    [Fact]
    public async Task A_video_with_its_subtitles_over_the_size_limit_is_kept_without_them()
    {
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed.");
        var (ffmpeg, ffprobe) = Tools!.Value;
        var folder = fx.NewFolder();
        var sup = Path.Combine(folder, "track.sup");
        var bitmap = PgsBuilder.RenderTextBitmap("Hello world");
        await File.WriteAllBytesAsync(sup, new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette, [(1, bitmap.Width, bitmap.Height, bitmap.Indices, 0)],
                [(1, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(3))
            .ToArray(), TestContext.Current.CancellationToken);
        var mkv = await MuxAsync(folder, sup, "fre");
        var mp4 = Path.Combine(folder, "film.mp4");
        var encoded = await ProcessRunner.RunAsync(ffmpeg, [.. MediaEncoding.Common, "-i", mkv, "-map", "0:v", "-c:v", "libx264", mp4],
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.True(encoded.ExitCode == 0, encoded.StandardError);
        var info = await MediaInfo.ProbeAsync(ffprobe, mkv, TestContext.Current.CancellationToken);
        var step = new ConversionStep(mkv, "mkv", "mp4", new Preset { TargetFormat = "mp4" }, new OneOutput(mp4), folder);
        var made = await File.ReadAllBytesAsync(mp4, TestContext.Current.CancellationToken);

        // The video was made to fit to the byte: the text track would take it over.
        var added = await VideoSubtitleOcr.AddAsTextAsync(ffmpeg, ffprobe, step, mkv, mp4, 0, info.Subtitles, info.Duration ?? TimeSpan.Zero,
            (_, _) => Task.FromResult<Recognizer>((_, names, onDone, _) =>
            {
                onDone(names.Count);
                return Task.FromResult<IReadOnlyList<string>>(["Bonjour le monde"]);
            }), null, TestContext.Current.CancellationToken, limit: made.Length);

        Assert.False(added);
        Assert.Equal(made, await File.ReadAllBytesAsync(mp4, TestContext.Current.CancellationToken));
        Assert.Empty((await MediaInfo.ProbeAsync(ffprobe, mp4, TestContext.Current.CancellationToken)).Subtitles);
        Assert.True(VideoSubtitleOcr.Fits(mp4, made.Length));
        Assert.True(VideoSubtitleOcr.Fits(mp4, 0)); // no limit
        Assert.False(VideoSubtitleOcr.Fits(mp4, made.Length - 1));
    }

    [Fact]
    public async Task With_the_option_off_the_picture_subtitles_are_left_out_as_before()
    {
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed.");
        var folder = fx.NewFolder();
        var sup = Path.Combine(folder, "track.sup");
        var bitmap = PgsBuilder.RenderTextBitmap("Hello world");
        await File.WriteAllBytesAsync(sup, new PgsBuilder()
            .AddDisplaySet(TimeSpan.FromSeconds(1), 0x80, 0, PgsBuilder.DefaultPalette, [(1, bitmap.Width, bitmap.Height, bitmap.Indices, 0)],
                [(1, 200, 900, null)])
            .Clear(TimeSpan.FromSeconds(3))
            .ToArray(), TestContext.Current.CancellationToken);
        var mkv = await MuxAsync(folder, sup, "eng");

        // Even with Tesseract installed, nothing is read.
        var job = await fx.ConvertAsync([mkv], new Preset { TargetFormat = "mp4", Pdf = { OcrLanguage = "eng" }, Media = { ReadPictureSubtitles = false } });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal("notice.picture_subtitles_left_out", job.Files.Single().NoticeKey);
        Assert.Empty((await MediaInfo.ProbeAsync(Tools.Value.Ffprobe, job.Outputs.Single(), TestContext.Current.CancellationToken)).Subtitles);
    }

    [Fact]
    public async Task With_tesseract_a_blu_ray_rip_to_mp4_keeps_its_subtitles_as_text()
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

        var job = await fx.ConvertAsync([mkv], new Preset { TargetFormat = "mp4", Pdf = { OcrLanguage = "eng" } });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal("notice.picture_subtitles_read_as_text", job.Files.Single().NoticeKey);
        var track = Assert.Single((await MediaInfo.ProbeAsync(Tools.Value.Ffprobe, job.Outputs.Single(), TestContext.Current.CancellationToken)).Subtitles);
        Assert.Equal(("mov_text", "eng"), (track.Codec, track.Language));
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
