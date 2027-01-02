// "Add subtitles to video" (#2563): external subtitle validation/normalisation, track language metadata, and the pure
// FFmpeg command lines for soft tracks and burn-in (no FFmpeg process needed).

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Media;
using Filee.Engines.Subtitles;

namespace Filee.Engines.Tests;

[Collection(nameof(FfmpegCollection))]
public class VideoSubtitlesEngineTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly Encoding Cp949;

    static VideoSubtitlesEngineTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Cp949 = Encoding.GetEncoding(949);
    }

    private static string After(IReadOnlyList<string> args, string option)
    {
        var index = args.ToList().IndexOf(option);
        Assert.True(index >= 0 && index + 1 < args.Count, $"missing {option}");
        return args[index + 1];
    }

    private static MediaInfo VideoInfo(string videoCodec = "h264", string audioCodec = "aac") =>
        new(TimeSpan.FromSeconds(3), new VideoStreamInfo(320, 180, 1, 0, 30, Codec: videoCodec, PixelFormat: "yuv420p"),
            new AudioStreamInfo(2, 48000, audioCodec, Ordinal: 0, Language: "eng"), null);

    [Fact]
    public void Soft_mp4_tracks_map_subtitle_inputs_copy_compatible_video_and_tag_language_title_and_default()
    {
        var tracks = new[]
        {
            new ExternalSubtitleTrack("sub-0.srt", "srt", "eng", "English"),
            new ExternalSubtitleTrack("sub-1.ass", "ass", "ko", "Korean"),
        };
        var args = MediaEncoding.Plan("movie.mp4", "out.mp4", "mp4", new MediaOptions(), VideoInfo(), fx.NewFolder(),
            externalSubtitles: tracks).Single().Arguments;

        Assert.Equal("copy", After(args, "-c:v"));
        Assert.Equal("copy", After(args, "-c:a"));
        Assert.Equal("mov_text", After(args, "-c:s:0"));
        Assert.Equal("mov_text", After(args, "-c:s:1"));
        Assert.Contains("1:0", args);
        Assert.Contains("2:0", args);
        Assert.Contains("language=eng", args);
        Assert.Contains("language=ko", args);
        Assert.Contains("title=English", args);
        Assert.Contains("title=Korean", args);
        Assert.Contains("handler_name=English", args);
        Assert.Contains("handler_name=Korean", args);
        Assert.Equal("default", After(args, "-disposition:s:0"));
        Assert.Equal("0", After(args, "-disposition:s:1"));
        Assert.True(MediaEncoding.MapsSubtitles([new FfmpegPass(args, 1)]));
    }

    [Theory]
    [InlineData("mkv", "mp4", "copy", "copy", "copy")]
    [InlineData("m4v", "mp4", "mov_text", "copy", "copy")]
    [InlineData("mov", "mp4", "mov_text", "copy", "copy")]
    [InlineData("webm", "webm", "webvtt", "copy", "copy")]
    [InlineData("webm", "mp4", "webvtt", "libvpx-vp9", "libopus")]
    public void Subtitle_codec_follows_the_video_container(string target, string source, string subtitleCodec,
        string expectedVideoCodec, string expectedAudioCodec)
    {
        var info = source == "webm" ? VideoInfo("vp9", "opus") : VideoInfo();
        var track = new ExternalSubtitleTrack("sub-0.srt", "srt", "eng", "English");
        var args = MediaEncoding.Plan("in." + source, "out." + target, target, new MediaOptions(), info,
            fx.NewFolder(), externalSubtitles: [track]).Single().Arguments;

        Assert.Equal(subtitleCodec, After(args, "-c:s:0"));
        Assert.Equal(expectedVideoCodec, After(args, "-c:v"));
        Assert.Equal(expectedAudioCodec, After(args, "-c:a"));
    }

    [Fact]
    public void Burn_picture_filter_is_appended_and_video_is_encoded_even_when_copy_would_apply()
    {
        var args = MediaEncoding.Plan("movie.mp4", "out.mp4", "mp4", new MediaOptions(), VideoInfo(), fx.NewFolder(),
            burnFilter: MediaEncoding.BurnFilter("sub-0.srt", "srt")).Single().Arguments;

        Assert.Equal("libx264", After(args, "-c:v"));
        Assert.Contains("subtitles=sub-0.srt", After(args, "-vf"));
        Assert.Equal("copy", After(args, "-c:a"));
        Assert.Equal(1, args.Count(a => a == "-i"));
        Assert.Equal("ass=sub-0.ass", MediaEncoding.BurnFilter("sub-0.ass", "ass"));
    }

    [Fact]
    public void Unsupported_audio_in_target_encodes_audio_but_still_copies_video_when_subtitles_are_added()
    {
        var info = VideoInfo("h264", "flac");
        var track = new ExternalSubtitleTrack("sub-0.srt", "srt", "eng", "English");
        var args = MediaEncoding.Plan("movie.mkv", "out.mp4", "mp4", new MediaOptions(), info, fx.NewFolder(),
            externalSubtitles: [track]).Single().Arguments;

        Assert.Equal("copy", After(args, "-c:v"));
        Assert.Equal("aac", After(args, "-c:a"));
        Assert.Equal("mov_text", After(args, "-c:s:0"));
    }

    [Fact]
    public void Prepare_normalises_srt_encoding_and_reads_language_from_file_name()
    {
        var folder = fx.NewFolder();
        var video = Path.Combine(folder, "movie.mp4");
        File.WriteAllBytes(video, [0]);
        var srt = Path.Combine(folder, "movie.ko.srt");
        File.WriteAllBytes(srt, Cp949.GetBytes("1\r\n00:00:00,000 --> 00:00:01,000\r\n안녕하세요\r\n\r\n"));

        var prepared = Assert.Single(ExternalSubtitles.Prepare([srt], video, Path.Combine(folder, "scratch"), CancellationToken.None));
        Assert.Equal("srt", prepared.Format);
        Assert.Equal("kor", prepared.Language);
        Assert.Equal("Korean", prepared.Title);
        Assert.Equal("sub-0.srt", prepared.RelativeName);
        var bytes = File.ReadAllBytes(prepared.Path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "normalised SRT has no BOM");
        var normalized = new UTF8Encoding(false).GetString(bytes);
        Assert.Contains("안녕하세요", normalized);
        Assert.StartsWith("1\n", normalized.Replace("\r\n", "\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Prepare_keeps_ass_styles_and_uses_declared_webvtt_language()
    {
        var folder = fx.NewFolder();
        var video = Path.Combine(folder, "movie.mp4");
        File.WriteAllBytes(video, [0]);
        var ass = Path.Combine(folder, "movie.ja.ass");
        File.WriteAllText(ass,
            "[Script Info]\nScriptType: v4.00+\n\n[V4+ Styles]\nFormat: Name, Fontname\nStyle: MyStyle,Noto Sans\n\n" +
            "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n" +
            "Dialogue: 0,0:00:00.00,0:00:01.00,MyStyle,,0,0,0,,こんにちは\n", new UTF8Encoding(false));
        var vtt = Path.Combine(folder, "captions.vtt");
        File.WriteAllText(vtt, "WEBVTT\nLanguage: fr\n\n00:00:00.000 --> 00:00:01.000\nBonjour\n", new UTF8Encoding(false));

        var prepared = ExternalSubtitles.Prepare([ass, vtt], video, Path.Combine(folder, "scratch"), CancellationToken.None);
        Assert.Equal(2, prepared.Count);
        Assert.Equal("ass", prepared[0].Format);
        Assert.Equal("jpn", prepared[0].Language);
        Assert.Equal("Japanese", prepared[0].Title);
        var assText = File.ReadAllText(prepared[0].Path, new UTF8Encoding(false));
        Assert.Contains("Style: MyStyle", assText);
        Assert.Contains("こんにちは", assText);

        Assert.Equal("srt", prepared[1].Format);
        Assert.Equal("fra", prepared[1].Language);
        Assert.Equal("French", prepared[1].Title);
        Assert.Contains("Bonjour", File.ReadAllText(prepared[1].Path, new UTF8Encoding(false)));
    }

    [Theory]
    [InlineData("movie.srt", "", null, "Subtitles")]
    [InlineData("movie.en.srt", "", "eng", "English")]
    [InlineData("movie.eng.srt", "", "eng", "English")]
    [InlineData("movie.en-US.srt", "", "eng", "English (United States)")]
    [InlineData("movie.pt-BR.srt", "", "por", "Portuguese (Brazil)")]
    [InlineData("movie.fr.forced.srt", "", "fra", "French")]
    [InlineData("movie.forced.srt", "", null, "Subtitles")]
    [InlineData("korean.srt", "", "kor", "Korean")]
    [InlineData("movie.srt", "ko-KR", "kor", "Korean (Korea)")]
    public void Language_resolution_uses_declared_language_then_file_name_and_title(string subtitleName, string declared,
        string? expectedLanguage, string expectedTitle)
    {
        var video = Path.Combine(fx.NewFolder(), "movie.mp4");
        var subtitle = Path.Combine(Path.GetDirectoryName(video)!, subtitleName);
        var metadata = SubtitleLanguage.Resolve(subtitle, video, string.IsNullOrEmpty(declared) ? null : declared, "Subtitles");

        Assert.Equal(expectedLanguage, metadata.Language);
        Assert.Equal(expectedTitle, metadata.Title);
    }

    [Fact]
    public void Prepare_reports_invalid_malformed_oversized_and_picture_subtitles_with_clear_errors()
    {
        var folder = fx.NewFolder();
        var video = Path.Combine(folder, "movie.mp4");
        var scratch = Path.Combine(folder, "scratch");
        File.WriteAllBytes(video, [0]);

        var malformed = Path.Combine(folder, "broken.srt");
        File.WriteAllText(malformed, "this is not a subtitle file", new UTF8Encoding(false));
        var invalid = Assert.Throws<ConversionRefusedException>(() =>
            ExternalSubtitles.Prepare([malformed], video, scratch, CancellationToken.None));
        Assert.Equal("error.invalid_subtitle", invalid.ErrorKey);
        Assert.Contains("broken.srt", invalid.Detail);

        var vobSub = Path.Combine(folder, "movie.sub");
        File.WriteAllBytes(vobSub, [0x00, 0x00, 0x01, 0xBA, 0, 1, 2, 3]);
        var binary = Assert.Throws<ConversionRefusedException>(() =>
            ExternalSubtitles.Prepare([vobSub], video, scratch, CancellationToken.None));
        Assert.Equal("error.invalid_subtitle", binary.ErrorKey);

        foreach (var picture in new[] { "movie.sup", "movie.idx" })
        {
            var path = Path.Combine(folder, picture);
            File.WriteAllBytes(path, [1, 2, 3]);
            var refused = Assert.Throws<ConversionRefusedException>(() =>
                ExternalSubtitles.Prepare([path], video, scratch, CancellationToken.None));
            Assert.Equal("error.unsupported_subtitle", refused.ErrorKey);
            Assert.Equal(picture, refused.Detail);
        }

        var huge = Path.Combine(folder, "huge.srt");
        using (var stream = File.Create(huge))
            stream.SetLength(ExternalSubtitles.MaxBytes + 1);
        var tooLarge = Assert.Throws<ConversionRefusedException>(() =>
            ExternalSubtitles.Prepare([huge], video, scratch, CancellationToken.None));
        Assert.Equal("error.invalid_subtitle", tooLarge.ErrorKey);
        Assert.Contains("MB", tooLarge.Detail);
    }
}
