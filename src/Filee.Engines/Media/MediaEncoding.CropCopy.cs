// "Crop video" without encoding it again (#2575). An H.264 or HEVC stream says in its header how many pixels a player
// hides at each edge (1080 rows are coded as 1088, with 8 hidden). FFmpeg writes larger numbers there (h264_metadata,
// hevc_metadata) and copies the rest, so the picture isn't touched and the cut edges stay in the file.

using System.Globalization;
using System.Text.RegularExpressions;
using Filee.Core.Presets;

namespace Filee.Engines.Media;

/// <summary>The pixels a video stream hides at each edge of its picture as it is stored.</summary>
internal readonly record struct HiddenEdges(int Left, int Right, int Top, int Bottom);

internal static partial class MediaEncoding
{
    /// <summary>
    /// <paramref name="options"/> without those that encode the video, which don't apply to a crop that copies it; null
    /// when the video can't be cropped that way.
    /// </summary>
    internal static MediaOptions? CropCopyOptions(string target, MediaOptions options, MediaInfo info)
    {
        if (info.RawStream || info.Video is not { Codec: "h264" or "hevc" } video)
            return null;
        var copied = options.Clone();
        copied.Quality = MediaQuality.Balanced;
        copied.MaxHeight = 0;
        copied.MaxSizeMb = 0;
        copied.MaxSizePercent = 0;
        copied.VideoBitrateKbps = 0;
        copied.VideoCodec = VideoCodec.Default;
        copied.HardwareEncoding = false;
        copied.TurnUpright = false;
        copied.HdrVideo = HdrVideo.KeepHdr;
        return CanCopyVideo(target, video, copied) ? copied : null;
    }

    /// <summary>Writes the stream's header, field by field, to the log (<see cref="HiddenNow"/> reads it).</summary>
    internal static List<string> StreamHeader(string input, MediaInfo info) =>
    [
        "-hide_banner", "-nostdin", "-nostats", "-v", "info", .. info.ReadInput, .. MediaInput.Open(input), "-map", "0:V:0",
        "-c", "copy", "-bsf:v", "trace_headers", "-frames:v", "1", "-f", "null", "-",
    ];

    [GeneratedRegex(@"\b(frame_mbs_only_flag|conformance_window_flag|(?:frame_crop|conf_win)_(?:left|right|top|bottom)_offset)\s+[01]+ = (\d+)")]
    private static partial Regex HeaderField();

    /// <summary>
    /// The edges the stream hides already, and the step its rows can be cut in: 2, or 4 for H.264 that may be interlaced.
    /// Only right for 4:2:0, the only kind <see cref="CanCopyVideo"/> takes. Null when <paramref name="lines"/> hold no header.
    /// </summary>
    internal static (HiddenEdges Hidden, int RowStep)? HiddenNow(string codec, IEnumerable<string> lines)
    {
        var fields = new Dictionary<string, int>();
        foreach (var field in lines.Select(line => HeaderField().Match(line)).Where(m => m.Success))
            fields.TryAdd(field.Groups[1].Value, int.Parse(field.Groups[2].Value, CultureInfo.InvariantCulture));
        var (flag, name) = codec == "h264" ? ("frame_mbs_only_flag", "frame_crop") : ("conformance_window_flag", "conf_win");
        if (!fields.TryGetValue(flag, out var progressive))
            return null;
        var rowStep = codec == "h264" && progressive == 0 ? 4 : 2;
        int Edge(string side, int step) => fields.GetValueOrDefault($"{name}_{side}_offset") * step;
        return (new HiddenEdges(Edge("left", 2), Edge("right", 2), Edge("top", rowStep), Edge("bottom", rowStep)), rowStep);
    }

    /// <summary>
    /// The edges to hide so <paramref name="box"/> is left, on top of <paramref name="hidden"/>. The box is in the upright
    /// picture with square pixels, the edges are in the stored one. They are rounded down to what the stream can say.
    /// </summary>
    internal static HiddenEdges Hide(VideoStreamInfo video, CropBox box, HiddenEdges hidden, int rowStep)
    {
        var (w, h) = ShownSize(video);
        // As parts of the picture, so its pixel shape doesn't matter.
        var (left, right) = ((double)box.X / w, (double)(w - box.X - box.Width) / w);
        var (top, bottom) = ((double)box.Y / h, (double)(h - box.Y - box.Height) / h);
        (left, right, top, bottom) = ((video.Rotation % 360 + 360) % 360) switch
        {
            90 => (bottom, top, left, right),
            180 => (right, left, bottom, top),
            270 => (top, bottom, right, left),
            _ => (left, right, top, bottom),
        };
        static int Cut(double part, int size, int step) => (int)Math.Round(part * size) / step * step;
        return new HiddenEdges(hidden.Left + Cut(left, video.Width, 2), hidden.Right + Cut(right, video.Width, 2),
            hidden.Top + Cut(top, video.Height, rowStep), hidden.Bottom + Cut(bottom, video.Height, rowStep));
    }

    /// <summary>The bitstream filter that makes a stream hide <paramref name="edges"/>.</summary>
    internal static string HideFilter(string codec, HiddenEdges edges) =>
        $"{codec}_metadata=crop_left={edges.Left}:crop_right={edges.Right}:crop_top={edges.Top}:crop_bottom={edges.Bottom}";

    /// <summary>
    /// The crop as two copies. The first, to <paramref name="cropped"/>, changes the stream but still writes the old size
    /// into the file's own header, which some players go by; the second reads the new size and writes that.
    /// </summary>
    /// <param name="hide">The filter from <see cref="HideFilter"/>.</param>
    internal static IReadOnlyList<FfmpegPass> CropCopy(string input, string cropped, string output, string target, MediaOptions options,
        MediaInfo info, string hide, bool subtitles = true)
    {
        var spec = VideoTargets[target];
        var first = Video(input, cropped, target, spec, options, info, encoders: null, hardware: null, keepSubtitles: subtitles);
        first.InsertRange(first.IndexOf("-c:v"), ["-bsf:v", hide]);
        List<string> second =
        [
            .. Common, "-i", cropped, "-map", "0:V:0", "-map", "0:a?", "-map", "0:s?", "-map", "0:t?", "-c", "copy",
        ];
        // As in Video: Apple plays HEVC in MP4/MOV only under this tag.
        if (info.Video!.Codec == "hevc" && target is "mp4" or "m4v" or "mov")
            second.AddRange(["-tag:v", "hvc1"]);
        second.AddRange([.. MetadataArguments(), .. ContainerArguments(target), "-max_muxing_queue_size", "4096", "-f", spec.Muxer,
            "-progress", "pipe:1", output]);
        return [new FfmpegPass(first, 0.5), new FfmpegPass(second, 0.5)];
    }
}
