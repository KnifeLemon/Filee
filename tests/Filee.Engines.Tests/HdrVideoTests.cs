// HDR video to SDR (#2090): when a preset converts it, what FFmpeg is asked to do, and real conversions of generated
// HLG and PQ clips where the FFmpeg in use has zscale (Windows, Linux, and Macs with ffmpeg-full).

using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

[Collection(nameof(FfmpegCollection))]
public class HdrVideoTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly (string Ffmpeg, string Ffprobe)? Tools = FfmpegConverter.Locate();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly VideoColor Hlg = new("bt2020", "arib-std-b67", "bt2020nc", "tv");

    private static readonly AudioStreamInfo Sound = new(2, 48000, "aac");

    /// <summary>An iPhone's HDR video, as an FFmpeg with zscale probes it.</summary>
    private static readonly VideoStreamInfo Phone =
        new(1920, 1080, 1, 0, 30, "hevc", "yuv420p10le", Hlg, HeaderHash: "MD5:1") { CanToneMap = true };

    private static readonly VideoStreamInfo Sdr = new(1920, 1080, 1, 0, 30, "hevc", "yuv420p", HeaderHash: "MD5:2");

    private static MediaInfo Clip(VideoStreamInfo video) => new(TimeSpan.FromSeconds(10), video, Sound, null);

    private static string After(IReadOnlyList<string> args, string option) => args[args.ToList().IndexOf(option) + 1];

    private static IReadOnlyList<string> Args(string target, MediaOptions options, VideoStreamInfo video, HardwareEncoder? hardware = null,
        ClipRange? clip = null, string? crop = null) =>
        MediaEncoding.Plan("in.mov", "out." + target, target, options, Clip(video), "work", hardware: hardware, clip: clip, crop: crop)[^1].Arguments;

    private static bool Converts(IReadOnlyList<string> args) => args.Any(a => a.Contains("tonemap", StringComparison.Ordinal));

    // ───────────────────────── When (no FFmpeg needed) ─────────────────────────

    [Theory]
    [InlineData("mp4", VideoCodec.Default, HdrVideo.Automatic, true)]
    [InlineData("mp4", VideoCodec.Hevc, HdrVideo.Automatic, false)]
    [InlineData("mp4", VideoCodec.Av1, HdrVideo.Automatic, false)]
    [InlineData("webm", VideoCodec.Default, HdrVideo.Automatic, true)]
    [InlineData("webm", VideoCodec.Av1, HdrVideo.Automatic, false)]
    [InlineData("webm", VideoCodec.Hevc, HdrVideo.Automatic, true)] // WebM can't hold HEVC: VP9
    [InlineData("mov", VideoCodec.Hap, HdrVideo.Automatic, true)]
    [InlineData("avi", VideoCodec.Default, HdrVideo.Automatic, true)]
    [InlineData("y4m", VideoCodec.Default, HdrVideo.Automatic, true)] // raw 8-bit frames
    [InlineData("ivf", VideoCodec.Default, HdrVideo.Automatic, true)] // VP9
    [InlineData("nut", VideoCodec.Default, HdrVideo.Automatic, true)] // 8-bit FFV1
    [InlineData("nut", VideoCodec.Default, HdrVideo.KeepHdr, false)]
    [InlineData("mp4", VideoCodec.Default, HdrVideo.AlwaysSdr, true)]
    [InlineData("mp4", VideoCodec.Hevc, HdrVideo.AlwaysSdr, true)]
    [InlineData("mp4", VideoCodec.Av1, HdrVideo.AlwaysSdr, true)]
    [InlineData("mp4", VideoCodec.Default, HdrVideo.KeepHdr, false)]
    [InlineData("mp4", VideoCodec.Hevc, HdrVideo.KeepHdr, false)]
    [InlineData("gif", VideoCodec.Default, HdrVideo.Automatic, true)]
    [InlineData("gif", VideoCodec.Default, HdrVideo.KeepHdr, true)] // no HDR to keep in a GIF, and the editor doesn't ask there
    [InlineData("apng", VideoCodec.Default, HdrVideo.Automatic, true)]
    [InlineData("webp", VideoCodec.Default, HdrVideo.Automatic, true)]
    public void The_choice_decides_with_the_codec_when_HDR_becomes_SDR(string target, VideoCodec codec, HdrVideo choice, bool converts)
    {
        var options = new MediaOptions { VideoCodec = codec, HdrVideo = choice, Quality = MediaQuality.Small };
        Assert.Equal(converts, Converts(Args(target, options, Phone)));
        // Neither an SDR video nor one this FFmpeg can't convert is touched by any choice.
        foreach (var other in new[] { Sdr, Phone with { CanToneMap = false } })
            Assert.Equal(Unnamed(Args(target, new MediaOptions { VideoCodec = codec, Quality = MediaQuality.Small }, other)), Unnamed(Args(target, options, other)));

        // A GIF's palette file has a new name each time.
        static IEnumerable<string> Unnamed(IReadOnlyList<string> args) => args.Select(a => a.Contains("palette-", StringComparison.Ordinal) ? "palette" : a);
    }

    [Fact]
    public void Automatic_copies_an_HDR_video_and_Always_SDR_encodes_it()
    {
        Assert.Equal("copy", After(Args("mp4", new MediaOptions(), Phone), "-c:v"));
        Assert.Equal("copy", After(Args("mp4", new MediaOptions { HdrVideo = HdrVideo.KeepHdr }, Phone), "-c:v"));

        var always = new MediaOptions { HdrVideo = HdrVideo.AlwaysSdr };
        var args = Args("mp4", always, Phone);
        Assert.Equal("libx264", After(args, "-c:v"));
        Assert.True(Converts(args));
        Assert.False(MediaJoining.CanCopyVideos([Clip(Phone), Clip(Phone)], always));

        // The SDR files of the same drop are still copied, and so is a video this FFmpeg can't convert.
        Assert.Equal("copy", After(Args("mp4", always, Sdr), "-c:v"));
        Assert.Equal("copy", After(Args("mp4", always, Phone with { CanToneMap = false }), "-c:v"));
    }

    [Fact]
    public void A_video_turned_upright_or_cropped_keeps_its_HDR_unless_SDR_is_asked_for()
    {
        var portrait = Phone with { Rotation = -90 };
        var upright = Args("mp4", new MediaOptions { TurnUpright = true }, portrait);
        Assert.Equal(("libx265", "yuv420p10le", "arib-std-b67"), (After(upright, "-c:v"), After(upright, "-pix_fmt"), After(upright, "-color_trc")));
        Assert.False(Converts(upright));
        Assert.True(Converts(Args("mp4", new MediaOptions { TurnUpright = true, HdrVideo = HdrVideo.AlwaysSdr }, portrait)));

        var cropped = MediaEncoding.CropOptions("mp4", new MediaOptions(), Phone, null);
        Assert.False(Converts(Args("mp4", cropped, Phone, crop: "crop=100:100:0:0,")));
        cropped = MediaEncoding.CropOptions("mp4", new MediaOptions { HdrVideo = HdrVideo.AlwaysSdr }, Phone, null);
        Assert.True(Converts(Args("mp4", cropped, Phone, crop: "crop=100:100:0:0,")));
    }

    // ───────────────────────── How ─────────────────────────

    [Fact]
    public void A_converted_video_is_scaled_first_and_encoded_as_an_SDR_one()
    {
        var filter = After(Args("mp4", new MediaOptions { MaxHeight = 720 }, Phone), "-vf");
        Assert.StartsWith("scale=", filter, StringComparison.Ordinal); // converting 4K pixels that are then thrown away took twice as long
        Assert.EndsWith(",format=yuv420p", filter, StringComparison.Ordinal);

        foreach (var (codec, encoder) in new[] { (VideoCodec.Hevc, "libx265"), (VideoCodec.Av1, "libsvtav1") })
        {
            var args = Args("mp4", new MediaOptions { VideoCodec = codec, HdrVideo = HdrVideo.AlwaysSdr }, Phone);
            Assert.Equal((encoder, "yuv420p"), (After(args, "-c:v"), After(args, "-pix_fmt")));
            Assert.DoesNotContain("arib-std-b67", args); // no HDR tag on the encoder's side
        }
    }

    /// <summary>
    /// FFmpeg 9 writes what the frames say about the HDR picture into the converted file; 6.1 doesn't, so only this test
    /// sees it there. Before the tone mapping: FFmpeg 6.1 reads the light level there and 9 doesn't, so the same file
    /// would come out in two ways.
    /// </summary>
    [Fact]
    public void What_describes_the_HDR_picture_is_dropped_before_the_tone_mapping_and_captions_are_kept()
    {
        var steps = MediaEncoding.ToSdrFilter(Phone).Split(',').ToList();
        var dropped = steps.Where(s => s.StartsWith("sidedata", StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { 11, 14, 17, 23, 24, 25, 26 }.Select(type => $"sidedata=mode=delete:type={type}"), dropped);
        Assert.True(steps.IndexOf(dropped[^1]) < steps.FindIndex(s => s.StartsWith("zscale", StringComparison.Ordinal)));
    }

    [Fact]
    public void Colours_the_file_does_not_name_are_filled_in_and_named_on_every_frame()
    {
        string Tags(VideoColor color) => MediaEncoding.ToSdrFilter(Phone with { Color = color }).Split(',').Single(s => s.StartsWith("setparams", StringComparison.Ordinal));

        Assert.Equal("setparams=color_primaries=bt2020:color_trc=arib-std-b67:colorspace=bt2020nc", Tags(Hlg));
        Assert.Equal("setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc", Tags(new(null, "smpte2084", null, null)));
        Assert.Equal("setparams=color_primaries=smpte432:color_trc=smpte2084:colorspace=bt709", Tags(new("smpte432", "smpte2084", "bt709", "pc")));
        Assert.Equal("setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=ictcp", Tags(new("smpte432", "smpte2084", "ictcp", "tv")));
        // zscale has no way from these: constant luminance with PQ, and names it doesn't know.
        Assert.Equal("setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc", Tags(new("reserved", "smpte2084", "bt2020c", "tv")));
        // RGB pictures have no matrix.
        Assert.Contains("colorspace=gbr", MediaEncoding.ToSdrFilter(Phone with { PixelFormat = "gbrp10le" }), StringComparison.Ordinal);
        Assert.Contains("colorspace=bt2020nc", MediaEncoding.ToSdrFilter(Phone with { Color = Hlg with { Matrix = "gbr" } }), StringComparison.Ordinal);
    }

    /// <summary>
    /// FFmpeg 9's scale filter, which FFmpeg also puts in for another pixel format, refuses these matrices: the first
    /// step of every chain calls them BT.2020's, which changes no pixel, and zscale gets the real one.
    /// </summary>
    [Theory]
    [InlineData("ictcp", true)]
    [InlineData("bt2020c", true)]
    [InlineData("bt2020nc", false)]
    [InlineData(null, false)]
    public void A_matrix_that_scale_refuses_is_renamed_before_the_first_filter(string? matrix, bool renamed)
    {
        const string First = "setparams=colorspace=bt2020nc,";
        var video = Phone with { Color = Hlg with { Matrix = matrix } };
        bool Renamed(IReadOnlyList<string> args, string option = "-vf") => After(args, option).Contains(First, StringComparison.Ordinal);
        Assert.Equal(renamed, After(Args("mp4", new MediaOptions { MaxHeight = 720 }, video), "-vf").StartsWith(First, StringComparison.Ordinal));
        Assert.Equal(renamed, Renamed(Args("mov", new MediaOptions { VideoCodec = VideoCodec.Hap }, video)));
        Assert.Equal(renamed, Renamed(Args("webp", new MediaOptions(), video)));
        Assert.Equal(renamed, Renamed(MediaJoining.EncodeVideos([("a.mov", Clip(video)), ("b.mov", Clip(Sdr))], "out.mp4", new MediaOptions(), "libx264", "work"), "-filter_complex"));
        var edit = new ClipEdit { Parts = [new ClipPart { Start = 0, End = 1 }, new ClipPart { Start = 2, End = 3 }] };
        Assert.Equal(renamed, Renamed(MediaEncoding.ClipEditArguments("in.mov", "out.mp4", "mp4", edit, new MediaOptions(), Clip(video)), "-filter_complex"));
        // Not where the HDR stays: the file keeps its own matrix.
        Assert.DoesNotContain(First, string.Join(' ', Args("mp4", new MediaOptions { VideoCodec = VideoCodec.Hevc, Quality = MediaQuality.Small }, video)), StringComparison.Ordinal);
    }

    [Fact]
    public void Hardware_encoders_get_a_converted_video_in_8_bits_from_system_memory()
    {
        var always = new MediaOptions { HardwareEncoding = true, VideoCodec = VideoCodec.Hevc, HdrVideo = HdrVideo.AlwaysSdr };
        var nvenc = new HardwareEncoder("hevc_nvenc", HardwareApi.Nvenc);
        // Kept HDR stays on the chip; converted, the pictures are needed in system memory.
        Assert.Contains("cuda", Args("mkv", new MediaOptions { HardwareEncoding = true, VideoCodec = VideoCodec.Hevc, Quality = MediaQuality.Small }, Phone, nvenc));
        var args = Args("mp4", always, Phone, nvenc);
        Assert.DoesNotContain("cuda", args);
        Assert.True(Converts(args));
        Assert.Equal(("hevc_nvenc", "main", "nv12"), (After(args, "-c:v"), After(args, "-profile:v"), After(args, "-pix_fmt")));
        Assert.DoesNotContain("arib-std-b67", args);
        Assert.False(HardwareVideo.TenBit("hevc", MediaEncoding.AsEncoded("mp4", always, Phone)));
        Assert.True(HardwareVideo.TenBit("hevc", MediaEncoding.AsEncoded("mp4", new MediaOptions { VideoCodec = VideoCodec.Hevc }, Phone)));

        // VA-API takes the converted pictures into the chip's memory last.
        var vaapi = After(Args("mp4", always, Phone, new HardwareEncoder("hevc_vaapi", HardwareApi.Vaapi)), "-vf");
        Assert.EndsWith(",format=yuv420p,format=nv12,hwupload", vaapi, StringComparison.Ordinal);
    }

    [Fact]
    public void Gif_converts_in_both_passes()
    {
        var passes = MediaEncoding.Plan("in.mov", "out.gif", "gif", new MediaOptions(), Clip(Phone), "work");
        Assert.Equal(2, passes.Count);
        Assert.All(passes, pass => Assert.True(Converts(pass.Arguments)));
    }

    [Fact]
    public void Transparency_is_kept_where_the_target_keeps_it()
    {
        var alpha = Phone with { Codec = "prores", PixelFormat = "yuva444p10le" };
        var vp9 = Args("webm", new MediaOptions(), alpha);
        Assert.Equal("yuva420p", After(vp9, "-pix_fmt"));
        Assert.Contains("gbrapf32le", After(vp9, "-vf"), StringComparison.Ordinal);
        Assert.EndsWith(",format=yuva444p,format=yuva420p", After(vp9, "-vf"), StringComparison.Ordinal);
        Assert.All(MediaEncoding.Plan("in.mov", "out.gif", "gif", new MediaOptions(), Clip(alpha), "work"),
            pass => Assert.Contains("gbrapf32le", After(pass.Arguments, "-filter_complex"), StringComparison.Ordinal));
        Assert.EndsWith(",format=gbrap", After(Args("mov", new MediaOptions { VideoCodec = VideoCodec.HapAlpha }, alpha), "-vf"), StringComparison.Ordinal);
    }

    // ───────────────────────── Clips and joins ─────────────────────────

    [Fact]
    public void Clips_are_converted_part_by_part()
    {
        Assert.True(Converts(Args("mp4", new MediaOptions(), Phone, clip: new ClipRange(1, 2))));
        Assert.False(Converts(Args("mp4", new MediaOptions { VideoCodec = VideoCodec.Hevc }, Phone, clip: new ClipRange(1, 2))));

        var edit = new ClipEdit { Parts = [new ClipPart { Start = 0, End = 1 }, new ClipPart { End = 1, Blank = true }, new ClipPart { Start = 2, End = 3 }] };
        string Graph(MediaOptions options, out List<string> args)
        {
            args = MediaEncoding.ClipEditArguments("in.mov", "out.mp4", "mp4", edit, options, Clip(Phone));
            return After(args, "-filter_complex");
        }
        // Two parts of the video are converted; the pause between them is black already.
        Assert.Equal(2, Graph(new MediaOptions(), out _).Split("tonemap=tonemap").Length - 1);
        Assert.DoesNotContain("tonemap", Graph(new MediaOptions { VideoCodec = VideoCodec.Hevc }, out _), StringComparison.Ordinal);
        Assert.Contains("tonemap", Graph(new MediaOptions { VideoCodec = VideoCodec.Hevc, HdrVideo = HdrVideo.AlwaysSdr }, out var hevc), StringComparison.Ordinal);
        Assert.Equal("yuv420p", After(hevc, "-pix_fmt"));
        Assert.DoesNotContain("yuv420p10le", After(hevc, "-filter_complex"), StringComparison.Ordinal);
    }

    [Fact]
    public void Joined_clips_end_up_in_one_kind_of_colour()
    {
        static int Converted(List<string> args) => After(args, "-filter_complex").Split("tonemap=tonemap").Length - 1;
        List<string> Join(MediaOptions options, string encoder, params VideoStreamInfo[] clips) =>
            MediaJoining.EncodeVideos([.. clips.Select((c, i) => ($"{i}.mov", Clip(c)))], "out.mp4", options, encoder, "work");
        var hevc = new MediaOptions { VideoCodec = VideoCodec.Hevc };

        // H.264 holds no HDR: every HDR clip is converted, the SDR one left alone.
        Assert.Equal(2, Converted(Join(new MediaOptions(), "libx264", Phone, Sdr, Phone)));
        // HEVC keeps HDR when every clip has the same; mixed, one file can only be tagged one way, so it is SDR.
        var same = Join(hevc, "libx265", Phone, Phone);
        Assert.Equal((0, "arib-std-b67"), (Converted(same), After(same, "-color_trc")));
        var mixed = Join(hevc, "libx265", Phone, Sdr);
        Assert.Equal((1, "yuv420p"), (Converted(mixed), After(mixed, "-pix_fmt")));
        Assert.DoesNotContain("arib-std-b67", mixed);
        var pq = Phone with { Color = Hlg with { Transfer = "smpte2084" } };
        Assert.Equal(2, Converted(Join(hevc, "libx265", Phone, pq)));
        // The person's own choice stands, and a clip this FFmpeg can't convert is joined as before.
        Assert.Equal(0, Converted(Join(new MediaOptions { HdrVideo = HdrVideo.KeepHdr }, "libx264", Phone, Sdr)));
        Assert.Equal(1, Converted(Join(new MediaOptions { VideoCodec = VideoCodec.Hevc, HdrVideo = HdrVideo.AlwaysSdr }, "libx265", Phone)));
        Assert.Equal(0, Converted(Join(new MediaOptions(), "libx264", Phone with { CanToneMap = false }, Sdr)));
        // The converted clips decide the tags, also behind one that is only Dolby Vision: FFmpeg takes the file's from
        // the first clip's frames, so these are named SDR as well. Not where no clip can be converted.
        var dolby = pq with { CanToneMap = false, DolbyVisionOnly = true };
        const string Named = "format=yuv420p,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709,";
        var behind = Join(hevc, "libx265", dolby, Phone);
        Assert.DoesNotContain("smpte2084", behind);
        Assert.Contains(Named, After(behind, "-filter_complex"), StringComparison.Ordinal);
        // Such a clip often carries no colour tags at all.
        Assert.Contains(Named, After(Join(hevc, "libx265", dolby with { Color = null }, Phone), "-filter_complex"), StringComparison.Ordinal);
        Assert.DoesNotContain(Named, After(Join(new MediaOptions(), "libx264", dolby, Sdr), "-filter_complex"), StringComparison.Ordinal);
        Assert.DoesNotContain(Named, After(Join(new MediaOptions(), "libx264", Sdr, Phone), "-filter_complex"), StringComparison.Ordinal);
    }

    // ───────────────────────── Dolby Vision ─────────────────────────

    [Theory]
    [InlineData(5, 0, true)]
    [InlineData(10, 0, true)]
    [InlineData(8, 4, false)] // iPhone: HLG inside
    [InlineData(8, 1, false)] // HDR10 inside
    [InlineData(7, 6, false)] // Ultra HD Blu-ray
    [InlineData(10, 4, false)]
    public void Dolby_Vision_without_an_ordinary_picture_inside_is_told_apart(int profile, int compatibility, bool only)
    {
        var info = MediaInfo.Parse($$"""
            { "streams": [ { "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p10le",
                "color_transfer": "smpte2084", "side_data_list": [
                  { "side_data_type": "DOVI configuration record", "dv_profile": {{profile}}, "dv_bl_signal_compatibility_id": {{compatibility}} },
                  { "side_data_type": "Display Matrix", "rotation": -90 } ] } ] }
            """);
        Assert.Equal((only, -90), (info.Video!.DolbyVisionOnly, info.Video.Rotation));
    }

    [Fact]
    public void Only_an_FFmpeg_known_to_have_the_filters_converts()
    {
        var hdr = Clip(Phone with { CanToneMap = false });
        bool Can(MediaInfo info, params string[]? filters) => info.WithToneMapping(filters?.ToHashSet()).Video!.CanToneMap;
        Assert.True(Can(hdr, "scale", "zscale", "tonemap"));
        Assert.False(Can(hdr, "scale"));
        Assert.False(Can(hdr, "zscale"));
        Assert.False(Can(hdr, null)); // the list couldn't be read
        Assert.False(Can(Clip(Sdr), "zscale", "tonemap"));
        Assert.False(Can(Clip(hdr.Video! with { DolbyVisionOnly = true }), "zscale", "tonemap"));
    }

    // ───────────────────────── Real conversions ─────────────────────────

    private static readonly bool HasZscale = Tools is { } tools && FfmpegConverter.HasFilter(tools.Ffmpeg, "zscale");

    private static void SkipUnlessInstalled() => ExactSeekTests.SkipUnlessInstalled();

    private static void SkipUnlessItConverts()
    {
        SkipUnlessInstalled();
        // Where CI requires FFmpeg, it means one that converts.
        Assert.True(HasZscale || !ExactSeekTests.Required, "FILEE_TEST_FFMPEG is required, but this FFmpeg has no zscale filter.");
        Assert.SkipUnless(HasZscale, "The FFmpeg in use has no zscale filter");
    }

    private static async Task<string> RunAsync(string program, params string[] args)
    {
        var result = await ProcessRunner.RunAsync(program, args, TimeSpan.FromMinutes(2), Ct);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return result.StandardOutput;
    }

    /// <summary>
    /// An HDR clip like a phone's (HLG) or a camera's (PQ with HDR10's brightness data), half a second long.
    /// </summary>
    /// <param name="tags">x265's colour tags; the transfer alone leaves the others out.</param>
    private async Task<string> HdrClipAsync(string name, string transfer, string? tags = null, string source = "testsrc2=size=322x182:rate=10:duration=0.5",
        bool sound = false)
    {
        Assert.SkipUnless(ExactSeekTests.Required || (await FfmpegConverter.EncodersOfAsync(Tools!.Value.Ffmpeg))?.Contains("libx265") == true,
            "The FFmpeg in use has no x265 to make an HDR video with");
        var path = Path.Combine(fx.NewFolder(), name);
        tags ??= $"colorprim=bt2020:transfer={transfer}:colormatrix=bt2020nc";
        if (transfer == "smpte2084")
            tags += ":hdr10=1:max-cll=1000,400:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1)";
        await RunAsync(Tools!.Value.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", source,
            .. sound ? new[] { "-f", "lavfi", "-i", "sine=duration=1", "-c:a", "aac", "-shortest" } : [],
            "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "log-level=error:" + tags, "-pix_fmt", "yuv420p10le", path]);
        return path;
    }

    private async Task<string> ConvertAsync(string input, string target, MediaOptions? media = null)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target, Media = media ?? new MediaOptions() });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    /// <summary>The first video stream, with what its first frame carries beside the picture.</summary>
    private static async Task<(string? Codec, string? Pixels, string? Transfer, string? Matrix, string? Primaries, string SideData)> LookAsync(string file)
    {
        var json = await RunAsync(Tools!.Value.Ffprobe, "-v", "error", "-select_streams", "V:0", "-read_intervals", "%+#1", "-show_streams", "-show_frames", "-of", "json", file);
        using var document = JsonDocument.Parse(json);
        var stream = document.RootElement.GetProperty("streams")[0];
        string? Text(string name) => stream.TryGetProperty(name, out var value) ? value.GetString() : null;
        var sideData = new[] { stream, document.RootElement.GetProperty("frames")[0] }
            .Where(e => e.TryGetProperty("side_data_list", out _))
            .SelectMany(e => e.GetProperty("side_data_list").EnumerateArray())
            .Select(d => d.GetProperty("side_data_type").GetString());
        return (Text("codec_name"), Text("pix_fmt"), Text("color_transfer"), Text("color_space"), Text("color_primaries"), string.Join(", ", sideData));
    }

    /// <summary>The colour (0-255) of the pixel at a part of the first frame's width and height.</summary>
    private static async Task<(int R, int G, int B)> PixelAsync(string file, double x, double y)
    {
        var png = file + ".png";
        await RunAsync(Tools!.Value.Ffmpeg, "-hide_banner", "-nostdin", "-v", "error", "-y", "-i", file, "-frames:v", "1", "-pix_fmt", "rgb24", png);
        using var picture = new ImageMagick.MagickImage(png);
        using var pixels = picture.GetPixels();
        var color = pixels.GetPixel((int)(picture.Width * x), (int)(picture.Height * y)).ToColor()!;
        return (color.R, color.G, color.B);
    }

    private static readonly string[] HdrData = ["Mastering", "Content light", "Ambient", "Dolby", "DOVI", "HDR"];

    [Theory]
    [InlineData("arib-std-b67", "mp4", VideoCodec.Default, HdrVideo.Automatic, "h264")]
    [InlineData("smpte2084", "mp4", VideoCodec.Default, HdrVideo.Automatic, "h264")]
    [InlineData("smpte2084", "mp4", VideoCodec.Hevc, HdrVideo.AlwaysSdr, "hevc")]
    [InlineData("smpte2084", "mp4", VideoCodec.Av1, HdrVideo.AlwaysSdr, "av1")]
    [InlineData("smpte2084", "webm", VideoCodec.Default, HdrVideo.Automatic, "vp9")]
    public async Task An_HDR_video_becomes_an_ordinary_one(string transfer, string target, VideoCodec codec, HdrVideo choice, string written)
    {
        SkipUnlessItConverts();
        var output = await ConvertAsync(await HdrClipAsync("hdr.mkv", transfer), target,
            new MediaOptions { VideoCodec = codec, HdrVideo = choice, Quality = MediaQuality.Small });
        var video = await LookAsync(output);
        Assert.Equal((written, "yuv420p", "bt709", "bt709", "bt709"), (video.Codec, video.Pixels, video.Transfer, video.Matrix, video.Primaries));
        Assert.All(HdrData, name => Assert.DoesNotContain(name, video.SideData, StringComparison.Ordinal));
    }

    /// <summary>
    /// The colours themselves: a strong red in BT.2020 HLG shown as if it were ordinary video is a dull one, and a tag
    /// alone would leave it so.
    /// </summary>
    [Theory]
    [InlineData("mp4")]
    [InlineData("webm")]
    [InlineData("gif")]
    [InlineData("apng")]
    [InlineData("webp")]
    [InlineData("mpg")]
    [InlineData("y4m")]
    [InlineData("ivf")]
    [InlineData("nut")]
    public async Task Converted_colours_are_strong_again(string target)
    {
        SkipUnlessItConverts();
        var source = await HdrClipAsync("red.mkv", "arib-std-b67", source: "color=c=0xB04040:size=320x180:rate=10:duration=0.5");
        // Small, since at the other qualities the HEVC source is copied into MP4 with its HDR.
        var (r, g, _) = await PixelAsync(await ConvertAsync(source, target, new MediaOptions { Quality = MediaQuality.Small }), 0.5, 0.5);
        Assert.True(r - g > 150, $"{target}: red {r}, green {g}");
        if (target != "mp4")
            return;
        var kept = await ConvertAsync(source, target, new MediaOptions { Quality = MediaQuality.Small, HdrVideo = HdrVideo.KeepHdr });
        Assert.Equal("arib-std-b67", (await LookAsync(kept)).Transfer);
        (r, g, _) = await PixelAsync(kept, 0.5, 0.5);
        Assert.True(r - g < 140, $"as it was: red {r}, green {g}");
    }

    private const string Greys = "color=c=0x404040:size=320x180:rate=10:duration=0.3,drawbox=x=106:w=108:h=180:color=0x808080:t=fill,"
        + "drawbox=x=214:w=106:h=180:color=0xC0C0C0:t=fill";

    /// <summary>
    /// The brightness from dark to light, as FFmpeg 6.1 gives it: a wrong range, light level or curve moves at least one
    /// of the three greys.
    /// </summary>
    [Theory]
    [InlineData("arib-std-b67", 62, 123, 190)]
    [InlineData("smpte2084", 48, 152, 253)]
    public async Task Converted_greys_have_the_right_brightness(string transfer, int dark, int middle, int light)
    {
        SkipUnlessItConverts();
        var output = await ConvertAsync(await HdrClipAsync("greys.mkv", transfer, source: Greys), "mp4", new MediaOptions { Quality = MediaQuality.Small });
        foreach (var (x, expected) in new[] { (0.15, dark), (0.5, middle), (0.85, light) })
        {
            var (r, g, b) = await PixelAsync(output, x, 0.5);
            Assert.All(new[] { r, g, b }, value => Assert.InRange(value, expected - 8, expected + 8));
        }
        Assert.Equal("tv", (await RunAsync(Tools!.Value.Ffprobe, "-v", "error", "-select_streams", "V:0", "-show_entries", "stream=color_range",
            "-of", "csv=p=0", output)).Trim());
    }

    /// <summary>One curve for every PQ video, whatever light level it states and whatever FFmpeg makes of that.</summary>
    [Fact]
    public async Task The_light_level_a_PQ_video_states_changes_nothing()
    {
        SkipUnlessItConverts();
        async Task<int> MiddleAsync(int level) =>
            (await PixelAsync(await ConvertAsync(await HdrClipAsync("level.mkv", "", $"colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:hdr10=1:max-cll={level},100",
                Greys), "mp4", new MediaOptions { Quality = MediaQuality.Small }), 0.5, 0.5)).G;
        var (low, high) = (await MiddleAsync(400), await MiddleAsync(4000));
        Assert.True(Math.Abs(low - high) <= 2, $"400 nits: {low}, 4000 nits: {high}");
    }

    [Theory]
    [InlineData("gif")]
    [InlineData("webm")]
    public async Task A_transparent_HDR_video_stays_transparent(string target)
    {
        SkipUnlessItConverts();
        var source = Path.Combine(fx.NewFolder(), "logo.mov");
        await RunAsync(Tools!.Value.Ffmpeg, "-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi",
            "-i", "color=c=orange@1:size=80x80:rate=10:duration=0.3,format=yuva444p10le,pad=160:160:40:40:color=black@0,"
                + "setparams=color_primaries=bt2020:color_trc=arib-std-b67:colorspace=bt2020nc",
            "-c:v", "prores_ks", "-profile:v", "4444", "-pix_fmt", "yuva444p10le",
            "-color_primaries", "bt2020", "-color_trc", "arib-std-b67", "-colorspace", "bt2020nc", source);
        Assert.True((await MediaInfo.ProbeAsync(Tools!.Value.Ffprobe, source, Ct)).Video is { IsHdr: true, HasAlpha: true });
        var converted = await ConvertAsync(source, target);
        // Through FFmpeg, which puts a trimmed GIF frame back in its place; its own VP9 decoder doesn't read transparency.
        var picture = Path.Combine(fx.NewFolder(), "frame.png");
        string[] decoder = target == "webm" ? ["-c:v", "libvpx-vp9"] : [];
        await RunAsync(Tools!.Value.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. decoder, "-i", converted,
            "-frames:v", "1", "-pix_fmt", "rgba", picture]);
        using var frame = new ImageMagick.MagickImage(picture);
        using var pixels = frame.GetPixels();
        Assert.Equal((160u, 160u), (frame.Width, frame.Height));
        Assert.Equal((0, 255), (pixels.GetPixel(2, 2).ToColor()!.A, pixels.GetPixel(80, 80).ToColor()!.A));
    }

    /// <summary>A stretch cut from an HDR video is copied, and stays HDR unless "Always SDR" says otherwise.</summary>
    [Fact]
    public async Task A_copied_clip_keeps_its_HDR()
    {
        SkipUnlessInstalled();
        var hdr = await HdrClipAsync("hdr.mp4", "arib-std-b67", source: "testsrc2=size=320x180:rate=10:duration=3");
        var media = new MediaOptions { Clip = new ClipEdit { Parts = [new() { Start = 0.5, End = 1.5 }] } };
        var clip = await LookAsync(await ConvertAsync(hdr, "mp4", media));
        Assert.Equal(("hevc", "yuv420p10le", "arib-std-b67"), (clip.Codec, clip.Pixels, clip.Transfer));
    }

    [Theory]
    [InlineData("transfer=arib-std-b67")]
    [InlineData("transfer=smpte2084")]
    [InlineData("colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020c")]
    [InlineData("colorprim=smpte432:transfer=smpte2084:colormatrix=ictcp")]
    [InlineData("colorprim=bt2020:transfer=arib-std-b67:colormatrix=bt2020nc:range=full")]
    public async Task Missing_or_unusual_colour_tags_do_not_stop_a_conversion(string tags)
    {
        SkipUnlessItConverts();
        var output = await ConvertAsync(await HdrClipAsync("odd.mkv", "", tags), "mp4", new MediaOptions { Quality = MediaQuality.Small });
        Assert.Equal("bt709", (await LookAsync(output)).Transfer);
    }

    /// <summary>
    /// A portrait phone video scaled to a picture's width can have an odd height (853 here), which zscale refuses in
    /// 4:2:0. Video targets have even sizes only.
    /// </summary>
    [Theory]
    [InlineData("gif")]
    [InlineData("apng")]
    public async Task A_portrait_phone_video_is_converted_at_an_odd_size(string target)
    {
        SkipUnlessItConverts();
        var source = await HdrClipAsync("portrait.mkv", "arib-std-b67", source: "color=c=0xB04040:size=1080x1920:rate=10:duration=0.3");
        var (r, g, _) = await PixelAsync(await ConvertAsync(source, target), 0.5, 0.5);
        Assert.True(r - g > 150, $"{target}: red {r}, green {g}");
    }

    /// <summary>
    /// Every pair of names the filter passes on, so none of them can stop a conversion that worked before.
    /// </summary>
    [Fact]
    public async Task Every_colour_name_passed_on_is_one_zscale_reads()
    {
        SkipUnlessItConverts();
        // A few runs: each pair is a small picture of its own, and they follow each other. All in one would be longer
        // than a command line on Windows may be.
        var chains = (from transfer in new[] { "smpte2084", "arib-std-b67" }
                      from primaries in MediaEncoding.ReadablePrimaries
                      from read in MediaEncoding.ReadableMatrices.Select(m => (Matrix: m, Pixels: "yuv420p10le")).Append((Matrix: "gbr", Pixels: "gbrp10le"))
                      let video = Phone with { PixelFormat = read.Pixels, Color = new(primaries, transfer, read.Matrix, "tv") }
                      select $"color=gray:size=16x16:rate=10:duration=0.1,format={read.Pixels},{MediaEncoding.ToSdrFilter(video)}").ToList();
        foreach (var some in chains.Chunk(24))
        {
            var graph = string.Join(';', some.Select((chain, i) => $"{chain}[v{i}]"))
                + $";{string.Concat(some.Select((_, i) => $"[v{i}]"))}concat=n={some.Length}";
            await RunAsync(Tools!.Value.Ffmpeg, "-hide_banner", "-nostdin", "-v", "error", "-xerror", "-filter_complex", graph, "-f", "null", "-");
        }
    }

    [Fact]
    public async Task Clips_and_joins_of_an_HDR_video_are_converted()
    {
        SkipUnlessItConverts();
        var hdr = await HdrClipAsync("hdr.mp4", "arib-std-b67", source: "testsrc2=size=320x180:rate=10:duration=3");
        var always = new MediaOptions { HdrVideo = HdrVideo.AlwaysSdr };

        // One stretch, which would have been copied, and one in parts.
        foreach (var parts in new List<ClipPart>[] { [new() { Start = 0.5, End = 1.5 }], [new() { Start = 0, End = 1 }, new() { Start = 2, End = 3 }] })
        {
            always.Clip = new ClipEdit { Parts = parts };
            var clip = await LookAsync(await ConvertAsync(hdr, "mp4", always));
            Assert.Equal(("h264", "bt709"), (clip.Codec, clip.Transfer));
        }

        var sdr = Path.Combine(fx.NewFolder(), "sdr.mp4");
        await RunAsync(Tools!.Value.Ffmpeg, "-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=1",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", sdr);
        var joined = Path.Combine(fx.NewFolder(), "joined.mp4");
        await new FfmpegConverter().JoinAsync([hdr, sdr], joined, "mp4", new Preset { TargetFormat = "mp4", Media = { VideoCodec = VideoCodec.Hevc } },
            fx.NewFolder(), null, Ct);
        var video = await LookAsync(joined);
        Assert.Equal(("hevc", "yuv420p", "bt709"), (video.Codec, video.Pixels, video.Transfer));
    }

    /// <summary>One that is only Dolby Vision can't be converted, but it doesn't make the others' file an HDR one.</summary>
    [Theory]
    [InlineData(VideoCodec.Default)]
    [InlineData(VideoCodec.Hevc)]
    public async Task A_join_that_starts_with_an_unconvertible_clip_is_still_tagged_SDR(VideoCodec codec)
    {
        SkipUnlessItConverts();
        var (dolby, phone) = (await HdrClipAsync("dolby.mp4", "smpte2084"), await HdrClipAsync("phone.mp4", "arib-std-b67"));
        var joined = Path.Combine(fx.NewFolder(), "joined.mp4");
        var converter = new FfmpegConverter()
        {
            Probed = info => info.Video!.Color!.Transfer == "smpte2084"
                ? info with { Video = info.Video with { CanToneMap = false, DolbyVisionOnly = true } } : info,
        };
        await converter.JoinAsync([dolby, phone], joined, "mp4",
            new Preset { TargetFormat = "mp4", Media = { VideoCodec = codec, Quality = MediaQuality.Small } }, fx.NewFolder(), null, Ct);
        var video = await LookAsync(joined);
        Assert.Equal(("bt709", "bt709", "bt709"), (video.Transfer, video.Matrix, video.Primaries));
        Assert.All(HdrData, name => Assert.DoesNotContain(name, video.SideData, StringComparison.Ordinal));
    }

    /// <summary>The software retry after a graphics chip failed, and an encode held to a size, convert as well.</summary>
    [Theory]
    [InlineData(true, VideoCodec.Default)]
    [InlineData(true, VideoCodec.Hevc)]
    [InlineData(false, VideoCodec.Default)]
    public async Task A_second_way_to_encode_converts_too(bool chipFails, VideoCodec codec)
    {
        SkipUnlessItConverts();
        var folder = fx.NewFolder();
        var hdr = await HdrClipAsync("hdr.mp4", "arib-std-b67", source: "testsrc2=size=640x360:rate=25:duration=3");
        var media = chipFails ? new MediaOptions { HardwareEncoding = true, Quality = MediaQuality.Small, VideoCodec = codec, HdrVideo = HdrVideo.AlwaysSdr }
            : new MediaOptions { MaxSizeMb = 0.1 };
        var logger = new HardwareEncodingTests.ListLogger();
        var asked = false;
        var converter = new FfmpegConverter(logger)
        {
            SelectHardware = (_, name, tenBit, _, _) =>
            {
                Assert.False(tenBit); // the chip gets the converted picture, not the 10-bit one
                asked = true;
                return Task.FromResult<HardwareEncoder?>(new HardwareEncoder($"{name}_filee_missing", HardwareApi.Nvenc));
            },
        };
        var output = Path.Combine(folder, "out.mp4");
        await converter.ConvertAsync(new ConversionStep(hdr, "mp4", "mp4", new Preset { TargetFormat = "mp4", Media = media },
            new SinglePath(output), folder), null, Ct);
        var video = await LookAsync(output);
        Assert.Equal((codec == VideoCodec.Hevc ? "hevc" : "h264", "yuv420p", "bt709"), (video.Codec, video.Pixels, video.Transfer));
        Assert.Equal(chipFails, asked);
        Assert.Equal(chipFails, logger.Entries.Any(e => e.Message.Contains("_filee_missing", StringComparison.Ordinal)));
    }

    /// <summary>The conversion takes several times as long as a plain encode, so Cancel has to reach into it.</summary>
    [Fact]
    public async Task Cancelling_stops_a_conversion_and_leaves_no_file()
    {
        SkipUnlessItConverts();
        var folder = fx.NewFolder();
        var hdr = await HdrClipAsync("long.mp4", "arib-std-b67", source: "color=gray:size=1280x720:rate=30:duration=10");
        var output = Path.Combine(folder, "out.mp4");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelled = new System.Diagnostics.Stopwatch();
        var progress = new CancelAt(0.05, () =>
        {
            cancelled.Start();
            cancellation.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new FfmpegConverter().ConvertAsync(new ConversionStep(hdr, "mp4", "mp4",
            new Preset { TargetFormat = "mp4", Media = { Quality = MediaQuality.Small } }, new SinglePath(output), folder), progress, cancellation.Token));
        Assert.True(cancelled.IsRunning, "It ended before any progress was reported");
        Assert.True((await MediaInfo.ProbeAsync(Tools!.Value.Ffprobe, hdr, Ct)).Video!.CanToneMap);
        Assert.True(cancelled.Elapsed < TimeSpan.FromSeconds(5), $"It went on for {cancelled.Elapsed} after Cancel");
        Assert.False(File.Exists(output));
    }

    private sealed class CancelAt(double at, Action cancel) : IProgress<double>
    {
        private bool _done;

        public void Report(double value)
        {
            if (_done || value < at)
                return;
            _done = true;
            cancel();
        }
    }

    [Fact]
    public async Task Without_zscale_the_video_is_converted_as_before()
    {
        SkipUnlessInstalled();
        Assert.SkipWhen(HasZscale, "The FFmpeg in use has the zscale filter");
        var hdr = await HdrClipAsync("hdr.mp4", "arib-std-b67");
        Assert.False((await MediaInfo.ProbeAsync(Tools!.Value.Ffprobe, hdr, Ct)).Video!.CanToneMap);
        Assert.Equal("h264", (await LookAsync(await ConvertAsync(hdr, "mp4", new MediaOptions { Quality = MediaQuality.Small }))).Codec);
        await ConvertAsync(hdr, "gif");
    }

    /// <summary>
    /// What a person learns of an HDR video that wasn't converted: the log names one this FFmpeg can't convert wherever
    /// the preset wanted SDR, also of a copy; one that is only Dolby Vision has a notice, but not on a copy, which still
    /// plays right.
    /// </summary>
    [Theory]
    [InlineData("whole", "Small", HdrVideo.Automatic, true)]
    [InlineData("whole", "Small", HdrVideo.KeepHdr, false)]
    [InlineData("whole", "High", HdrVideo.Automatic, false)] // copied, HDR as wanted
    [InlineData("whole", "High", HdrVideo.AlwaysSdr, true)] // copied, though SDR was wanted
    [InlineData("gif", "High", HdrVideo.Automatic, true)]
    [InlineData("mp3", "High", HdrVideo.AlwaysSdr, false)]
    [InlineData("upright", "High", HdrVideo.Automatic, false)] // stays HEVC with its HDR
    [InlineData("upright", "High", HdrVideo.AlwaysSdr, true)]
    [InlineData("clip", "High", HdrVideo.Automatic, false)]
    [InlineData("clip", "High", HdrVideo.AlwaysSdr, true)]
    [InlineData("exact clip", "High", HdrVideo.Automatic, true)]
    [InlineData("clip in parts", "High", HdrVideo.Automatic, true)]
    [InlineData("join", "High", HdrVideo.Automatic, false)]
    [InlineData("join", "High", HdrVideo.AlwaysSdr, true)]
    [InlineData("join", "Small", HdrVideo.Automatic, true)]
    [InlineData("mixed HEVC join", "Small", HdrVideo.Automatic, true)]
    [InlineData("HEVC join", "Small", HdrVideo.Automatic, false)]
    public async Task An_unconverted_video_is_told_of(string how, string quality, HdrVideo choice, bool logged)
    {
        SkipUnlessInstalled();
        var (log, notices) = await ToldAsync(how, quality, choice, info => info with { Video = info.Video! with { CanToneMap = false } });
        Assert.Equal(logged, log);
        Assert.Empty(notices);

        var copied = quality == "High" && how is "whole" or "clip" or "join" && quality == "High";
        (log, notices) = await ToldAsync(how, quality, choice, info => info.Video!.IsHdr
            ? info with { Video = info.Video with { CanToneMap = false, DolbyVisionOnly = true } } : info);
        Assert.False(log);
        Assert.Equal(copied || how == "mp3" ? [] : ["notice.dolby_vision_colors"], notices);
    }

    /// <summary>A file shows one notice, the last: lost subtitles count for more than colours one can see.</summary>
    [Fact]
    public async Task Lost_subtitles_are_told_of_before_wrong_colours()
    {
        SkipUnlessInstalled();
        var (_, notices) = await ToldAsync("whole", "Small", HdrVideo.Automatic, info => info with
        {
            Video = info.Video! with { CanToneMap = false, DolbyVisionOnly = true },
            SubtitleStreams = [new SubtitleStreamInfo(1, "hdmv_pgs_subtitle", null)],
        });
        Assert.Equal("notice.picture_subtitles_left_out", notices[^1]);
    }

    private async Task<(bool Logged, List<string> Notices)> ToldAsync(string how, string quality, HdrVideo choice, Func<MediaInfo, MediaInfo> probed)
    {
        var hdr = await HdrClipAsync("hdr.mp4", "arib-std-b67", source: "testsrc2=size=320x180:rate=10:duration=1", sound: true);
        var folder = fx.NewFolder();
        if (how == "upright")
        {
            var sideways = Path.Combine(folder, "phone.mp4");
            await RunAsync(Tools!.Value.Ffmpeg, "-hide_banner", "-nostdin", "-v", "error", "-y", "-display_rotation", "90", "-i", hdr, "-c", "copy", sideways);
            hdr = sideways;
        }
        var target = how is "gif" or "mp3" ? how : "mp4";
        var preset = new Preset
        {
            TargetFormat = target,
            Media =
            {
                Quality = Enum.Parse<MediaQuality>(quality), HdrVideo = choice, TurnUpright = how == "upright", ExactCut = how == "exact clip",
                VideoCodec = how.Contains("HEVC", StringComparison.Ordinal) ? VideoCodec.Hevc : VideoCodec.Default,
            },
        };
        if (how.Contains("clip", StringComparison.Ordinal))
            preset.Media.Clip = new ClipEdit
            {
                Parts = how == "clip in parts" ? [new() { Start = 0, End = 0.3 }, new() { Start = 0.6, End = 0.9 }] : [new() { Start = 0, End = 0.6 }],
            };
        var logger = new HardwareEncodingTests.ListLogger();
        var converter = new FfmpegConverter(logger) { Probed = probed };
        var output = Path.Combine(folder, "out." + target);
        List<string> notices = [];
        if (how.Contains("join", StringComparison.Ordinal))
        {
            var other = how.StartsWith("mixed", StringComparison.Ordinal)
                ? await HdrClipAsync("sdr.mp4", "bt709", "colorprim=bt709:transfer=bt709:colormatrix=bt709", sound: true) : hdr;
            await converter.JoinAsync([hdr, other], output, "mp4", preset, folder, null, Ct, notices.Add);
        }
        else
        {
            await converter.ConvertAsync(new ConversionStep(hdr, "mp4", target, preset, new SinglePath(output), folder, Notice: notices.Add), null, Ct);
        }
        Assert.True(new FileInfo(output).Length > 0);
        return (Told(logger), notices);
    }

    /// <summary>One failed question would otherwise leave every HDR video unconverted, or broken, until Filee restarts.</summary>
    [Fact]
    public async Task A_failed_filter_query_is_asked_again()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The stand-in FFmpeg is a Unix script.");
            return;
        }
        var folder = fx.NewFolder();
        var ffmpeg = Path.Combine(folder, "ffmpeg");
        var fail = Path.Combine(folder, "fail");
        await File.WriteAllTextAsync(ffmpeg, $"#!/bin/sh\n[ -e '{fail}' ] && exit 1\necho ' .S tonemap           V->V       Conversion to/from different dynamic ranges.'\n", Ct);
        File.SetUnixFileMode(ffmpeg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await File.WriteAllTextAsync(fail, "", Ct);
        Assert.True(FfmpegConverter.HasFilter(ffmpeg, "zscale")); // not known: Live Photos try it
        File.Delete(fail);
        Assert.False(FfmpegConverter.HasFilter(ffmpeg, "zscale"));
        Assert.True(FfmpegConverter.HasFilter(ffmpeg, "tonemap"));
    }

    private static bool Told(HardwareEncodingTests.ListLogger logger) =>
        logger.Entries.Any(e => e.Message.Contains("zscale", StringComparison.Ordinal));

    private sealed class SinglePath(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }
}
