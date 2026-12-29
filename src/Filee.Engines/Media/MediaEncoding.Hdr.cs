// HDR video to SDR (#2090). HLG (phones) and PQ (HDR10, Dolby Vision) written as 8-bit H.264, GIF or WebP, or shown by
// an app that knows no HDR, look grey and pale. FFmpeg's zscale and tonemap filters bring them to BT.709, the colours
// of ordinary video. Where and when is decided here; the callers put the filter after the frame's cut, crop and size.

using Filee.Core.Presets;

namespace Filee.Engines.Media;

internal static partial class MediaEncoding
{
    /// <summary>
    /// Colour names taken as the file says. zscale fails on others an HDR video may carry (<c>bt2020c</c>,
    /// <c>reserved</c>, none at all), so they are read as BT.2020, which HDR video is.
    /// </summary>
    internal static readonly string[]
        ReadablePrimaries = ["bt2020", "smpte432", "smpte431", "bt709", "bt470bg", "smpte170m"],
        ReadableMatrices = ["bt2020nc", "ictcp", "bt709", "bt470bg", "smpte170m"];

    /// <summary>
    /// Removes what describes the HDR picture from the frames: mastering display (11), light level (14), HDR10+ (17),
    /// Dolby Vision (23, 24), HDR Vivid (25) and the viewing environment of an iPhone's video (26). FFmpeg 9 writes it
    /// into the converted file otherwise; what FFmpeg 6.1 copies from the source's container stays. By number, since
    /// FFmpeg 6.1 knows the later ones by no name; each on its own, since deleting everything would drop closed
    /// captions. Before the tone mapping, which reads the light level on FFmpeg 6.1 and not on 9: every PQ video gets
    /// one curve, and a wrong level does no harm.
    /// </summary>
    private static readonly string DropHdrData = string.Join(',', new[] { 11, 14, 17, 23, 24, 25, 26 }.Select(type => $"sidedata=mode=delete:type={type}"));

    /// <summary>
    /// Calls a clip that can't be converted SDR where the clips it is joined with were: FFmpeg takes the file's tags
    /// from the first clip's frames, and HDR's would make every other clip look wrong.
    /// </summary>
    internal static readonly string CallSdr = "setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709," + DropHdrData;

    /// <summary>
    /// True when <paramref name="target"/> is to hold SDR (<see cref="MediaOptions.HdrVideo"/>). Automatic keeps HDR in
    /// HEVC and AV1, the codecs it is written in (<see cref="HighBitDepthArguments"/>). Filee writes pictures (GIF,
    /// animated PNG and WebP) in 8 bits and most viewers show them as SDR, so there is no choice for them.
    /// </summary>
    internal static bool WantsSdr(string target, MediaOptions options) => !VideoTargets.ContainsKey(target) || options.HdrVideo switch
    {
        HdrVideo.AlwaysSdr => true,
        HdrVideo.KeepHdr => false,
        _ => MediaCodecs.Effective(target, options.VideoCodec) is not (VideoCodec.Hevc or VideoCodec.Av1),
    };

    /// <summary>
    /// True when the HDR of <paramref name="video"/>, encoded for <paramref name="target"/>, becomes SDR.
    /// </summary>
    internal static bool ToSdr(string target, MediaOptions options, VideoStreamInfo video) => video.CanToneMap && WantsSdr(target, options);

    /// <summary>
    /// The video as its encoder gets it: 8-bit BT.709 once converted to SDR (<see cref="ToSdr"/>), else as it is. Bit
    /// depth, profile and colour tags follow from it, in software and on the graphics chip alike.
    /// </summary>
    internal static VideoStreamInfo AsEncoded(string target, MediaOptions options, VideoStreamInfo video) =>
        ToSdr(target, options, video) ? AsSdr(video) : video;

    /// <summary><paramref name="video"/> after <see cref="ToSdrFilter"/>.</summary>
    internal static VideoStreamInfo AsSdr(VideoStreamInfo video) => video with
    {
        PixelFormat = video.HasAlpha ? "yuva420p" : "yuv420p",
        Color = new VideoColor("bt709", "bt709", "bt709", "tv"),
        CanToneMap = false,
    };

    /// <summary>
    /// True when a joined video is to hold SDR: as <see cref="WantsSdr"/> says for MP4, and with Automatic also when
    /// not every clip has the same HDR. One file has one set of colour tags, so an SDR clip under an HDR tag would be
    /// shown far too bright.
    /// </summary>
    internal static bool JoinWantsSdr(MediaOptions options, IEnumerable<VideoStreamInfo?> clips) =>
        WantsSdr("mp4", options)
        || options.HdrVideo == HdrVideo.Automatic && clips.Select(clip => clip?.Color?.Transfer).Distinct().Skip(1).Any();

    /// <summary>
    /// True when <paramref name="video"/> may not be copied, since the preset wants its HDR as SDR everywhere.
    /// Automatic still copies.
    /// </summary>
    internal static bool MustConvertHdr(MediaOptions options, VideoStreamInfo video) =>
        options.HdrVideo == HdrVideo.AlwaysSdr && video.CanToneMap;

    /// <summary>
    /// From HDR to linear light, BT.709's colours and SDR's brightness: the part every conversion shares.
    /// </summary>
    internal static string ToneMapLinear(bool alpha = false) =>
        $"zscale=t=linear:npl=100:p=bt709,format={(alpha ? "gbrapf32le" : "gbrpf32le")},tonemap=tonemap=hable:desat=0";

    /// <summary>
    /// The filters that turn an HDR video into 8-bit SDR: YUV 4:2:0 in BT.709, or RGB (<paramref name="rgb"/>) for
    /// pictures and HAP. Ordered dithering to 8 bits: without it a dark sky shows bands.
    /// </summary>
    internal static string ToSdrFilter(VideoStreamInfo video, bool rgb = false, bool alpha = false)
    {
        var fromRgb = video.PixelFormat is { } pixels && (pixels.Contains("gbr", StringComparison.Ordinal)
            || pixels.Contains("rgb", StringComparison.Ordinal) || pixels.Contains("bgr", StringComparison.Ordinal));
        var matrix = fromRgb ? "gbr"
            : video.Color?.Matrix is { } m && ReadableMatrices.Contains(m) ? m : "bt2020nc";
        // ICtCp is defined for BT.2020 alone.
        var primaries = matrix != "ictcp" && video.Color?.Primaries is { } p && ReadablePrimaries.Contains(p) ? p : "bt2020";
        // Without halved colour planes: zscale refuses those in a frame with an odd side, which a GIF or WebP can have.
        var whole = (fromRgb, alpha) switch
        {
            (true, true) => "gbrap16le",
            (true, false) => "gbrp16le",
            (false, true) => "yuva444p16le",
            _ => "yuv444p16le",
        };
        // By way of whole colour planes where there is transparency: FFmpeg 9's zscale writes a yuva420p that is invisible.
        var (range, output) = rgb ? ("m=gbr:r=pc", alpha ? "gbrap" : "gbrp")
            : ("m=bt709:r=tv", alpha ? "yuva444p,format=yuva420p" : "yuv420p");
        return $"format={whole},setparams=color_primaries={primaries}:color_trc={video.Color?.Transfer}:colorspace={matrix},{DropHdrData}," +
               $"{ToneMapLinear(alpha)},zscale=t=bt709:{range}:d=ordered,format={output}";
    }

    /// <summary>
    /// What goes before the first filter of a video that <see cref="ToSdrFilter"/> converts, or "". FFmpeg 9's scale
    /// filter, which FFmpeg also puts in to change the pixel format, refuses ICtCp and constant luminance: such a video
    /// is called BT.2020 until zscale gets its real matrix, which changes no pixel.
    /// </summary>
    internal static string BeforeToSdr(VideoStreamInfo video) =>
        video.Color?.Matrix is null or "unknown" or "gbr" or "bt2020nc" or "bt709" or "bt470bg" or "smpte170m" ? "" : "setparams=colorspace=bt2020nc,";

    /// <summary>
    /// True when <paramref name="video"/>, encoded or copied with <paramref name="options"/>, keeps HDR the preset wants
    /// as SDR, since the FFmpeg in use can't convert it: it is written as before, and the log says why. Automatic wants
    /// a copy to keep it.
    /// </summary>
    internal static bool LeavesHdr(string target, MediaOptions options, VideoStreamInfo video, bool encoded) =>
        CannotToneMap(video) && (encoded ? WantsSdr(target, options) : options.HdrVideo == HdrVideo.AlwaysSdr && VideoTargets.ContainsKey(target));

    /// <summary>An HDR video whose colours an FFmpeg with zscale would convert, but this one can't.</summary>
    internal static bool CannotToneMap(VideoStreamInfo video) => video is { IsHdr: true, CanToneMap: false, DolbyVisionOnly: false };

    /// <summary>
    /// True when <paramref name="passes"/> encode the picture as a video or an animated picture: not a copy, a still or
    /// the sound alone.
    /// </summary>
    internal static bool EncodesMotion(string target, IReadOnlyList<FfmpegPass> passes) =>
        (VideoTargets.ContainsKey(target) || target is "gif" or "apng" or "webp")
        && !passes.Any(pass => pass.Arguments.Zip(pass.Arguments.Skip(1)).Any(pair => pair is ("-c:v" or "-c", "copy")));
}
