// "Frames to video" (#2033) run for real through FFmpeg: encodes a numbered PNG sequence into MP4 / MOV at the
// preset's frame rate without 1080p fitting, handles odd and mixed frame sizes, and attaches a missing-frame notice
// when gaps exist.

using System.Globalization;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;
using ImageMagick;

namespace Filee.Engines.Tests;

[Collection(nameof(FfmpegCollection))]
public class FrameSequenceRealTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly (string Ffmpeg, string Ffprobe)? Tools = FfmpegConverter.Locate();

    private static void SkipUnlessInstalled() =>
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed (pwsh build/fetch-engines.ps1 -Only ffmpeg)");

    private static Preset BuiltIn() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.FramesToVideoId);

    private static string WriteFrame(string folder, string name, uint width, uint height, byte shade)
    {
        var path = Path.Combine(folder, name);
        using var img = new MagickImage(MagickColor.FromRgb(shade, (byte)(255 - shade), 120), width, height);
        img.Format = MagickFormat.Png;
        img.Write(path);
        return path;
    }

    private sealed record ProbedVideo(string Codec, int Width, int Height, int FrameCount, string Rate, double Duration);

    private static async Task<ProbedVideo> ProbeAsync(string path)
    {
        var result = await ProcessRunner.RunAsync(Tools!.Value.Ffprobe,
            ["-v", "error", "-select_streams", "v:0", "-print_format", "json", "-show_format", "-show_streams", path],
            TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.True(result.ExitCode == 0, $"ffprobe {path}: {result.StandardError}");
        using var json = JsonDocument.Parse(result.StandardOutput);
        var stream = json.RootElement.GetProperty("streams")[0];
        var format = json.RootElement.GetProperty("format");
        static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "";
        return new ProbedVideo(
            S(stream, "codec_name"),
            int.Parse(S(stream, "width"), CultureInfo.InvariantCulture),
            int.Parse(S(stream, "height"), CultureInfo.InvariantCulture),
            int.Parse(S(stream, "nb_frames"), CultureInfo.InvariantCulture),
            S(stream, "r_frame_rate"),
            double.Parse(S(format, "duration"), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Encodes_30_png_frames_at_25_fps_keeping_their_own_size()
    {
        SkipUnlessInstalled();
        var folder = fx.NewFolder();
        var frames = Enumerable.Range(1, 30)
            .Select(i => WriteFrame(folder, $"render_{i:D4}.png", 64, 48, (byte)(i * 8)))
            .Reverse() // dropped out of order; must be sorted numerically
            .ToList();

        var job = await fx.ConvertAsync(frames, BuiltIn());

        Assert.True(job.State == JobState.Completed,
            $"{job.State}: " + string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(folder, "render.mp4"), output);
        Assert.All(job.Files, f => Assert.False(f.HasNotice));

        var probed = await ProbeAsync(output);
        Assert.Equal("h264", probed.Codec);
        Assert.Equal(64, probed.Width);
        Assert.Equal(48, probed.Height);
        Assert.Equal(30, probed.FrameCount);
        Assert.Equal("25/1", probed.Rate);
        Assert.InRange(probed.Duration, 1.15, 1.25);
    }

    [Fact]
    public async Task Missing_frames_still_encode_and_report_notice_with_count_and_numbers()
    {
        SkipUnlessInstalled();
        var folder = fx.NewFolder();
        var numbers = Enumerable.Range(1, 10).Concat(Enumerable.Range(14, 7)).ToList(); // missing 11, 12, 13
        var frames = numbers
            .Select(n => WriteFrame(folder, $"shot_{n:D4}.png", 64, 48, (byte)(n * 10)))
            .ToList();

        var job = await fx.ConvertAsync(frames, BuiltIn());

        Assert.Equal(JobState.Completed, job.State);
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(folder, "shot.mp4"), output);

        var probed = await ProbeAsync(output);
        Assert.Equal(numbers.Count, probed.FrameCount);
        Assert.Equal("25/1", probed.Rate);

        var noted = Assert.Single(job.Files, f => f.HasNotice);
        Assert.Equal(FrameSequences.MissingFramesNoticeKey, noted.NoticeKey);
        Assert.Equal("3: 11, 12, 13", noted.NoticeDetail);
    }

    [Fact]
    public async Task Handles_odd_and_mixed_frame_sizes_into_mov_at_custom_fps()
    {
        SkipUnlessInstalled();
        var folder = Path.Combine(fx.NewFolder(), "take's 1");
        Directory.CreateDirectory(folder);
        var frames = new List<string>();
        for (var i = 1; i <= 12; i++)
        {
            var (w, h) = i == 6 ? (32u, 24u) : (65u, 49u);
            frames.Add(WriteFrame(folder, $"anim-{i:D3}.png", w, h, (byte)(i * 20)));
        }

        var preset = BuiltIn();
        preset.TargetFormat = "mov";
        preset.Media.SequenceFrameRate = 24;

        var job = await fx.ConvertAsync(frames, preset);

        Assert.True(job.State == JobState.Completed,
            $"{job.State}: " + string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(folder, "anim.mov"), output);

        var probed = await ProbeAsync(output);
        Assert.Equal(64, probed.Width);
        Assert.Equal(48, probed.Height);
        Assert.Equal(12, probed.FrameCount);
        Assert.Equal("24/1", probed.Rate);
    }
}
