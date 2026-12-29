// "Picture + audio to video" (#2562) run for real through FFmpeg: odd-sized PNG + 2.4 s WAV → MP4 with even
// dimensions, kept proportions and matching duration; MP3 with embedded cover art; EXIF orientation; and safe
// handling of refused inputs when an existing output is present.

using System.Globalization;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;
using ImageMagick;

namespace Filee.Engines.Tests;

[Collection(nameof(FfmpegCollection))]
public class PictureAudioVideoRealTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string PresetId = "picture-audio-video";

    private static readonly (string Ffmpeg, string Ffprobe)? Tools = FfmpegConverter.Locate();

    private static void SkipUnlessInstalled() =>
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed (pwsh build/fetch-engines.ps1 -Only ffmpeg)");

    private static Preset BuiltIn() => BuiltInData.CreatePresets().Single(p => p.Id == PresetId);

    private static string WritePng(string folder, string name, uint width, uint height, MagickColor color)
    {
        var path = Path.Combine(folder, name);
        using var img = new MagickImage(color, width, height);
        img.Format = MagickFormat.Png;
        img.Write(path);
        return path;
    }

    private static async Task<string> MakeAudioAsync(string folder, string name, double seconds, params string[] extra)
    {
        var path = Path.Combine(folder, name);
        var result = await ProcessRunner.RunAsync(Tools!.Value.Ffmpeg,
            ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi",
                "-i", $"sine=frequency=440:sample_rate=44100:duration={seconds.ToString("0.###", CultureInfo.InvariantCulture)}",
                "-ac", "2", .. extra, path],
            TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return path;
    }

    private sealed record ProbedStream(string Type, string Codec, int Width, int Height, string PixelFormat, double Duration);
    private sealed record ProbedFile(double Duration, List<ProbedStream> Streams)
    {
        public List<ProbedStream> Videos => Streams.Where(s => s.Type == "video").ToList();
        public List<ProbedStream> Audios => Streams.Where(s => s.Type == "audio").ToList();
    }

    private static async Task<ProbedFile> ProbeAsync(string path)
    {
        var result = await ProcessRunner.RunAsync(Tools!.Value.Ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", path],
            TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.True(result.ExitCode == 0, $"ffprobe {path}: {result.StandardError}");
        using var json = JsonDocument.Parse(result.StandardOutput);
        static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "";
        static int N(JsonElement e, string name) => int.TryParse(S(e, name), CultureInfo.InvariantCulture, out var n) ? n : 0;
        static double D(JsonElement e, string name) => double.TryParse(S(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        var streams = json.RootElement.GetProperty("streams").EnumerateArray()
            .Select(s => new ProbedStream(S(s, "codec_type"), S(s, "codec_name"), N(s, "width"), N(s, "height"), S(s, "pix_fmt"), D(s, "duration")))
            .ToList();
        var duration = D(json.RootElement.GetProperty("format"), "duration");
        return new ProbedFile(duration, streams);
    }

    [Fact]
    public void Argument_list_maps_explicitly_sets_duration_even_size_and_no_crop()
    {
        var picture = new VideoStreamInfo(301, 201, 1, 0, 0);
        var wavAudio = new MediaInfo(TimeSpan.FromSeconds(2.4), null, new AudioStreamInfo(2, 44100, "pcm_s16le", Ordinal: 0), null);
        var mp3WithCover = new MediaInfo(TimeSpan.FromSeconds(12.345), null, new AudioStreamInfo(2, 44100, "mp3", Ordinal: 1), CoverStreamIndex: 0, CoverCodec: "mjpeg");

        static string After(IReadOnlyList<string> args, string option) => args[args.ToList().IndexOf(option) + 1];

        var wavArgs = MediaJoining.PictureAudioVideo("cover.png", picture, "voice.wav", wavAudio, "out.mp4", "mp4", new MediaOptions(), "libx264");
        Assert.DoesNotContain("-loop", wavArgs); // decoded once, repeated by the filter
        Assert.Contains(",loop=loop=-1:size=1:start=0,", After(wavArgs, "-vf"));
        Assert.Equal(MediaJoining.PictureAudioFps.ToString(CultureInfo.InvariantCulture), After(wavArgs, "-framerate"));
        Assert.Contains("0:V:0", wavArgs);
        Assert.Contains("1:a:0", wavArgs);
        Assert.Equal("libx264", After(wavArgs, "-c:v"));
        Assert.Equal("stillimage", After(wavArgs, "-tune"));
        Assert.Equal("yuv420p", After(wavArgs, "-pix_fmt"));
        Assert.Equal("aac", After(wavArgs, "-c:a"));
        Assert.Equal("2.4", After(wavArgs, "-t"));
        Assert.Contains("-shortest", wavArgs);
        var vf = After(wavArgs, "-vf");
        Assert.Contains("premultiply=inplace=1", vf);
        Assert.Contains("scale=300:200:flags=lanczos", vf);
        Assert.DoesNotContain("crop=", vf);

        // MP3 with embedded cover art: audio stream copied unchanged, cover stream not mapped, metadata from audio (input 1).
        var mp3Args = MediaJoining.PictureAudioVideo("cover.png", new VideoStreamInfo(10000, 8000, 1, 0, 0),
            "song.mp3", mp3WithCover, "out.mp4", "mp4", new MediaOptions { MaxHeight = 1080 }, "libx264");
        Assert.Contains("0:V:0", mp3Args);
        Assert.Contains("1:a:1", mp3Args);
        Assert.DoesNotContain("1:v", mp3Args);
        Assert.DoesNotContain("1:0", mp3Args);
        Assert.Equal("copy", After(mp3Args, "-c:a"));
        Assert.Equal("12.345", After(mp3Args, "-t"));
        Assert.Equal("1", After(mp3Args, "-map_metadata"));
        var cappedVf = After(mp3Args, "-vf");
        Assert.Contains("scale=1350:1080:flags=lanczos", cappedVf);
        Assert.DoesNotContain("crop=", cappedVf);
    }

    [Fact]
    public async Task Odd_sized_png_and_wav_become_mp4_matching_audio_duration_and_picture_proportions()
    {
        SkipUnlessInstalled();
        var folder = fx.NewFolder();
        var png = WritePng(folder, "poster.png", 301, 201, MagickColors.SteelBlue);
        var wav = await MakeAudioAsync(folder, "voice.wav", 2.4);

        var job = await fx.ConvertAsync([png, wav], BuiltIn());

        Assert.True(job.State == JobState.Completed,
            $"{job.State}: " + string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(folder, "voice.mp4"), output);

        var probed = await ProbeAsync(output);
        var video = Assert.Single(probed.Videos);
        var audio = Assert.Single(probed.Audios);
        Assert.Equal("h264", video.Codec);
        Assert.Equal("yuv420p", video.PixelFormat);
        Assert.Equal("aac", audio.Codec);
        Assert.Equal(0, video.Width % 2);
        Assert.Equal(0, video.Height % 2);
        Assert.Equal(300, video.Width);
        Assert.Equal(200, video.Height);
        Assert.InRange(Math.Abs(probed.Duration - 2.4), 0, 0.15);
        Assert.InRange(audio.Duration, 2.25, 2.55);
    }

    [Fact]
    public async Task Mp3_with_embedded_cover_uses_the_dropped_picture_and_copies_mp3_audio()
    {
        SkipUnlessInstalled();
        var folder = fx.NewFolder();
        var droppedPicture = WritePng(folder, "artwork.png", 160, 100, MagickColors.DodgerBlue);
        var embeddedCover = WritePng(folder, "embedded.png", 64, 64, MagickColors.Crimson);
        var rawMp3 = await MakeAudioAsync(folder, "raw.mp3", 2.0, "-c:a", "libmp3lame", "-b:a", "128k");
        var mp3WithCover = Path.Combine(folder, "song.mp3");
        var mux = await ProcessRunner.RunAsync(Tools!.Value.Ffmpeg,
            ["-hide_banner", "-nostdin", "-v", "error", "-y", "-i", rawMp3, "-i", embeddedCover,
                "-map", "0:a:0", "-map", "1:v:0", "-c:a", "copy", "-c:v", "png", "-disposition:v:0", "attached_pic",
                "-id3v2_version", "3", mp3WithCover],
            TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.True(mux.ExitCode == 0, mux.StandardError);

        var mp3Info = await ProbeAsync(mp3WithCover);
        Assert.Single(mp3Info.Videos); // embedded cover exists

        var job = await fx.ConvertAsync([mp3WithCover, droppedPicture], BuiltIn());

        Assert.True(job.State == JobState.Completed,
            $"{job.State}: " + string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(folder, "song.mp4"), output);

        var probed = await ProbeAsync(output);
        var video = Assert.Single(probed.Videos);
        var audio = Assert.Single(probed.Audios);
        Assert.Equal(160, video.Width);
        Assert.Equal(100, video.Height);
        Assert.Equal("mp3", audio.Codec);
        Assert.InRange(Math.Abs(probed.Duration - mp3Info.Duration), 0, 0.15);
    }

    [Fact]
    public async Task Refused_input_leaves_an_existing_output_intact()
    {
        SkipUnlessInstalled();
        var folder = fx.NewFolder();
        var pic1 = WritePng(folder, "a.png", 64, 64, MagickColors.Green);
        var pic2 = WritePng(folder, "b.png", 64, 64, MagickColors.Yellow);
        var wav = await MakeAudioAsync(folder, "song.wav", 1.0);
        var existing = Path.Combine(folder, "song.mp4");
        await File.WriteAllTextAsync(existing, "keep-me", TestContext.Current.CancellationToken);

        var preset = BuiltIn().Clone();
        preset.Output.Conflict = ConflictPolicy.Overwrite;

        var job = await fx.ConvertAsync([pic1, pic2, wav], preset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("keep-me", await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));

        // Corrupt audio also fails without touching an existing output under Overwrite.
        var badWav = Path.Combine(folder, "bad.wav");
        await File.WriteAllTextAsync(badWav, "not-valid-audio", TestContext.Current.CancellationToken);
        var existingBad = Path.Combine(folder, "bad.mp4");
        await File.WriteAllTextAsync(existingBad, "keep-bad", TestContext.Current.CancellationToken);

        var job2 = await fx.ConvertAsync([pic1, badWav], preset);

        Assert.Equal(JobState.Failed, job2.State);
        Assert.Equal("keep-bad", await File.ReadAllTextAsync(existingBad, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Exif_oriented_jpeg_and_transparent_png_keep_orientation_and_solid_background()
    {
        SkipUnlessInstalled();
        var folder = fx.NewFolder();
        var jpeg = Path.Combine(folder, "portrait.jpg");
        using (var img = new MagickImage(MagickColors.Coral, 120, 60))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)Orientation.RightTop);
            img.SetProfile(exif);
            img.Orientation = Orientation.RightTop; // 90° CW → displayed as 60×120 portrait
            img.Write(jpeg, MagickFormat.Jpeg);
        }
        var wav = await MakeAudioAsync(folder, "memo.wav", 1.2);

        var job = await fx.ConvertAsync([jpeg, wav], BuiltIn());
        Assert.True(job.State == JobState.Completed,
            $"{job.State}: " + string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        var probed = await ProbeAsync(output);
        var video = Assert.Single(probed.Videos);
        Assert.Equal(60, video.Width);
        Assert.Equal(120, video.Height);

        var transparent = WritePng(folder, "alpha.png", 64, 48, MagickColors.Transparent);
        var wav2 = await MakeAudioAsync(folder, "beep.wav", 1.0);
        var job2 = await fx.ConvertAsync([transparent, wav2], BuiltIn());
        Assert.True(job2.State == JobState.Completed,
            $"{job2.State}: " + string.Join("; ", job2.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var probed2 = await ProbeAsync(Assert.Single(job2.Outputs));
        var video2 = Assert.Single(probed2.Videos);
        Assert.Equal("yuv420p", video2.PixelFormat);
        Assert.Equal(64, video2.Width);
        Assert.Equal(48, video2.Height);
    }
}
