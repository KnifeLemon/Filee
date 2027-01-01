// Which container and codecs Filee writes for every video and audio format, and the FFmpeg command lines for them.
// Pure (no processes), so the choices are unit tested without FFmpeg. Every encoder and muxer used here was checked
// against the pinned FFmpeg build (engines.json: `ffmpeg -encoders` / `ffmpeg -muxers`).

using System.Globalization;
using Filee.Core.Conversion;
using Filee.Core.Presets;

namespace Filee.Engines.Media;

/// <summary>How one target format is written.</summary>
/// <param name="Muxer">FFmpeg container name (<c>-f</c>), always given explicitly: some extensions are ambiguous.</param>
/// <param name="VideoCodec">FFmpeg video encoder, null for audio-only formats.</param>
/// <param name="AudioCodec">FFmpeg audio encoder, null for video-only formats.</param>
internal sealed record MediaTarget(string Muxer, string? VideoCodec, string? AudioCodec);

/// <summary>One run of ffmpeg.</summary>
/// <param name="Arguments">Command line after the executable.</param>
/// <param name="Weight">Share of the whole conversion's progress (the passes of one conversion add up to 1).</param>
internal sealed record FfmpegPass(IReadOnlyList<string> Arguments, double Weight);

/// <summary>One external subtitle input mapped into a video ("Add subtitles to video", #2563).</summary>
/// <param name="Path">Normalised UTF-8 subtitle file.</param>
/// <param name="Format">Its format: <c>srt</c>, <c>ass</c> or <c>ssa</c>.</param>
/// <param name="Language">ISO 639-2 track language, or null.</param>
/// <param name="Title">Track title shown by players, or null.</param>
internal sealed record ExternalSubtitleTrack(string Path, string Format, string? Language, string? Title);

/// <summary>Encoding choices and command lines.</summary>
internal static partial class MediaEncoding
{
    /// <summary>
    /// Video formats Filee writes. H.264 + AAC wherever the container allows it: it plays on every browser, phone,
    /// TV and editor. The other containers get the codecs their players expect.
    /// </summary>
    public static IReadOnlyDictionary<string, MediaTarget> VideoTargets { get; } = new Dictionary<string, MediaTarget>
    {
        ["mp4"] = new("mp4", "libx264", "aac"),
        // Apple's M4V is MP4 (FFmpeg's "m4v" muxer would write a raw MPEG-4 part 2 stream instead).
        ["m4v"] = new("mp4", "libx264", "aac"),
        ["mov"] = new("mov", "libx264", "aac"),
        ["mkv"] = new("matroska", "libx264", "aac"),
        ["flv"] = new("flv", "libx264", "aac"),
        ["ts"] = new("mpegts", "libx264", "aac"),
        ["m2ts"] = new("mpegts", "libx264", "aac"), // + 192-byte Blu-ray packets, see ContainerArguments
        ["3gp"] = new("3gp", "libx264", "aac"),
        ["3g2"] = new("3g2", "libx264", "aac"),
        // The WebM specification allows only VP8/VP9/AV1 with Vorbis/Opus.
        ["webm"] = new("webm", "libvpx-vp9", "libopus"),
        // MPEG-4 part 2 tagged XVID + CBR MP3: what DVD players, old TVs and Windows' built-in codecs read in AVI.
        ["avi"] = new("avi", "mpeg4", "libmp3lame"),
        ["wmv"] = new("asf", "wmv2", "wmav2"),
        // MPEG-2 program stream ("vob" is FFmpeg's plain MPEG-2 PS muxer; "mpeg" would write an MPEG-1 system stream).
        ["mpg"] = new("vob", "mpeg2video", "mp2"),
        // DVD-Video compliant: 720×480 NTSC / 720×576 PAL, AC-3, DVD mux rate and navigation packets.
        ["vob"] = new("dvd", "mpeg2video", "ac3"),
        ["ogv"] = new("ogg", "libtheora", "libvorbis"),
        // DV has fixed frame sizes and rates (see DvdOrDvFilter) and 48 kHz PCM.
        ["dv"] = new("dv", "dvvideo", "pcm_s16le"),
        // MXF OP1a with long-GOP MPEG-2 (XDCAM style) and 48 kHz PCM: what broadcast and editing tools import.
        ["mxf"] = new("mxf", "mpeg2video", "pcm_s16le"),
        // YUV4MPEG2 raw 8-bit 4:2:0 frames (video only): uncompressed interchange for encoders and video pipelines.
        ["y4m"] = new("yuv4mpegpipe", "rawvideo", null),
        // On2 IVF container with VP9 (video only): lightweight container for VP8/VP9/AV1 bitstreams.
        ["ivf"] = new("ivf", "libvpx-vp9", null),
        // FFmpeg's own NUT container with lossless FFV1 video (the source's pixel format where FFV1 supports it)
        // and 16-bit PCM audio.
        ["nut"] = new("nut", "ffv1", "pcm_s16le"),
    };

    /// <summary>Audio formats Filee writes (also the targets of audio extraction from video).</summary>
    public static IReadOnlyDictionary<string, MediaTarget> AudioTargets { get; } = new Dictionary<string, MediaTarget>
    {
        ["mp3"] = new("mp3", null, "libmp3lame"),
        // The iPod muxer writes the M4A/M4B brands iTunes and phones expect.
        ["m4a"] = new("ipod", null, "aac"),
        ["m4b"] = new("ipod", null, "aac"),
        // An iPhone ringtone is an M4A (the "M4A" brand) of at most 40 s that iOS recognises by the .m4r extension (#1291).
        ["m4r"] = new("ipod", null, "aac"),
        ["aac"] = new("adts", null, "aac"),
        ["wav"] = new("wav", null, "pcm_s16le"),
        ["flac"] = new("flac", null, "flac"),
        ["ogg"] = new("ogg", null, "libvorbis"),
        ["opus"] = new("opus", null, "libopus"),
        ["wma"] = new("asf", null, "wmav2"),
        ["aiff"] = new("aiff", null, "pcm_s16be"),
        ["ac3"] = new("ac3", null, "ac3"),
        // AMR-NB (OpenCORE): 8 kHz mono speech, what phones record voice memos in.
        ["amr"] = new("amr", null, "libopencore_amrnb"),
        ["au"] = new("au", null, "pcm_s16be"),
        // CAF with big-endian linear PCM, the variant Apple's own tools write by default.
        ["caf"] = new("caf", null, "pcm_s16be"),
        ["weba"] = new("webm", null, "libopus"),
        ["mka"] = new("matroska", null, "libopus"),
        ["mp2"] = new("mp2", null, "mp2"),
        // 16-bit PCM in an extended block: exact sample rate (8-bit blocks can only approximate it).
        ["voc"] = new("voc", null, "pcm_s16le"),
        // Lossless: WavPack and TTA (FFmpeg's own encoders); Sony Wave64 is WAV without the 4 GB limit.
        ["wv"] = new("wv", null, "wavpack"),
        ["tta"] = new("tta", null, "tta"),
        ["w64"] = new("w64", null, "pcm_s16le"),
        ["eac3"] = new("eac3", null, "eac3"),
    };

    /// <summary>Subtitle formats a video's first text subtitle track can be taken out as: (muxer, encoder).</summary>
    public static IReadOnlyDictionary<string, (string Muxer, string Encoder)> SubtitleTargets { get; } = new Dictionary<string, (string, string)>
    {
        ["srt"] = ("srt", "srt"),
        ["ass"] = ("ass", "ass"),
        ["vtt"] = ("webvtt", "webvtt"),
    };

    /// <summary>
    /// Subtitle codecs that are text (FFmpeg decodes them to text; CEA-608 captions too). Blu-ray PGS, DVD VobSub and
    /// DVB subtitles are pictures.
    /// </summary>
    private static readonly HashSet<string> TextSubtitleCodecs =
    [
        "subrip", "srt", "ass", "ssa", "webvtt", "mov_text", "text", "microdvd", "sami", "realtext", "subviewer", "subviewer1",
        "jacosub", "mpl2", "pjs", "vplayer", "stl", "eia_608", "ttml",
    ];

    /// <summary>
    /// Video targets that keep the source's subtitle tracks (#789), and the encoder a text track is converted with when
    /// the container can't take it as it is: MP4 and MOV hold only timed text (mov_text), WebM only WebVTT. Matroska
    /// takes nearly everything as it is; the rest of its text tracks become SRT. Other containers keep none.
    /// </summary>
    private static readonly Dictionary<string, string> SubtitleEncoders = new()
    {
        ["mp4"] = "mov_text",
        ["m4v"] = "mov_text",
        ["mov"] = "mov_text",
        ["webm"] = "webvtt",
        ["mkv"] = "srt",
    };

    /// <summary>Subtitle codecs Matroska takes as they are: SRT, ASS with its styles, WebVTT, and Blu-ray, DVD and DVB pictures.</summary>
    private static readonly HashSet<string> MatroskaSubtitles = ["subrip", "ass", "ssa", "webvtt", "hdmv_pgs_subtitle", "dvd_subtitle", "dvb_subtitle"];

    /// <summary>
    /// Text subtitles left out of a converted video, as before #789: FFmpeg has no TTML decoder, and CEA-608 captions (a
    /// broadcast caption feed) have no file to prove their re-encoded timing with. A video that fails over a subtitle
    /// track would be worse than one without it.
    /// </summary>
    private static readonly HashSet<string> UnconvertedSubtitles = ["ttml", "eia_608"];

    /// <summary>Formats an animated GIF or a still picture (PNG) can be turned into.</summary>
    public static IReadOnlyList<string> PictureToVideoTargets { get; } = ["mp4", "webm", "mov"];

    /// <summary>How long a video made of one still picture shows it.</summary>
    public static TimeSpan StillDuration { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The largest picture H.264 and VP9 at level 6.2 (their highest) allow: 8192 × 4352, about 35.6 megapixels.
    /// Larger photos (48 MP phone cameras) are scaled down to it, or many players refuse the video.
    /// </summary>
    private const long MaxVideoPixels = 8192L * 4352;

    /// <summary>The longest side VP9 level 6.2 allows (H.264 allows 16880), for panoramas within the pixel limit.</summary>
    private const int MaxVideoSide = 16384;

    /// <summary>Audio targets that can carry a cover picture (album art) copied from the source.</summary>
    internal static readonly HashSet<string> CoverTargets = ["mp3", "m4a", "m4b", "flac"];

    /// <summary>
    /// Frame rates MPEG-2 (and MXF, which only knows broadcast rates) can signal exactly. Other rates are
    /// converted to the nearest one by dropping or repeating frames.
    /// </summary>
    private static readonly (int Num, int Den)[] BroadcastRates =
        [(24000, 1001), (24, 1), (25, 1), (30000, 1001), (30, 1), (50, 1), (60000, 1001), (60, 1)];

    /// <summary>Container metadata that describes the source file, not the content: not copied.</summary>
    private static readonly string[] SourceOnlyTags = ["major_brand", "minor_version", "compatible_brands"];

    /// <summary>Global arguments of every run: no banner, no keyboard input, only errors on stderr, overwrite.</summary>
    internal static readonly string[] Common = ["-hide_banner", "-nostdin", "-nostats", "-v", "error", "-y"];

    /// <summary>
    /// A filter graph longer than this goes into a file (<c>-/filter_complex</c>) on Windows, which limits a whole
    /// command line to 32,767 characters; every joined clip or clip part adds a chain to the graph. Linux and macOS allow
    /// far longer ones, and their FFmpeg may be older than 7.0, which has no <c>-/filter_complex</c> (#2054).
    /// </summary>
    internal const int MaxInlineGraph = 8000;

    /// <summary>
    /// <c>-filter_complex</c> with the graph, or on Windows <c>-/filter_complex</c> with a file holding it when it is
    /// long (<see cref="MaxInlineGraph"/>). The file goes into <paramref name="workDirectory"/>, which the caller deletes.
    /// </summary>
    internal static string[] GraphArguments(string graph, string workDirectory)
    {
        if (graph.Length <= MaxInlineGraph || !OperatingSystem.IsWindows())
            return ["-filter_complex", graph];
        Directory.CreateDirectory(workDirectory);
        var file = Path.Combine(workDirectory, $"graph-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, graph);
        return ["-/filter_complex", file];
    }

    /// <summary>
    /// The ffmpeg runs that convert <paramref name="input"/> into <paramref name="output"/> in format
    /// <paramref name="target"/>.
    /// </summary>
    /// <param name="workDirectory">Scratch folder (the GIF palette goes there).</param>
    /// <param name="cover">The source's cover for targets FFmpeg can't put a picture stream into (<see cref="CoverArt"/>).</param>
    /// <param name="encoders">The encoders the FFmpeg in use has (<c>ffmpeg -encoders</c>); null assumes the pinned build's.</param>
    /// <param name="hardware">
    /// The hardware encoder that passed its probe for <see cref="HardwareCodec"/> of this file; null encodes with x264 /
    /// x265 / SVT-AV1 (also the retry after a hardware encode failed).
    /// </param>
    /// <param name="animationSpeed">Playback speed of an animated GIF or APNG (ImageOptions.PlaybackSpeed); 1 keeps the video's.</param>
    /// <param name="clip">
    /// A video target: only this part of the video, cut exactly (the video is always encoded; <see cref="ClipCopy"/>
    /// copies it instead, cut at key frames).
    /// </param>
    /// <param name="clipSeek">
    /// With <paramref name="clip"/>: where reading starts, the key frame <see cref="KeyFrames.FindAsync"/> found for
    /// its start; null seeks to the clip's start itself, where FFmpeg's own seek is exact only in some files.
    /// </param>
    /// <param name="crop">
    /// A video target: the filters that crop the frame first ("Crop video", <see cref="CropFilter"/>); the video is
    /// always encoded then.
    /// </param>
    /// <param name="subtitles">
    /// A video target keeps the source's subtitle tracks and fonts (<see cref="SubtitleTracks"/>); false converts without
    /// them, the retry after FFmpeg failed with them.
    /// </param>
    /// <param name="decodeOnGpu">
    /// False when a hardware encode has already failed with the pictures decoded on the chip: the retry keeps the
    /// encoder but decodes (and scales) on the processor, as before the decoder was moved to the chip.
    /// </param>
    /// <param name="externalSubtitles">
    /// Extra subtitle files mapped as additional tracks of a video target (#2563); their codec is chosen for the
    /// container and their language and title tags are written on the streams.
    /// </param>
    /// <param name="burnFilter">
    /// A video filter burned into the picture ("Add subtitles to video" burn-in, #2563): the video is always encoded,
    /// with this filter appended after scaling and colour conversion.
    /// </param>
    /// <exception cref="InvalidOperationException">The file lacks the stream the target needs (e.g. no audio track).</exception>
    public static IReadOnlyList<FfmpegPass> Plan(string input, string output, string target, MediaOptions options, MediaInfo info, string workDirectory,
        CoverExtras? cover = null, IReadOnlySet<string>? encoders = null, HardwareEncoder? hardware = null, double animationSpeed = 1,
        ClipRange? clip = null, string? crop = null, bool subtitles = true, SeekPoint? clipSeek = null, ImageOptions? image = null,
        bool decodeOnGpu = true, IReadOnlyList<ExternalSubtitleTrack>? externalSubtitles = null, string? burnFilter = null)
    {
        if (clip is { } part && VideoTargets.TryGetValue(target, out var clipTarget))
            return [new FfmpegPass(Video(input, output, target, clipTarget, options, info, encoders, hardware, part, clipSeek: clipSeek,
                decodeOnGpu: decodeOnGpu), 1)];
        if (target == "gif")
            return AnimatedGif(input, output, options, info, workDirectory, animationSpeed);
        if (target == "apng")
            return [new FfmpegPass(AnimatedPng(input, output, options, info, animationSpeed), 1)];
        if (target == "webp")
            return [new FfmpegPass(AnimatedWebp(input, output, options, image ?? new ImageOptions(), info, animationSpeed), 1)];
        if (target == "png")
            return [new FfmpegPass(PosterFrame(input, output, info), 1)];
        if (VideoTargets.TryGetValue(target, out var video))
            return [new FfmpegPass(Video(input, output, target, video, options, info, encoders, hardware, crop: crop, keepSubtitles: subtitles,
                decodeOnGpu: decodeOnGpu, externalSubtitles: externalSubtitles, burnFilter: burnFilter), 1)];
        if (AudioTargets.TryGetValue(target, out var audio))
            return [new FfmpegPass(Audio(input, output, target, audio, options, info, cover), 1)];
        if (SubtitleTargets.ContainsKey(target))
            return [new FfmpegPass(Subtitles(input, output, target, info), 1)];
        throw new NotSupportedException($"FFmpeg cannot write '{target}'.");
    }

    /// <summary>
    /// Maps preset image quality (1..100, 100 best) to FFmpeg's mjpeg -q:v parameter (1..31, 1 best, 2..3 visually lossless).
    /// </summary>
    public static int QualityToQv(int quality)
    {
        var clamped = Math.Clamp(quality, 1, 100);
        return Math.Clamp((int)Math.Round(2.0 + (100 - clamped) * 29.0 / 99.0), 1, 31);
    }

    /// <summary>
    /// Every frame (or every <paramref name="frameInterval"/>th) of the first video stream as numbered pictures in
    /// <paramref name="outputPattern"/> (an image2 pattern such as <c>frame_%06d.png</c>), for focus stacking and
    /// picking a shot.
    /// </summary>
    /// <remarks>
    /// Each decoded frame is written once. The image2 muxer would otherwise pace frames to a constant rate and
    /// duplicate (or drop) frames of a variable frame rate video (phones), so frames pass through with their own
    /// timestamps; with an interval the select filter leaves gaps, which <c>vfr</c> keeps as they are.
    /// </remarks>
    public static List<string> FrameSequence(
        string input,
        string outputPattern,
        string imageExt,
        VideoStreamInfo? video = null,
        int quality = 90,
        int frameInterval = 1)
    {
        var select = frameInterval > 1 ? $"select='not(mod(n\\,{frameInterval}))'" : "null";
        List<string> args =
        [
            .. Common, "-i", input, "-map", "0:V:0", "-vf", (video is null ? "" : SquarePixels(video)) + select,
            "-fps_mode", frameInterval > 1 ? "vfr" : "passthrough",
        ];

        if (imageExt is "jpg" or "jpeg")
            args.AddRange(["-c:v", "mjpeg", "-q:v", QualityToQv(quality).ToString(CultureInfo.InvariantCulture)]);
        else
            args.AddRange(["-c:v", "png"]);

        args.AddRange(["-f", "image2", "-progress", "pipe:1", outputPattern]);
        return args;
    }

    // ───────────────────────── Video ─────────────────────────

    /// <summary>
    /// The codec a hardware encoder would have to write for this file ("h264", "hevc" or "av1"), or null when the preset
    /// does not ask for hardware encoding, the target is written with another codec (VP9, MPEG-2, …), or the video is
    /// copied anyway.
    /// </summary>
    /// <param name="encode">The video is encoded even where it could be copied (an exact clip).</param>
    internal static string? HardwareCodec(string target, MediaOptions options, MediaInfo info, bool encode = false) =>
        options.HardwareEncoding && info.Video is { } video && VideoTargets.ContainsKey(target)
        && MediaCodecs.TakesHardwareEncoding(target, options.VideoCodec) && (encode || info.RawStream || !CanCopyVideo(target, video, options))
            ? MediaCodecs.Effective(target, options.VideoCodec) switch
            {
                VideoCodec.Hevc => "hevc",
                VideoCodec.Av1 => "av1",
                _ => "h264",
            }
            : null;

    private static List<string> Video(string input, string output, string target, MediaTarget spec, MediaOptions options, MediaInfo info,
        IReadOnlySet<string>? encoders, HardwareEncoder? hardware, ClipRange? clip = null, string? crop = null, bool keepSubtitles = true,
        SeekPoint? clipSeek = null, bool decodeOnGpu = true, IReadOnlyList<ExternalSubtitleTrack>? externalSubtitles = null,
        string? burnFilter = null)
    {
        var video = info.Video ?? throw new InvalidOperationException("The file has no video stream.");
        // A clip, a crop or a raw stream is encoded anyway, at the preset's quality.
        if (clip is null && crop is null && !info.RawStream)
            options = UprightOptions(target, video, options);
        // An input without sound is fine: the output simply has no audio track. Every track is kept (languages,
        // commentary, issue #396), except in containers that hold one and in a clip, which keeps the first one as a
        // copied or edited clip does. MediaInfo has already left out tracks FFmpeg cannot decode.
        IReadOnlyList<AudioStreamInfo> tracks = options.RemoveAudio || spec.AudioCodec is null ? []
            : clip is not null || SingleAudioTargets.Contains(target) ? [.. info.AudioTracks.Take(1)]
            : info.AudioTracks;

        // A clip: read from the key frame found before its start (KeyFrames), its first frame time 0, and cut at both
        // ends by trims, sound and picture alike, so its first and last frames are exact.
        var seek = clip is { } range ? clipSeek ?? SeekPoint.Plain(range.Start) : (SeekPoint?)null;
        var cut = clip is { } part && seek is { } at ? at.CutTrim(part.Start, part.End) + "," : "";
        List<string> args = [.. Common, .. seek?.EncodeInput ?? info.ReadInput, "-i", input];
        // A clip's sound is read on its own, as a clip's graph reads it (#2096, ClipGraphOf): from one reading, FFmpeg
        // 6.1 decoded every picture to the end of the file where the sound ended before the clip did.
        var soundInput = clip is not null && seek is { Origin: not null } && tracks.Count > 0 ? 1 : 0;
        if (soundInput == 1)
            args.AddRange([.. seek!.Value.EncodeInput, "-vn", "-i", input]);
        // External subtitle files are inputs of their own, after the picture (and a clip's sound input).
        var external = clip is null && keepSubtitles ? externalSubtitles ?? [] : [];
        var externalInput = soundInput == 1 ? 2 : 1;
        foreach (var track in external)
            args.AddRange(["-i", track.Path]);
        // After every input: an -ss before the sound's -i would seek it instead of cutting the output.
        args.AddRange([.. seek?.CutOutput ?? [], "-map", "0:V:0"]);
        for (var i = 0; i < tracks.Count; i++)
            args.AddRange(["-map", $"{soundInput}:a:{tracks[i].Ordinal}"]);
        // Subtitle tracks stay switchable (#789), with their language tags (FFmpeg copies stream tags with each stream). A
        // clip keeps none: its input is seeked, and subtitle timing after the seek isn't proven.
        var subtitles = clip is null && keepSubtitles ? SubtitleTracks(target, info) : [];
        foreach (var (index, _) in subtitles)
            args.AddRange(["-map", $"0:{index}"]);
        for (var i = 0; i < external.Count; i++)
            args.AddRange(["-map", $"{externalInput + i}:0"]);
        // An MKV's attachments are the fonts its styled (ASS) subtitles are drawn with.
        var fonts = clip is null && keepSubtitles && target == "mkv" && info.HasAttachments;
        if (fonts)
            args.AddRange(["-map", "0:t"]);

        var effectiveCodec = MediaCodecs.Effective(target, options.VideoCodec);
        var hap = MediaCodecs.IsHap(effectiveCodec);
        // A stream without a container keeps each frame's own time, in the time base it is decoded in, where the encode
        // sets no rate (no -r): else FFmpeg writes MP4 at its guess of the rate, which repeats every fourth frame of a
        // 3:2 pulldown on FFmpeg 6.1 and keeps 201 of 960 frames of a 120 fps H.264 stream on 6.1 to 9.0, and with that
        // guess as the time base, puts the 120 fps frames it keeps on one time. No finer than 1/120000, in which the
        // frames of the common rates (24, 25, 30, 50, 60, 120 and their 1000/1001) are exact: in FFmpeg's 1/1200000, an
        // MP4 or MOV longer than 29.8 minutes needs a 64-bit length, and FFmpeg says a MOV that long won't play in
        // QuickTime (at 1/120000, past 4.97 hours).
        List<string> codec = [];
        var toSdr = ToSdr(target, options, video);
        var encoded = toSdr ? AsSdr(video) : video;
        if (clip is null && crop is null && burnFilter is null && !info.RawStream && CanCopyVideo(target, video, options))
        {
            args.AddRange(["-c:v", "copy"]);
            // Apple plays HEVC in MP4/MOV only under the "hvc1" tag (FFmpeg keeps "hev1" from some sources).
            if (video.Codec == "hevc" && target is "mp4" or "m4v" or "mov")
                args.AddRange(["-tag:v", "hvc1"]);
        }
        else if (hardware is not null && burnFilter is null && HardwareCodec(target, options, info, encode: clip is not null || crop is not null) == hardware.Codec)
        {
            // VA-API's device and CUDA's decoder are input options, so they go before the input. With NVDEC the pictures
            // stay on the chip (scale_cuda scales them there, transpose_cuda turns a phone's portrait video), which saves
            // the CPU the decoding itself.
            // An HDR video that becomes SDR leaves the chip: the filters that convert it work in system memory.
            var tenBit = HardwareVideo.TenBit(hardware.Codec, encoded);
            var gpuFrames = decodeOnGpu && !toSdr && HardwareVideo.GpuFrames(hardware, video, crop);
            args.InsertRange(Common.Length, HardwareVideo.InputArguments(hardware, gpuFrames, video.Rotation));
            args.AddRange(["-vf", (toSdr ? BeforeToSdr(video) : "") + cut + (gpuFrames ? HardwareVideo.TransposeFilter(video.Rotation) : "") + crop + (gpuFrames
                ? HardwareVideo.GpuScaleFilter(options.MaxHeight, tenBit)
                : ScaleFilter(options.MaxHeight)) + (toSdr ? "," + ToSdrFilter(video) : "") + HardwareVideo.FilterSuffix(hardware, tenBit)]);
            codec = HardwareVideo.CodecArguments(hardware, target, options.Quality, encoded, options.MaxHeight, gpuFrames);
        }
        else
        {
            var pal = IsPal(video.FrameRate);
            args.AddRange(["-vf", (toSdr ? BeforeToSdr(video) : "") + cut + crop + (target is "vob" or "dv" ? DvdOrDvFilter(video, pal) : ScaleFilter(options.MaxHeight, hap ? 4 : 2))
                + (toSdr ? "," + ToSdrFilter(video, rgb: hap, alpha: video.HasAlpha) : "") + (burnFilter is null ? "" : "," + burnFilter)]);
            // Only this path keeps alpha: a still picture and an edited clip pass through format=yuv420p first (PlanStill, ClipGraphOf).
            codec = [.. VideoCodecArguments(target, VideoEncoder(target, spec.VideoCodec!, options.VideoCodec, encoders), options.Quality,
                encoded, pal, alpha: video.HasAlpha, videoCodec: effectiveCodec)];
        }
        args.AddRange(codec);
        if (info.WithoutContainer && codec.Count > 0 && !codec.Contains("-r"))
        {
            args.AddRange(["-fps_mode", "passthrough"]);
            if (info.StreamTimeBase is var (num, den))
                args.AddRange(["-enc_time_base", den > 120000 * num ? "1/120000" : $"{num}/{den}"]);
        }

        if (tracks.Count == 0)
            args.Add("-an");
        else if (clip is { } sound && seek is { } from)
            args.AddRange(["-af", $"atrim=start={from.Clip(sound.Start)}:end={from.Clip(sound.End)}"]);
        for (var i = 0; i < tracks.Count; i++)
        {
            // Each track on its own: copied where the container takes it, else encoded for its own channel count. A
            // clip's sound is encoded too: copied, it would start with the packets before the seek point (a second early).
            // HAP writes 16-bit PCM (what VJ software expects) instead of AAC.
            var trackArgs = clip is null && CanCopyAudio(target, tracks[i], options)
                ? ["-c:a", "copy"]
                : AudioCodecArguments(target, hap ? "pcm_s16le" : spec.AudioCodec!, options, tracks[i], inVideo: true);
            args.AddRange(tracks.Count == 1 ? trackArgs : ForAudioTrack(trackArgs, i));
        }
        for (var i = 0; i < subtitles.Count; i++)
            args.AddRange([$"-c:s:{i}", subtitles[i].Codec]);
        // External subtitle tracks (#2563): Matroska takes the normalised SRT/ASS/SSA as they are; MP4/MOV convert
        // text to timed text and WebM to WebVTT. Their language and title tags make them chooseable in players.
        for (var i = 0; i < external.Count; i++)
        {
            var ordinal = subtitles.Count + i;
            var track = external[i];
            if (!SubtitleEncoders.TryGetValue(target, out var encoder))
                throw new NotSupportedException($"FFmpeg cannot write subtitles into '{target}'.");
            var subtitleCodec = target == "mkv" ? "copy" : encoder;
            args.AddRange([$"-c:s:{ordinal}", subtitleCodec]);
            if (!string.IsNullOrWhiteSpace(track.Language))
                args.AddRange([$"-metadata:s:s:{ordinal}", "language=" + track.Language]);
            if (!string.IsNullOrWhiteSpace(track.Title))
            {
                args.AddRange([$"-metadata:s:s:{ordinal}", "title=" + track.Title]);
                // MP4/MOV players show handler_name as the track name.
                args.AddRange([$"-metadata:s:s:{ordinal}", "handler_name=" + track.Title]);
            }
            // The first external track is the default when the video carried no subtitle track of its own.
            if (subtitles.Count == 0)
                args.AddRange([$"-disposition:s:{ordinal}", i == 0 ? "default" : "0"]);
        }
        if (fonts)
            args.AddRange(["-c:t", "copy"]);

        args.AddRange(MetadataArguments());
        args.AddRange(ContainerArguments(target));
        // Sparse or late-starting streams (subtitles-like audio) otherwise fail with "too many packets buffered".
        args.AddRange(["-max_muxing_queue_size", "4096", "-f", spec.Muxer, .. clip is null ? ["-progress", "pipe:1"] : FrameProgress, output]);
        return args;
    }

    /// <summary>
    /// The source's subtitle tracks a video converted to <paramref name="target"/> keeps, in file order: each stream's
    /// index and its codec in the new file (<c>copy</c> where the container takes it as it is). Picture subtitles go only
    /// into MKV.
    /// </summary>
    internal static List<(int Index, string Codec)> SubtitleTracks(string target, MediaInfo info)
    {
        List<(int, string)> kept = [];
        if (!SubtitleEncoders.TryGetValue(target, out var encoder))
            return kept;
        foreach (var track in info.Subtitles)
        {
            if (track.Codec is not { } codec)
                continue;
            if (target == "mkv" ? MatroskaSubtitles.Contains(codec) : codec == encoder)
                kept.Add((track.Index, "copy"));
            else if (TextSubtitleCodecs.Contains(codec) && !UnconvertedSubtitles.Contains(codec))
                kept.Add((track.Index, encoder));
        }
        return kept;
    }

    /// <summary>
    /// The video filter that burns a normalised subtitle file into the picture (#2563). The file name is relative to
    /// the working directory the burn pass runs in (the job's scratch folder), so no path characters need escaping.
    /// ASS and SSA keep their styles through libass; every other text format is normalised SRT.
    /// </summary>
    internal static string BurnFilter(string fileName, string format) =>
        format is "ass" or "ssa" ? $"ass={fileName}" : $"subtitles={fileName}";

    /// <summary>
    /// The text subtitle encoder of a video target that holds text subtitles but not pictures (timed text in MP4, M4V and
    /// MOV, WebVTT in WebM); null for MKV, which keeps pictures as they are, and for targets without subtitles.
    /// </summary>
    internal static string? TextSubtitleEncoder(string target) =>
        target != "mkv" && SubtitleEncoders.TryGetValue(target, out var encoder) ? encoder : null;

    /// <summary>True when <paramref name="info"/> has a text subtitle track (not only pictures) FFmpeg can take out.</summary>
    internal static bool HasTextSubtitles(MediaInfo info) => info.Subtitles.Any(s => s.Codec is { } codec && TextSubtitleCodecs.Contains(codec));

    /// <summary>True when the passes map subtitle tracks or attachments (fonts) into the output.</summary>
    internal static bool MapsSubtitles(IReadOnlyList<FfmpegPass> passes) =>
        passes.Any(pass => pass.Arguments.Any(arg => arg == "-c:t" || arg.StartsWith("-c:s:", StringComparison.Ordinal)));

    /// <summary>
    /// True when converting to <paramref name="target"/> leaves out picture subtitles (Blu-ray PGS, DVD VobSub, DVB) the
    /// source has: MP4, MOV and WebM can't hold them, MKV can. Shown as a notice, since the user may not know.
    /// </summary>
    internal static bool LeavesOutPictureSubtitles(string target, MediaInfo info) =>
        target != "mkv" && SubtitleEncoders.ContainsKey(target)
        && info.Subtitles.Any(s => s.Codec is { } codec && !TextSubtitleCodecs.Contains(codec));

    /// <summary>Containers that hold a single audio track: the first one is kept.</summary>
    private static readonly HashSet<string> SingleAudioTargets = ["flv", "dv"];

    /// <summary>Audio options addressed to one output track (<c>-b:a</c> → <c>-b:a:2</c>, <c>-ac</c> → <c>-ac:a:2</c>).</summary>
    internal static IEnumerable<string> ForAudioTrack(IReadOnlyList<string> args, int track) =>
        args.Select((arg, i) => arg switch
        {
            // Values are never options: only the names are addressed.
            _ when i > 0 && args[i - 1].StartsWith('-') && !arg.StartsWith('-') => arg,
            "-c:a" or "-b:a" or "-q:a" => $"{arg}:{track}",
            "-ac" or "-ar" => $"{arg}:a:{track}",
            _ => arg,
        });

    /// <summary>
    /// A part of a video copied as it is (<c>-c copy</c>): done in a moment and nothing is lost, but a copy can only
    /// start at a key frame, so the clip starts at the last one before <see cref="ClipRange.Start"/> (up to a few
    /// seconds early). The first video stream and the first audio track are kept (none with
    /// <see cref="MediaOptions.RemoveAudio"/>), as in an exact or edited clip; the
    /// other options only apply to an exact clip, which is encoded.
    /// </summary>
    /// <param name="seek">
    /// Where the copy starts (<see cref="SeekPoint.CopyFrom"/>): in a file without an index (MPEG-TS), the key frame
    /// <see cref="KeyFrames.FindAsync"/> found, as a seek to the start itself would land between key frames there and
    /// the copy would begin with frames that can't be decoded.
    /// </param>
    /// <exception cref="InvalidOperationException">The file has no video stream.</exception>
    /// <exception cref="NotSupportedException">FFmpeg cannot write <paramref name="target"/>.</exception>
    internal static List<string> ClipCopy(string input, string output, string target, ClipRange clip, SeekPoint seek, MediaOptions options,
        MediaInfo info)
    {
        // A copy keeps what lies between the key frame and -ss, so a clip shorter than the 3/23 s -ss lies past the key
        // frame ends there (FFmpeg refuses an end before -ss, and the clip was encoded instead).
        // FFmpeg leaves out what is decoded from -to on; written to the microsecond, a frame decoded at the end itself
        // (2.1333… s) fell either side, and one shown past the end, kept, left a gap. A tenth of a millisecond before
        // it, it is always left out.
        var end = Math.Max((seek.CopyTo ?? clip.End) - 0.0001, seek.CopyFrom + 0.00001);
        // Where no -ss up to the start lands it on the key frame (a WMV's index): read from the last that lands before
        // it, kept from the key frame on, in the file's own times: a tenth of a millisecond before its decode time, as
        // one written to the microsecond can fall just past it.
        string[] times = seek.CopyAfter is null ? [] : ["-copyts"];
        var (args, spec) = CopyStreams(input, target, [.. times, .. SeekTo(seek.CopyFrom), "-to", ClipRange.Ffmpeg(end)], options, info);
        if (seek.CopyAfter is { } after)
            args.InsertRange(args.IndexOf("-i") + 2, ["-ss", ((seek.Origin ?? 0) + after - 0.0001).ToString("0.000000", CultureInfo.InvariantCulture)]);
        if (seek.CopyFrames is { } frames)
            args.InsertRange(args.IndexOf("-i") + 2, ["-frames:v", frames.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(ContainerArguments(target));
        args.AddRange(["-max_muxing_queue_size", "4096", "-f", spec.Muxer, "-progress", "pipe:1", output]);
        return args;
    }

    /// <summary>
    /// The whole video in parts (#1259), copied as it is like <see cref="ClipCopy"/>: FFmpeg's segment muxer writes
    /// them as <paramref name="pattern"/> (<c>part%04d.mp4</c>), each starting at 0. A copy can only break at a key
    /// frame, so a part ends at the first one at or after its point (<see cref="SplitPoints"/>): parts never overlap
    /// and nothing is encoded, but one may be a few seconds longer than asked, and a video with few key frames gives
    /// fewer parts.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file has no video stream.</exception>
    /// <exception cref="NotSupportedException">FFmpeg cannot write <paramref name="target"/>.</exception>
    /// <exception cref="ConversionRefusedException">Equal parts of a video of unknown length, or too many parts.</exception>
    internal static List<string> SplitCopy(string input, string pattern, string target, MediaOptions options, MediaInfo info)
    {
        var (args, spec) = CopyStreams(input, target, [], options, info);
        args.AddRange(["-f", "segment", "-segment_format", spec.Muxer]);
        // A raw stream (no length) can still be cut every so many seconds, just not into equal parts.
        if (SplitPoints(options, info.Duration?.TotalSeconds) is { } points)
        {
            if (points.Count > 0)
                args.AddRange(["-segment_times", string.Join(",", points.Select(ClipRange.Ffmpeg))]);
            else // shorter than one part: one file, as asked, rather than a refusal
                args.AddRange(["-segment_time", ClipRange.Ffmpeg(info.Duration!.Value.TotalSeconds + 1)]);
        }
        else
            args.AddRange(["-segment_time", options.SplitEverySeconds.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["-reset_timestamps", "1"]);
        // The container's own options belong to each part, not to the segment muxer, which would refuse them.
        if (SegmentFormatOptions(target) is { Length: > 0 } formatOptions)
            args.AddRange(["-segment_format_options", formatOptions]);
        args.AddRange(["-max_muxing_queue_size", "4096", "-progress", "pipe:1", pattern]);
        return args;
    }

    /// <summary>
    /// Where the parts of a <paramref name="duration"/>-second video begin, after the first: every
    /// <see cref="MediaOptions.SplitEverySeconds"/>, or <see cref="MediaOptions.SplitParts"/> parts of the same length
    /// (a 10-minute video in thirds: 200 and 400). A point closer than a second to the end would only make a part of the
    /// last frames, so it is left out. Null when the length is unknown and the parts go by seconds (FFmpeg counts them).
    /// </summary>
    /// <exception cref="ConversionRefusedException">
    /// Equal parts of a video of unknown length, or more than <see cref="MediaOptions.MaxSplitParts"/> parts.
    /// </exception>
    internal static IReadOnlyList<double>? SplitPoints(MediaOptions options, double? duration)
    {
        var known = duration is { } d && double.IsFinite(d) && d > 0;
        if (options.SplitParts > 1)
        {
            if (!known)
                throw new ConversionRefusedException("error.split_unknown_length");
            if (options.SplitParts > MediaOptions.MaxSplitParts)
                throw new ConversionRefusedException("error.too_many_parts", $"{options.SplitParts} > {MediaOptions.MaxSplitParts}");
            return [.. Enumerable.Range(1, options.SplitParts - 1).Select(i => duration!.Value * i / options.SplitParts)];
        }
        if (!known)
            return null;
        var every = Math.Max(1, options.SplitEverySeconds);
        // The points i × every before the last second: counted first, so a long film cut every second is refused
        // without listing them.
        var count = Math.Max(0, Math.Ceiling((duration!.Value - 1) / every) - 1);
        if (count + 1 > MediaOptions.MaxSplitParts)
            throw new ConversionRefusedException("error.too_many_parts", $"{count + 1:0} > {MediaOptions.MaxSplitParts}");
        return [.. Enumerable.Range(1, (int)count).Select(i => (double)i * every)];
    }

    /// <summary>
    /// False when a split into <paramref name="target"/> can't copy the streams: the target is one whose players Filee
    /// keeps to (<see cref="Remuxable"/>) and the video, or the sound it keeps, is not in that list (H.264 into WebM).
    /// A split never encodes, so it is refused before anything is written instead of failing in FFmpeg.
    /// </summary>
    internal static bool SplitTakes(string target, MediaInfo info, MediaOptions options) =>
        !Remuxable.TryGetValue(target, out var codecs)
        || info.Video?.Codec is { } video && codecs.Video.Contains(video)
            && (options.RemoveAudio || info.Audio is not { } audio || audio.Codec is { } sound && codecs.Audio.Contains(sound));

    /// <summary><see cref="ContainerArguments"/> as the segment muxer hands them to each part: <c>movflags=+faststart</c>.</summary>
    internal static string SegmentFormatOptions(string target)
    {
        var options = ContainerArguments(target).ToList();
        return string.Join(":", Enumerable.Range(0, options.Count / 2).Select(i => $"{options[2 * i].TrimStart('-')}={options[2 * i + 1]}"));
    }

    /// <summary>
    /// The start of a stream copy (<see cref="ClipCopy"/>, <see cref="SplitCopy"/>): the first video stream and the
    /// first audio track (none with <see cref="MediaOptions.RemoveAudio"/>) copied with their tags, the output and
    /// its container still to come.
    /// </summary>
    private static (List<string> Args, MediaTarget Spec) CopyStreams(string input, string target, IEnumerable<string> inputOptions,
        MediaOptions options, MediaInfo info)
    {
        var video = info.Video ?? throw new InvalidOperationException("The file has no video stream.");
        if (!VideoTargets.TryGetValue(target, out var spec))
            throw new NotSupportedException($"FFmpeg cannot write '{target}'.");
        var audio = !options.RemoveAudio && spec.AudioCodec is not null && info.Audio is not null;

        List<string> args = [.. Common, .. inputOptions, "-i", input, "-map", "0:V:0"];
        if (audio)
            args.AddRange(["-map", $"0:a:{info.Audio!.Ordinal}"]);
        args.AddRange(["-c", "copy"]);
        // Apple plays HEVC in MP4/MOV only under the "hvc1" tag (FFmpeg keeps "hev1" from some sources).
        if (video.Codec == "hevc" && target is "mp4" or "m4v" or "mov")
            args.AddRange(["-tag:v", "hvc1"]);
        if (!audio)
            args.Add("-an");
        // The copied packets keep their timestamps from the key frame on: shifted so the clip starts at 0.
        args.AddRange(["-avoid_negative_ts", "make_zero"]);
        args.AddRange(MetadataArguments());
        return (args, spec);
    }

    /// <summary>
    /// <c>-ss</c> before <c>-i</c> to start reading at <paramref name="from"/> seconds, a key frame; nothing at 0, so
    /// the file is read from its very first packet.
    /// </summary>
    internal static string[] SeekTo(double from) => from > 0 ? ["-ss", ClipRange.Ffmpeg(from)] : [];

    /// <summary>
    /// Progress as the time of each picture encoded (<see cref="FfmpegRunner.FrameTimeKey"/>), for runs that read with
    /// <c>-copyts</c>: there FFmpeg's <c>-progress</c> counts from its first report, not from 0, and falls short. Its
    /// lines still show the run is working while it reads past pictures it doesn't keep (the stall watch of
    /// <see cref="FfmpegRunner.RunAsync"/>), and are otherwise ignored.
    /// </summary>
    internal static readonly string[] FrameProgress =
        ["-progress", "pipe:1", "-stats_enc_pre:v:0", "pipe:1", "-stats_enc_pre_fmt:v:0", FfmpegRunner.FrameTimeKey + "={t}"];

    /// <summary>
    /// One frame at <paramref name="seconds"/> as a JPEG at most <paramref name="maxHeight"/> pixels high (square
    /// pixels, turned upright): the timeline and the large picture of the clip window. Reading starts at
    /// <paramref name="seek"/> (<see cref="KeyFrames.FindAsync"/>), and the frames before the time are dropped before
    /// they are scaled, counted in microseconds (<c>settb=AVTB</c>; an AVI counts in frames), so the picture is the
    /// first frame shown at or after the time, as a clip from there starts with. Its time is then made 0: FFmpeg drops
    /// a picture written before 0, as in a file whose own times start there.
    /// </summary>
    internal static List<string> FrameAt(string input, double seconds, SeekPoint seek, string output, int maxHeight, VideoStreamInfo? video) =>
        OneFrame(input, seconds, seek, output, (video is null ? "" : SquarePixels(video)) + $"scale=w=-2:h='trunc(min(ih,{Math.Max(16, maxHeight)})/2)*2'",
            ["-c:v", "mjpeg", "-q:v", "3"]);

    /// <summary>
    /// The frame at <paramref name="seconds"/> as a PNG at the size the video is shown at (square pixels, turned
    /// upright), for "Mark this frame": found as the window's picture at that time is (<see cref="FrameAt"/>), so it is
    /// the same frame. An HDR frame becomes ordinary colours (<see cref="LivePhotoWriter.ToneMap"/>, without its last
    /// step to 4:2:0, which would halve the colour detail of a picture going to RGB) when <paramref name="toneMap"/> is
    /// set (FFmpeg has zscale); otherwise its colours are written as decoded and look washed out.
    /// </summary>
    internal static List<string> StillAt(string input, double seconds, SeekPoint seek, string output, VideoStreamInfo video, bool toneMap) =>
        OneFrame(input, seconds, seek, output, (toneMap ? StillToneMap : "") + SquarePixels(video) + "format=rgb24", ["-c:v", "png"]);

    /// <summary>
    /// <see cref="LivePhotoWriter.ToneMap"/> for a still: the same chain without <c>format=yuv420p</c>. Measured 18 Nov
    /// 2026 on SMPTE bars in PQ HEVC (Ubuntu's FFmpeg 6.1): levels 0-255 either way, colour kept (mean saturation
    /// 72.46 against 71.92).
    /// </summary>
    internal static readonly string StillToneMap = ToneMapLinear() + ",zscale=t=bt709:m=bt709:r=tv,";

    /// <summary>
    /// The first frame shown at or after <paramref name="seconds"/>, read from <paramref name="seek"/> and through
    /// <paramref name="filters"/>, as one picture: what <see cref="FrameAt"/> and <see cref="StillAt"/> share, so the
    /// window's picture and a marked frame are found the same way.
    /// </summary>
    private static List<string> OneFrame(string input, double seconds, SeekPoint seek, string output, string filters, string[] codec) =>
    [
        .. Common, .. seek.Input, "-i", input, "-map", "0:V:0",
        "-vf", $"settb=AVTB,trim=start={seek.Time(seconds)},setpts=PTS-STARTPTS," + filters,
        "-frames:v", "1", "-update", "1", .. codec, "-f", "image2", output,
    ];

    /// <summary>
    /// Codecs a container takes as they are. A video whose streams are listed for the target is only rewrapped
    /// (stream copy): no quality loss, HDR and 10-bit kept, seconds instead of minutes. iPhone videos (HEVC or H.264
    /// with AAC in MOV) become MP4 this way. Only codecs the target's usual players handle are listed: MP4/MOV keep to
    /// what Apple devices and browsers play, WebM to what the WebM specification allows.
    /// </summary>
    internal static readonly Dictionary<string, (HashSet<string> Video, HashSet<string> Audio)> Remuxable = new()
    {
        ["mp4"] = (["h264", "hevc"], ["aac", "alac", "ac3", "eac3", "mp3"]),
        ["m4v"] = (["h264", "hevc"], ["aac", "alac", "ac3", "eac3", "mp3"]),
        ["mov"] = (["h264", "hevc", "prores"], ["aac", "alac", "ac3", "eac3", "mp3", "pcm_s16le", "pcm_s24le"]),
        ["mkv"] = (["h264", "hevc", "vp9", "av1"], ["aac", "alac", "ac3", "eac3", "mp3", "opus", "vorbis", "flac"]),
        ["webm"] = (["vp8", "vp9", "av1"], ["opus", "vorbis"]),
        ["ts"] = (["h264", "hevc"], ["aac", "ac3", "eac3", "mp3"]),
        ["m2ts"] = (["h264", "hevc"], ["aac", "ac3", "eac3"]),
    };

    /// <summary>Pixel formats players decode in hardware: 4:2:0 at 8 or 10 bits (phones record HDR video as 10-bit).</summary>
    private static readonly HashSet<string> PlayablePixelFormats = ["yuv420p", "yuvj420p", "yuv420p10le"];

    /// <summary>
    /// The options a rotated video is encoded with when <see cref="MediaOptions.TurnUpright"/> is all that keeps it
    /// from being copied (#1586), so turning it upright doesn't lower its quality: High (Small re-encodes anyway and
    /// keeps its own quality), and with the default codec an HEVC video stays HEVC where the target takes it, which
    /// keeps a phone's 10-bit HDR video in 10 bits with its colour tags (<see cref="HighBitDepthArguments"/>). In every
    /// other case the preset's options come back as they are.
    /// </summary>
    internal static MediaOptions UprightOptions(string target, VideoStreamInfo video, MediaOptions options)
    {
        if (!options.TurnUpright || video.Rotation % 360 == 0)
            return options;
        var asIs = options.Clone();
        asIs.TurnUpright = false;
        if (!CanCopyVideo(target, video, asIs))
            return options;
        var upright = options.Clone();
        upright.Quality = MediaQuality.High;
        if (options.VideoCodec == VideoCodec.Default && video.Codec == "hevc" && MediaCodecs.Effective(target, VideoCodec.Hevc) == VideoCodec.Hevc)
            upright.VideoCodec = VideoCodec.Hevc;
        return upright;
    }

    /// <summary>
    /// True when the video stream can be copied: the target container takes its codec in a pixel format players
    /// decode, it needs no scaling down, and the preset does not ask for a small file (Small always re-encodes; High
    /// and Balanced only describe how a video that has to be encoded anyway is encoded) or to turn a rotated video
    /// upright (<see cref="MediaOptions.TurnUpright"/>). A preset that asks for HEVC or AV1 copies only a video in
    /// that codec (an AV1 video goes into MP4 then too), and one that wants SDR everywhere
    /// (<see cref="HdrVideo.AlwaysSdr"/>) copies no HDR video this FFmpeg can convert.
    /// </summary>
    internal static bool CanCopyVideo(string target, VideoStreamInfo video, MediaOptions options)
    {
        // A size limit or a set bitrate encodes the video, so its bitrate can be capped or set (ForSizeLimit, AtBitrate).
        if (options.Quality == MediaQuality.Small || options.MaxSizeMb > 0 || options.VideoBitrateKbps > 0 || options.MaxSizePercent > 0 || options.MaxHeight > 0 && video.DisplayHeight > Math.Max(16, options.MaxHeight)
            || options.TurnUpright && video.Rotation % 360 != 0
            || MustConvertHdr(options, video)
            || video.Codec is not { } codec || !Remuxable.TryGetValue(target, out var codecs))
            return false;
        var takes = MediaCodecs.Effective(target, options.VideoCodec) switch
        {
            VideoCodec.Hevc => codec == "hevc",
            VideoCodec.Av1 => codec == "av1",
            // ffprobe reports codec_name "hap" for all three flavours (Hap1 / Hap5 / HapY), and Filee doesn't probe
            // codec_tag_string, so HAP always re-encodes to guarantee the chosen flavour, mod-4 size and PCM audio.
            VideoCodec.Hap or VideoCodec.HapAlpha or VideoCodec.HapQ => false,
            _ => codecs.Video.Contains(codec),
        };
        return takes && (codec == "prores" || video.PixelFormat is { } format && PlayablePixelFormats.Contains(format));
    }

    /// <summary>
    /// The encoder for a video that has to be encoded: the preset's codec where the target takes it (x265 for HEVC;
    /// SVT-AV1 for AV1, libaom where an FFmpeg lacks SVT-AV1; hap for HAP / HAP Alpha / HAP Q), else the target's usual one.
    /// </summary>
    /// <exception cref="InvalidOperationException">The FFmpeg in use has no encoder for the chosen codec.</exception>
    internal static string VideoEncoder(string target, string defaultEncoder, VideoCodec codec, IReadOnlySet<string>? encoders)
    {
        bool Has(string encoder) => encoders is null || encoders.Contains(encoder);
        switch (MediaCodecs.Effective(target, codec))
        {
            case VideoCodec.Hevc when Has("libx265"):
                return "libx265";
            case VideoCodec.Hevc:
                throw new InvalidOperationException("This FFmpeg has no HEVC encoder (libx265). Filee's FFmpeg download has one.");
            case VideoCodec.Av1 when Has("libsvtav1"):
                return "libsvtav1";
            case VideoCodec.Av1 when Has("libaom-av1"):
                return "libaom-av1";
            case VideoCodec.Av1:
                throw new InvalidOperationException("This FFmpeg has no AV1 encoder (libsvtav1 or libaom-av1). Filee's FFmpeg download has one.");
            case VideoCodec.Hap or VideoCodec.HapAlpha or VideoCodec.HapQ when Has("hap"):
                return "hap";
            case VideoCodec.Hap or VideoCodec.HapAlpha or VideoCodec.HapQ:
                throw new InvalidOperationException(OperatingSystem.IsMacOS()
                    ? "This FFmpeg has no HAP encoder (hap, needs libsnappy). Install ffmpeg-full from Homebrew (brew install ffmpeg-full) and select it in Settings → Engines."
                    : "This FFmpeg has no HAP encoder (hap, needs libsnappy). Filee's FFmpeg download has one.");
            default:
                return defaultEncoder;
        }
    }

    /// <summary>
    /// True when the audio stream can be copied: the container takes it, no bitrate is set and the channels stay
    /// as they are. HAP always writes 16-bit PCM instead of copying compressed sound.
    /// </summary>
    internal static bool CanCopyAudio(string target, AudioStreamInfo audio, MediaOptions options) =>
        !MediaCodecs.IsHap(target, options.VideoCodec)
        && options.Quality != MediaQuality.Small && options.AudioBitrateKbps <= 0
        && (options.AudioChannels is not (1 or 2) || options.AudioChannels == audio.Channels)
        && Remuxable.TryGetValue(target, out var codecs) && audio.Codec is { } codec && codecs.Audio.Contains(codec);

    /// <summary>
    /// Scales down to <paramref name="maxHeight"/> (never up) keeping the aspect ratio, and makes both sides a multiple
    /// of <paramref name="multiple"/> (2 for 4:2:0 encoders, 4 for HAP's 4×4 DXT texture blocks).
    /// </summary>
    internal static string ScaleFilter(int maxHeight, int multiple = 2) => maxHeight > 0
        ? $"scale=w=-{multiple}:h='trunc(min(ih,{Math.Max(16, maxHeight)})/{multiple})*{multiple}'"
        : $"scale=w='trunc(iw/{multiple})*{multiple}':h='trunc(ih/{multiple})*{multiple}'";

    /// <summary>
    /// DVD and DV frames are always 720×480 (NTSC) or 720×576 (PAL), shown at 4:3 or 16:9 through the pixel aspect.
    /// The picture is fitted into whichever of the two is closer to its own shape, with black bars for the rest.
    /// </summary>
    internal static string DvdOrDvFilter(VideoStreamInfo video, bool pal)
    {
        var height = pal ? 576 : 480;
        var aspect = video.DisplayAspect;
        var wide = aspect >= 1.55; // between 4:3 (1.33) and 16:9 (1.78)
        var frameAspect = wide ? 16 / 9.0 : 4 / 3.0;
        var (w, h) = aspect > frameAspect
            ? (720, Even(height * frameAspect / aspect))
            : (Even(720 * aspect / frameAspect), height);
        return $"scale={w}:{h},pad=720:{height}:(ow-iw)/2:(oh-ih)/2:black,setdar={(wide ? "16/9" : "4/3")}";
    }

    /// <summary>PAL (25 fps) for 25/50 fps sources, NTSC (29.97 fps) for everything else.</summary>
    internal static bool IsPal(double fps) => Math.Abs(fps - 25) < 0.5 || Math.Abs(fps - 50) < 1 || Math.Abs(fps - 12.5) < 0.3;

    /// <summary>
    /// The size limit (#553): the video bitrate in kbit/s that fits <paramref name="limitBytes"/> over
    /// <paramref name="seconds"/>, less the sound and a margin for the container; 0 when not even 100 kbit/s fits.
    /// </summary>
    internal static int FitBitrateKbps(long limitBytes, double seconds, int audioKbps)
    {
        var video = (int)(limitBytes * 8 * 0.95 / 1000 / seconds) - audioKbps;
        return video >= 100 ? video : 0;
    }

    /// <summary>
    /// The options a video with a size limit is encoded with, and the video bitrate that fits (0 when the length is
    /// unknown or nothing fits): the video is never copied as it is (<see cref="CanCopyVideo"/>), the sound is at most
    /// 96 kbit/s a track, and no graphics chip encodes, since software rate control keeps to the cap.
    /// </summary>
    internal static (MediaOptions Options, int Kbps) ForSizeLimit(MediaOptions media, MediaInfo info, long limitBytes, bool hasAudio = true)
    {
        var fitting = new Preset { Media = media }.Clone().Media;
        fitting.HardwareEncoding = false;
        fitting.AudioBitrateKbps = fitting.AudioBitrateKbps is > 0 and < 96 ? fitting.AudioBitrateKbps : 96;
        var audio = !hasAudio || fitting.RemoveAudio ? 0 : fitting.AudioBitrateKbps * info.AudioTracks.Count;
        var kbps = info.Duration is { TotalSeconds: > 0 } length ? FitBitrateKbps(limitBytes, length.TotalSeconds, audio) : 0;
        return (fitting, kbps);
    }

    /// <summary>
    /// The passes with the video's peaks capped at <paramref name="kbps"/> next to its constant quality: one encode,
    /// never larger than without the cap and usually within the size limit. VP9 and libaom's "-b:v 0" becomes the cap.
    /// </summary>
    internal static IReadOnlyList<FfmpegPass> WithMaxRate(IReadOnlyList<FfmpegPass> passes, int kbps) =>
        [.. passes.Select(pass => pass with { Arguments = WithMaxRate(pass.Arguments, kbps) })];

    private static List<string> WithMaxRate(IReadOnlyList<string> args, int kbps)
    {
        var result = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "-b:v" && i + 1 < args.Count && args[i + 1] == "0")
            {
                result.AddRange(["-b:v", $"{kbps}k"]);
                i++;
                continue;
            }
            result.Add(args[i]);
            if (args[i] is "-crf" or "-q:v" && i + 1 < args.Count)
            {
                result.AddRange([args[++i], "-maxrate", $"{kbps}k", "-bufsize", $"{kbps * 2}k"]);
            }
        }
        return result;
    }

    /// <summary>
    /// The passes with the video at <paramref name="kbps"/> instead of a constant quality (CRF or quantizer): an average
    /// bitrate, or with <paramref name="constant"/> a constant one (CBR) where the encoder is x264 or x265 (#1616).
    /// </summary>
    internal static IReadOnlyList<FfmpegPass> AtBitrate(IReadOnlyList<FfmpegPass> passes, int kbps, bool constant = false) =>
        [.. passes.Select(pass => pass with { Arguments = AtBitrate(pass.Arguments, kbps, constant) })];

    /// <summary>Whether <see cref="AtBitrate(IReadOnlyList{FfmpegPass}, int, bool)"/> can write CBR for this encoder.</summary>
    internal static bool TakesConstantBitrate(string encoder) => encoder is "libx264" or "libx265";

    private static List<string> AtBitrate(IReadOnlyList<string> args, int kbps, bool constant)
    {
        var result = new List<string>();
        var encoder = args.SkipWhile(a => a != "-c:v").Skip(1).FirstOrDefault();
        constant &= encoder is not null && TakesConstantBitrate(encoder);
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] is "-crf" or "-q:v" && i + 1 < args.Count)
            {
                result.AddRange(constant
                    ? ["-b:v", $"{kbps}k", "-minrate", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{kbps}k"]
                    : ["-b:v", $"{kbps}k", "-maxrate", $"{kbps * 3 / 2}k", "-bufsize", $"{kbps * 2}k"]);
                // x264 marks the stream CBR in its HRD data, which broadcast checkers read.
                if (constant && encoder == "libx264")
                    result.AddRange(["-x264-params", "nal-hrd=cbr"]);
                i++;
            }
            // libx265 ignores -minrate: strict-cbr makes it hold the rate rather than only cap it.
            else if (constant && encoder == "libx265" && args[i] == "-x265-params" && i + 1 < args.Count)
            {
                result.AddRange([args[i], args[i + 1] + ":strict-cbr=1"]);
                i++;
            }
            else if (args[i] == "-b:v" && i + 1 < args.Count && args[i + 1] == "0")
                i++; // VP9 / libaom's "constant quality" switch
            else
                result.Add(args[i]);
        }
        return result;
    }

    /// <param name="alpha">Keep the source's transparency where the codec can (VP9 only, #1198).</param>
    /// <param name="videoCodec">The effective <see cref="VideoCodec"/> when the encoder needs its flavour (HAP).</param>
    internal static IEnumerable<string> VideoCodecArguments(string target, string codec, MediaQuality quality, VideoStreamInfo video, bool pal,
        bool alpha = false, VideoCodec videoCodec = VideoCodec.Default)
    {
        // Constant quantizer for the MPEG-style codecs: 2 is the best useful value, 4 good, 7 visibly compressed.
        var quantizer = Text(Choose(quality, 2, 4, 7));
        switch (codec)
        {
            case "hap":
                // Vidvox HAP in MOV (#2331): FFmpeg's hap encoder only accepts rgba input (passing rgb0 warns and
                // auto-selects rgba); -format picks the DXT texture flavour (hap = DXT1 opaque, hap_alpha = DXT5
                // with alpha, hap_q = DXT5-YCoCg opaque). Rate-control options do not apply to HAP.
                return ["-c:v", "hap", "-format", HapFormat(videoCodec), "-pix_fmt", "rgba"];
            case "libx264":
                // CRF 18 is visually lossless, 23 is x264's default, 28 is clearly smaller. Preset medium is x264's
                // default speed/size balance; yuv420p (8-bit 4:2:0) is the only format every H.264 decoder plays.
                return ["-c:v", "libx264", "-preset", "medium", "-crf", Text(Choose(quality, 18, 23, 28)), "-pix_fmt", "yuv420p"];
            case "libx265":
                // x265's CRF 28 looks like x264's 23 at about half the size; 22 / 26 / 30 keep High clean and Small
                // clearly smaller than H.264 Small. Apple plays HEVC in MP4 / MOV only under the "hvc1" tag.
                return ["-c:v", "libx265", "-preset", "medium", "-crf", Text(Choose(quality, 22, 26, 30)),
                        .. HighBitDepthArguments(video), "-x265-params", "log-level=error",
                        .. target is "mp4" or "m4v" or "mov" ? ["-tag:v", "hvc1"] : Array.Empty<string>()];
            case "libsvtav1":
                // SVT-AV1 preset 8: fast enough on a desktop, a little larger than the slow presets.
                return ["-c:v", "libsvtav1", "-preset", "8", "-crf", Text(Choose(quality, 26, 32, 40)), .. HighBitDepthArguments(video)];
            case "libaom-av1":
                // Constant quality (-b:v 0 + CRF); cpu-used 6 with row multithreading and tiles keeps libaom bearable.
                return ["-c:v", "libaom-av1", "-b:v", "0", "-crf", Text(Choose(quality, 26, 32, 40)), "-cpu-used", "6", "-row-mt", "1",
                        "-tiles", "2x2", .. HighBitDepthArguments(video)];
            case "libvpx-vp9":
                // Constant quality mode (-b:v 0 + CRF). Row multithreading and speed 4 keep VP9 usable on a desktop:
                // the slower speeds gain little size for several times the encoding time. A transparent source keeps
                // its alpha (yuva420p) in WebM; IVF has no alpha side-data, and older libvpx builds refuse alpha with
                // alt-ref frames on.
                var keepAlpha = alpha && target != "ivf";
                return ["-c:v", "libvpx-vp9", "-b:v", "0", "-crf", Text(Choose(quality, 24, 32, 38)), "-row-mt", "1",
                        "-deadline", "good", "-cpu-used", "4", "-pix_fmt", keepAlpha ? "yuva420p" : "yuv420p",
                        .. keepAlpha ? ["-auto-alt-ref", "0"] : Array.Empty<string>()];
            case "mpeg4":
                // GOP 250 because the encoder's default of 12 bloats files. The frame rate is fixed because MPEG-4
                // part 2 cannot store the fine time bases of phone videos.
                return ["-c:v", "mpeg4", "-tag:v", "XVID", "-q:v", quantizer, "-g", "250", "-bf", "2",
                        "-pix_fmt", "yuv420p", .. FrameRate(NearestRate(video.FrameRate))];
            case "wmv2":
                return ["-c:v", "wmv2", "-q:v", quantizer, "-g", "250", "-pix_fmt", "yuv420p",
                        .. FrameRate(NearestRate(video.FrameRate))];
            case "libtheora":
                // Theora quality 0-10.
                return ["-c:v", "libtheora", "-q:v", Text(Choose(quality, 8, 6, 4)), "-pix_fmt", "yuv420p",
                        .. FrameRate(NearestRate(video.FrameRate))];
            case "mpeg2video" when target == "vob":
                // DVD-Video limits: peak 9.8 Mbit/s for video + audio, 1.8 Mbit VBV buffer, GOP of 15 (PAL) / 18 (NTSC).
                return ["-c:v", "mpeg2video", "-b:v", Text(Choose(quality, 8000, 6000, 4000)) + "k", "-maxrate", "9000k",
                        "-minrate", "0", "-bufsize", "1835k", "-g", pal ? "15" : "18", "-bf", "2", "-pix_fmt", "yuv420p",
                        "-r", pal ? "25" : "30000/1001"];
            case "mpeg2video":
                // mpg and mxf: constant quantizer, broadcast GOP of 15 and a frame rate MPEG-2 can signal.
                return ["-c:v", "mpeg2video", "-q:v", quantizer, "-g", "15", "-bf", "2", "-pix_fmt", "yuv420p",
                        "-r", BroadcastRate(video.FrameRate)];
            case "dvvideo":
                // DV is fixed at 25 Mbit/s: NTSC samples colour 4:1:1, PAL 4:2:0.
                return ["-c:v", "dvvideo", "-pix_fmt", pal ? "yuv420p" : "yuv411p", "-r", pal ? "25" : "30000/1001"];
            case "rawvideo":
                // YUV4MPEG2 (y4m): uncompressed 8-bit 4:2:0 frames accepted by every yuv4mpegpipe muxer and reader.
                return ["-c:v", "rawvideo", "-pix_fmt", "yuv420p"];
            case "ffv1":
                // Lossless archival video in NUT: without -pix_fmt FFmpeg keeps the source's format (10-bit, 4:2:2,
                // 4:4:4, alpha) where FFV1 has one, and picks the closest supported format for the rest. Not for 32-bit
                // float without alpha, which it picks and then refuses as experimental.
                return video.PixelFormat?.Contains("f32", StringComparison.Ordinal) == true && !video.HasAlpha
                    ? ["-c:v", "ffv1", "-pix_fmt", "yuv420p"]
                    : ["-c:v", "ffv1"];
            default:
                throw new NotSupportedException(codec);
        }
    }

    /// <summary>
    /// HEVC and AV1 keep 10 bits for 10-bit and HDR sources (Main 10; 8 bits would band and break HDR) and 8-bit 4:2:0
    /// for everything else, which every player decodes. HDR colour tags (BT.2020 primaries, PQ or HLG transfer) are
    /// written as the source has them.
    /// </summary>
    internal static string[] HighBitDepthArguments(VideoStreamInfo video)
    {
        var tenBit = video.IsHighBitDepth || video.IsHdr;
        return ["-pix_fmt", tenBit ? "yuv420p10le" : "yuv420p", .. tenBit ? ColorArguments(video) : []];
    }

    /// <summary>The source's colour tags (primaries, transfer, matrix), for 10-bit and HDR encodes.</summary>
    internal static List<string> ColorArguments(VideoStreamInfo video)
    {
        List<string> args = [];
        if (video.Color is { } color)
        {
            if (color.Primaries is { } primaries)
                args.AddRange(["-color_primaries", primaries]);
            if (color.Transfer is { } transfer)
                args.AddRange(["-color_trc", transfer]);
            if (color.Matrix is { } matrix)
                args.AddRange(["-colorspace", matrix]);
        }
        return args;
    }

    /// <summary><c>-r</c> for a rate, nothing when the source rate is unknown (FFmpeg then keeps its own guess).</summary>
    private static string[] FrameRate(string? rate) => rate is null ? [] : ["-r", rate];

    /// <summary>
    /// The source rate as a simple fraction: exact NTSC/film/PAL rates are kept, anything else (variable frame rate
    /// phone videos report averages like 29.87) is rounded to whole frames per second.
    /// </summary>
    internal static string? NearestRate(double fps)
    {
        if (fps <= 0)
            return null;
        foreach (var (num, den) in BroadcastRates)
        {
            if (Math.Abs(fps - (double)num / den) < 0.01)
                return den == 1 ? num.ToString(CultureInfo.InvariantCulture) : $"{num}/{den}";
        }
        return Math.Clamp((int)Math.Round(fps), 1, 120).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The broadcast rate closest to <paramref name="fps"/> (PAL's 25 when unknown).</summary>
    internal static string BroadcastRate(double fps)
    {
        if (fps <= 0)
            return "25";
        var (num, den) = BroadcastRates.MinBy(r => Math.Abs(fps - (double)r.Num / r.Den));
        return den == 1 ? num.ToString(CultureInfo.InvariantCulture) : $"{num}/{den}";
    }

    internal static IEnumerable<string> ContainerArguments(string target) => target switch
    {
        // Moves the index to the front so playback (and web streaming) can start before the file is loaded.
        "mp4" or "m4v" or "mov" or "3gp" or "3g2" or "m4a" or "m4b" or "m4r" => ["-movflags", "+faststart"],
        // Blu-ray / AVCHD transport stream: 192-byte packets with timestamps.
        "m2ts" => ["-mpegts_m2ts_mode", "1"],
        // DVD program stream: 10.08 Mbit/s mux rate and 2 KB sectors.
        "vob" => ["-muxrate", "10080000", "-packetsize", "2048"],
        // ID3v2.3 is what Windows Explorer and most car stereos read (FFmpeg writes 2.4 by default).
        "mp3" => ["-id3v2_version", "3"],
        // FFmpeg writes no tags into raw AAC unless asked; AacTags keeps them short enough for Windows.
        "aac" => ["-write_id3v2", "1"],
        // WAV is limited to 4 GB; long recordings switch to RF64 automatically.
        "wav" => ["-rf64", "auto"],
        _ => [],
    };

    internal static IEnumerable<string> MetadataArguments(int from = 0)
    {
        // Keep title, artist, dates, … (chapters are kept by default); an empty value removes a tag.
        yield return "-map_metadata";
        yield return from.ToString(CultureInfo.InvariantCulture);
        foreach (var tag in SourceOnlyTags)
        {
            yield return "-metadata";
            yield return tag + "=";
        }
    }

    /// <summary>
    /// Lyrics under another name (<c>UNSYNCEDLYRICS</c>, <c>lyrics-eng</c> read from an MP3) are written as <c>lyrics</c>
    /// (#2077), the name FFmpeg's MP3, M4A (<c>©lyr</c>) and Vorbis comment writers know; the old name goes, so the text
    /// isn't there twice.
    /// </summary>
    internal static IEnumerable<string> LyricsArguments((string Key, string Text)? lyrics)
    {
        // shortcut: the text goes on the command line (32,767 characters on Windows), so longer lyrics keep their own
        // name; an ffmetadata file input would lift that if it ever matters.
        if (lyrics is not { } tag || tag.Key.Equals("lyrics", StringComparison.OrdinalIgnoreCase) || tag.Text.Length > 16_000)
            return [];
        return ["-metadata", "lyrics=" + tag.Text, "-metadata", tag.Key + "="];
    }

    /// <summary>
    /// The music tags of an Ogg source (input 0), which live on its audio stream, as the output's global tags: that is
    /// where the other formats keep them. Goes after <see cref="MetadataArguments"/>; nothing for other sources.
    /// </summary>
    private static IEnumerable<string> OggTagArguments(MediaInfo info, string target, AudioStreamInfo audio)
    {
        if (!info.IsOgg)
            yield break;
        yield return "-map_metadata";
        yield return $"0:s:a:{audio.Ordinal}";
        // Mapping stream tags explicitly disables FFmpeg's automatic stream-tag copying, including the cover type.
        if (info.CoverStreamIndex is { } cover && CoverTargets.Contains(target))
        {
            yield return "-map_metadata:s:v:0";
            yield return $"0:s:{cover}";
        }
    }

    // ───────────────────────── Audio ─────────────────────────

    private static List<string> Audio(string input, string output, string target, MediaTarget spec, MediaOptions options, MediaInfo info,
        CoverExtras? extras)
    {
        var audio = info.Audio ?? throw new InvalidOperationException("The file has no audio track.");
        // An iPhone ringtone is a part of the sound (at most 40 s): the input is read from where it starts.
        var ringtone = RingtoneRange(target, options, info);
        List<string> args = [.. Common];
        if (ringtone is { } part)
            args.AddRange(["-ss", ClipRange.Ffmpeg(part.Start)]);
        args.AddRange(["-i", input]);
        var nextInput = 1;
        // Ogg: the tags, and the picture as a comment, come from a metadata file instead of the source.
        int? metadataInput = null;
        if (extras?.MetadataFile is { } metadata)
        {
            metadataInput = nextInput++;
            args.AddRange(["-i", metadata]);
        }
        // Recovered cover (a FLAC cover FFmpeg dropped, or an undecodable cover stream): mapped from a side file.
        int? externalCoverInput = null;
        if (info.CoverStreamIndex is null && extras?.ExternalCoverFile is { } externalCover && CoverTargets.Contains(target))
        {
            externalCoverInput = nextInput++;
            args.AddRange(["-i", externalCover]);
        }
        args.AddRange(["-map", $"0:a:{audio.Ordinal}"]);
        if (ringtone is { } window)
            args.AddRange(["-t", ClipRange.Ffmpeg(window.Length)]);
        args.AddRange(CoverArguments(info, target, externalCoverInput));
        if (extras is { AttachmentFile: { } picture, AttachmentMime: { } mime })
            args.AddRange(["-attach", picture, "-metadata:s:t", "mimetype=" + mime, "-metadata:s:t", "filename=" + Path.GetFileName(picture)]);
        if (CanCopyIntoAudio(target, audio, options))
        {
            // "Extract audio": the phone video's AAC goes into the M4A as it is, without a second encode.
            args.AddRange(["-c:a", "copy"]);
        }
        else
        {
            var codec = AudioEncoder(target, spec.AudioCodec!, options);
            args.AddRange(AudioCodecArguments(target, codec, options, audio, inVideo: false));
            args.AddRange(ChannelAndRateArguments(target, codec, options, audio.SampleRate));
        }
        args.AddRange(MetadataArguments(metadataInput ?? 0));
        args.AddRange(LyricsArguments(info.Lyrics));
        // Ogg, Opus and Matroska audio take the sound's tags over by themselves.
        if (target is not ("ogg" or "opus" or "mka"))
            args.AddRange(OggTagArguments(info, target, audio));
        args.AddRange(ContainerArguments(target));
        args.AddRange(["-f", spec.Muxer, "-progress", "pipe:1", output]);
        return args;
    }

    /// <summary>
    /// Maps the chosen cover picture into a target that holds a picture stream (<see cref="CoverTargets"/>): JPEG and
    /// PNG are copied as they are, while other codecs (WebP, BMP, GIF, TIFF) are re-encoded to JPEG so containers and
    /// players accept them. When FFmpeg couldn't read the source's cover (<paramref name="externalCoverInput"/>), the
    /// extracted JPEG/PNG is mapped as a front cover instead.
    /// </summary>
    internal static IEnumerable<string> CoverArguments(MediaInfo info, string target, int? externalCoverInput = null)
    {
        if (!CoverTargets.Contains(target))
            return [];
        if (info.CoverStreamIndex is { } cover)
        {
            if (info.CoverCodec is null or "mjpeg" or "png")
                return ["-map", $"0:{cover}", "-c:v", "copy", "-disposition:v:0", "attached_pic"];
            return ["-map", $"0:{cover}", "-c:v", "mjpeg", "-q:v", "2", "-pix_fmt", "yuvj420p", "-disposition:v:0", "attached_pic"];
        }
        if (externalCoverInput is { } inputIndex)
            return ["-map", $"{inputIndex}:0", "-c:v", "copy", "-disposition:v:0", "attached_pic", "-metadata:s:v:0", "comment=Cover (front)"];
        return [];
    }

    /// <summary>
    /// An M4R that is only a part of the sound (it doesn't start at the beginning or doesn't end at the end): the result
    /// says so, so the person isn't left to wonder why a song became thirty seconds. When the sound's length is unknown,
    /// one asked to be longer than <see cref="MediaOptions.MaxRingtoneLength"/> seconds.
    /// </summary>
    internal static bool RingtoneCutShort(string target, MediaOptions options, MediaInfo info)
    {
        if (target != "m4r")
            return false;
        if (info.Duration is not { TotalSeconds: > 0 } duration)
            return double.IsFinite(options.RingtoneLength) && options.RingtoneLength > MediaOptions.MaxRingtoneLength;
        var window = options.RingtoneWindow(duration.TotalSeconds);
        return window.Start > 0.05 || window.Length < duration.TotalSeconds - 0.05;
    }

    /// <summary>
    /// The part of the sound an iPhone ringtone (M4R) is made of: where it starts and how long it is (at most 40 s,
    /// <see cref="MediaOptions.RingtoneWindow"/>). Null for every other target, which keeps the whole sound.
    /// </summary>
    internal static (double Start, double Length)? RingtoneRange(string target, MediaOptions options, MediaInfo info) =>
        target == "m4r" ? options.RingtoneWindow(info.Duration?.TotalSeconds) : null;

    /// <summary>Audio codecs an audio target takes as they are (<see cref="MediaOptions.CopyAudioWhenPossible"/>).</summary>
    private static readonly Dictionary<string, HashSet<string>> CopyableAudio = new()
    {
        ["m4a"] = ["aac", "alac"],
        ["m4b"] = ["aac", "alac"],
        ["aac"] = ["aac"],
        ["mp3"] = ["mp3"],
        ["flac"] = ["flac"],
        ["opus"] = ["opus"],
        ["ogg"] = ["vorbis"],
    };

    /// <summary>
    /// True when the preset copies sound it can (<see cref="MediaOptions.CopyAudioWhenPossible"/>) and this sound can be
    /// copied into <paramref name="target"/>: the target takes its codec (only ALAC when the preset asks for Apple
    /// Lossless), and no bitrate, channel count or Small quality asks for an encode.
    /// </summary>
    internal static bool CanCopyIntoAudio(string target, AudioStreamInfo audio, MediaOptions options)
    {
        if (!options.CopyAudioWhenPossible || options.Quality == MediaQuality.Small || options.AudioBitrateKbps > 0
            || options.AudioChannels is 1 or 2 && options.AudioChannels != audio.Channels
            || audio.Codec is not { } codec || !CopyableAudio.TryGetValue(target, out var codecs) || !codecs.Contains(codec))
            return false;
        return MediaCodecs.Effective(target, options.AudioCodec) != Core.Presets.AudioCodec.Alac || codec == "alac";
    }

    // ───────────────────────── Same format as the audio ─────────────────────────

    /// <summary>
    /// The audio format a track of <paramref name="codec"/> is copied into as it is (#1490): its own file type where
    /// there is one, else Matroska audio, which holds any codec (AC-3, E-AC-3, DTS, TrueHD, big-endian PCM, …).
    /// </summary>
    internal static string CopyTargetFor(string? codec) => codec switch
    {
        "aac" or "alac" => "m4a",
        "mp3" => "mp3",
        "flac" => "flac",
        "opus" => "opus",
        "vorbis" => "ogg",
        // Little-endian PCM, as WAV holds it; over 4 GB it becomes RF64 (ContainerArguments).
        "pcm_u8" or "pcm_s16le" or "pcm_s24le" or "pcm_s32le" or "pcm_f32le" or "pcm_f64le" => "wav",
        _ => "mka",
    };

    /// <summary>
    /// "Same format as the audio": <paramref name="track"/> copied into <paramref name="target"/> without an encode, with
    /// the file's tags; no pictures, subtitles or data.
    /// </summary>
    internal static List<string> CopyAudio(string input, string output, string target, AudioStreamInfo track)
    {
        List<string> args = [.. Common, "-i", input, "-map", $"0:a:{track.Ordinal}", "-vn", "-sn", "-dn", "-c:a", "copy"];
        args.AddRange(MetadataArguments());
        args.AddRange(ContainerArguments(target));
        args.AddRange(["-f", AudioTargets[target].Muxer, "-progress", "pipe:1", output]);
        return args;
    }

    // ───────────────────────── Without metadata ─────────────────────────

    /// <summary>
    /// "Remove metadata": the file's video, audio and subtitle streams copied as they are into the same format, with no
    /// tags (title, artist, dates, location, camera, encoder), per-stream tags or chapters. Data tracks (an iPhone's
    /// timed location and camera metadata) are left out; album art stays.
    /// </summary>
    public static List<string> WithoutMetadata(string input, string output, string target, MediaInfo info)
    {
        var spec = VideoTargets.TryGetValue(target, out var video) ? video
            : AudioTargets.TryGetValue(target, out var audio) ? audio
            : throw new NotSupportedException($"FFmpeg cannot write '{target}'.");
        List<string> args = [.. Common, "-i", input];
        // A video's pictures without cover art (0:V); an audio file's cover art stays unless an undecodable attached
        // picture would make FFmpeg's stream copy fail.
        if (info.Video is not null)
            args.AddRange(["-map", "0:V?"]);
        else if (info.UndecodableCoverStreamIndex is null)
            args.AddRange(["-map", "0:v?"]);
        else if (info.CoverStreamIndex is { } cover)
            args.AddRange(["-map", $"0:{cover}"]);
        if (spec.AudioCodec is not null)
            args.AddRange(["-map", "0:a?"]);
        args.AddRange(["-map", "0:s?", "-c", "copy"]);
        if (info.Video?.Codec == "hevc" && target is "mp4" or "m4v" or "mov")
            args.AddRange(["-tag:v", "hvc1"]);
        args.AddRange(["-map_metadata", "-1", "-map_metadata:s", "-1", "-map_chapters", "-1", "-fflags", "+bitexact"]);
        // Attachments are an MKV's subtitle fonts (without them styled subtitles fall back to another font); each needs
        // its own file name and type tags. Only when there are any: FFmpeg refuses a specifier that matches nothing.
        if (info.HasAttachments)
            args.AddRange(["-map", "0:t", "-map_metadata:s:t", "0:s:t"]);
        // Not the empty tag an AAC file would get.
        if (target != "aac")
            args.AddRange(ContainerArguments(target));
        args.AddRange(["-max_muxing_queue_size", "4096", "-f", spec.Muxer, "-progress", "pipe:1", output]);
        return args;
    }

    /// <summary>
    /// The audio encoder of a target: the PCM format the preset picks for WAV and W64, ALAC for M4A / M4B when the
    /// preset asks for Apple Lossless, else the target's usual one.
    /// </summary>
    internal static string AudioEncoder(string target, string defaultEncoder, MediaOptions options) =>
        target is "wav" or "w64" ? WavCodec(options.WavFormat)
        : MediaCodecs.Effective(target, options.AudioCodec) == Core.Presets.AudioCodec.Alac ? "alac"
        : defaultEncoder;

    /// <summary>The PCM codec of a WAV sample format (little-endian, 8-bit is unsigned as WAV defines it).</summary>
    internal static string WavCodec(WavSampleFormat format) => format switch
    {
        WavSampleFormat.Pcm8 => "pcm_u8",
        WavSampleFormat.Pcm24 => "pcm_s24le",
        WavSampleFormat.Pcm32 => "pcm_s32le",
        WavSampleFormat.Float32 => "pcm_f32le",
        _ => "pcm_s16le",
    };

    /// <summary>
    /// Mono or stereo for any audio target (after the codec's own limits, so the user's choice wins), and the sample
    /// rate for WAV and W64, whose PCM takes any rate. Codecs with a fixed layout (AMR is mono, 8 kHz) are left alone.
    /// </summary>
    /// <param name="sourceSampleRate">
    /// The source's rate. DSD (DSF, DFF) decodes at 352.8 kHz or more: lossless and PCM targets get 88.2 kHz (the
    /// usual rate for DSD as PCM), Vorbis and WMA 44.1 kHz; the other lossy encoders pick a rate they support.
    /// </param>
    internal static IEnumerable<string> ChannelAndRateArguments(string target, string codec, MediaOptions options, int sourceSampleRate = 0)
    {
        if (options.AudioChannels is 1 or 2 && codec != "libopencore_amrnb")
        {
            yield return "-ac";
            yield return options.AudioChannels.ToString(CultureInfo.InvariantCulture);
        }
        if (target is "wav" or "w64" && options.AudioSampleRate is >= 8000 and <= 192000)
        {
            yield return "-ar";
            yield return options.AudioSampleRate.ToString(CultureInfo.InvariantCulture);
        }
        else if (sourceSampleRate > 192000 && (LosslessEncoders.Contains(codec) || codec.StartsWith("pcm_", StringComparison.Ordinal)))
        {
            yield return "-ar";
            yield return "88200";
        }
        else if (sourceSampleRate > 192000 && codec is "libvorbis" or "wmav2")
        {
            yield return "-ar";
            yield return "44100";
        }
    }

    private static readonly HashSet<string> LosslessEncoders = ["flac", "alac", "wavpack", "tta"];

    /// <summary>
    /// Encoder options for one audio codec. <see cref="MediaOptions.AudioBitrateKbps"/> wins when set (clamped to
    /// what the codec accepts); otherwise the quality picks a bitrate or VBR level. Lossless and PCM codecs ignore
    /// both. Channel counts the codec cannot store are mixed down.
    /// </summary>
    internal static List<string> AudioCodecArguments(string target, string codec, MediaOptions options, AudioStreamInfo audio, bool inVideo)
    {
        var quality = options.Quality;
        var requested = options.AudioBitrateKbps;
        var channels = audio.Channels > 0 ? audio.Channels : 2;
        List<string> args = ["-c:a", codec];

        switch (codec)
        {
            case "aac":
                // Per stereo pair: 256 kbit/s is transparent, 192 excellent, 128 fine for speech and small files.
                args.AddRange(Bitrate(requested > 0 ? requested : Scaled(Choose(quality, 256, 192, 128), channels), 16, 256 * channels));
                break;
            case "libopus":
                // Opus is transparent at about 128 kbit/s for stereo; 64 is still good for music.
                args.AddRange(Bitrate(requested > 0 ? requested : Scaled(Choose(quality, 160, 128, 64), channels), 6, 256 * channels));
                break;
            case "libmp3lame" when requested > 0 || inVideo:
                // Constant bitrate (variable-bitrate MP3 confuses AVI players' audio sync) from the MP3 bitrate table.
                args.AddRange(Bitrate(Snap(requested > 0 ? requested : Choose(quality, 256, 192, 128), Mp3Bitrates), 32, 320));
                break;
            case "libmp3lame":
                // LAME's VBR presets: V0 ≈ 245, V2 ≈ 190, V5 ≈ 130 kbit/s.
                args.AddRange(["-q:a", Text(Choose(quality, 0, 2, 5))]);
                break;
            case "libvorbis" when requested > 0:
                args.AddRange(Bitrate(requested, 32, 500));
                break;
            case "libvorbis":
                // Vorbis quality 6 ≈ 192, 4 ≈ 128, 2 ≈ 96 kbit/s.
                args.AddRange(["-q:a", Text(Choose(quality, 6, 4, 2))]);
                break;
            case "wmav2":
                // WMA 2 stores at most two channels.
                args.AddRange(Bitrate(requested > 0 ? requested : Choose(quality, 192, 128, 96), 32, 320));
                if (channels > 2)
                    args.AddRange(["-ac", "2"]);
                break;
            case "mp2":
                // Layer II allows only the bitrates of its table, and those only at 32 kHz or more.
                args.AddRange(Bitrate(Snap(requested > 0 ? requested : Choose(quality, 320, 224, 160), Mp2Bitrates), 32, 384));
                if (audio.SampleRate is > 0 and < 32000)
                    args.AddRange(["-ar", "32000"]);
                break;
            case "ac3" when target == "vob":
                // DVD audio is 48 kHz; 448 kbit/s is the DVD maximum for 5.1, 192 the usual stereo rate.
                args.AddRange(Bitrate(Snap(requested > 0 ? requested : channels > 2 ? 448 : 192, Ac3Bitrates), 64, 448));
                args.AddRange(["-ar", "48000"]);
                break;
            case "ac3":
                // Without a bitrate the encoder picks the standard rate for the channel layout (192k stereo, 448k 5.1).
                if (requested > 0)
                    args.AddRange(Bitrate(Snap(requested, Ac3Bitrates), 32, 640));
                break;
            case "eac3":
                // E-AC-3 takes any bitrate; per stereo pair 256 / 192 / 128 kbit/s like AAC.
                args.AddRange(Bitrate(requested > 0 ? requested : Scaled(Choose(quality, 256, 192, 128), channels), 32, 6144));
                break;
            case "libopencore_amrnb":
                // AMR-NB is defined for 8 kHz mono only; 12.2 kbit/s is its best mode.
                args.AddRange(["-ar", "8000", "-ac", "1", "-b:a", "12.2k"]);
                break;
            case "pcm_s16le" when target is "dv":
                args.AddRange(["-ar", "48000", "-ac", "2"]);
                break;
            case "pcm_s16le" when target is "mxf":
                // MXF (SMPTE 377) carries 48 kHz audio only.
                args.AddRange(["-ar", "48000"]);
                break;
            case "pcm_s16le" when target is "voc" && channels > 2:
                args.AddRange(["-ac", "2"]);
                break;
        }
        return args;
    }

    /// <summary>Bitrate for a stereo pair scaled to the channel count (mono gets half, 5.1 three times as much).</summary>
    private static int Scaled(int stereoKbps, int channels) => stereoKbps * Math.Clamp(channels, 1, 8) / 2;

    /// <summary>
    /// The bitrate in kbit/s <see cref="AudioCodecArguments"/> gives one track of <paramref name="channels"/>, for the
    /// size the compression window estimates (#1353); a VBR level counts at its usual average. Null for lossless and
    /// PCM codecs, whose size follows the sound itself.
    /// </summary>
    internal static int? AudioKbps(string codec, MediaOptions options, int channels)
    {
        var quality = options.Quality;
        var requested = options.AudioBitrateKbps;
        channels = channels > 0 ? channels : 2;
        return codec switch
        {
            "aac" => Math.Clamp(requested > 0 ? requested : Scaled(Choose(quality, 256, 192, 128), channels), 16, 256 * channels),
            "libopus" => Math.Clamp(requested > 0 ? requested : Scaled(Choose(quality, 160, 128, 64), channels), 6, 256 * channels),
            "libmp3lame" => requested > 0 ? Snap(requested, Mp3Bitrates) : Choose(quality, 245, 190, 130),
            "libvorbis" => requested > 0 ? requested : Choose(quality, 192, 128, 96),
            "wmav2" => requested > 0 ? requested : Choose(quality, 192, 128, 96),
            "mp2" => Snap(requested > 0 ? requested : Choose(quality, 320, 224, 160), Mp2Bitrates),
            "ac3" => requested > 0 ? Snap(requested, Ac3Bitrates) : channels > 2 ? 448 : 192,
            "eac3" => requested > 0 ? requested : Scaled(Choose(quality, 256, 192, 128), channels),
            "libopencore_amrnb" => 12,
            _ => null,
        };
    }

    private static string[] Bitrate(int kbps, int min, int max) => ["-b:a", Text(Math.Clamp(kbps, min, Math.Max(min, max))) + "k"];

    /// <summary>The largest allowed bitrate not above <paramref name="kbps"/> (the smallest one if all are above).</summary>
    internal static int Snap(int kbps, int[] allowed) => allowed.Where(a => a <= kbps).DefaultIfEmpty(allowed[0]).Max();

    private static readonly int[] Mp3Bitrates = [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] Mp2Bitrates = [32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384];
    private static readonly int[] Ac3Bitrates = [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, 448, 512, 576, 640];

    // ───────────────────────── Subtitles ─────────────────────────

    /// <summary>
    /// The first text subtitle track of a video as SRT, ASS or WebVTT (UTF-8). A track already in the target's format is
    /// copied as it is (an ASS track keeps its styles); others are converted by FFmpeg.
    /// </summary>
    /// <exception cref="InvalidOperationException">The video has no subtitle track, or only picture subtitles.</exception>
    private static List<string> Subtitles(string input, string output, string target, MediaInfo info)
    {
        var track = info.Subtitles.FirstOrDefault(s => s.Codec is { } codec && TextSubtitleCodecs.Contains(codec))
            ?? throw new InvalidOperationException(info.Subtitles.Count == 0
                ? "The video has no subtitle track."
                : "The video's subtitles are pictures (Blu-ray PGS, DVD or DVB subtitles), not text. Picture subtitles can't be turned into text without OCR.");
        var (muxer, encoder) = SubtitleTargets[target];
        var same = (target, track.Codec) is ("srt", "subrip" or "srt") or ("ass", "ass") or ("vtt", "webvtt");
        return [.. Common, "-i", input, "-map", $"0:{track.Index}", "-c:s", same ? "copy" : encoder, "-f", muxer, "-progress", "pipe:1", output];
    }

    // ───────────────────────── Animated GIF ─────────────────────────

    /// <summary>
    /// Animated GIF in two passes: the first finds the 256 colours that suit the whole clip best (palettegen), the
    /// second maps every frame to them (paletteuse). A single pass with a fixed palette looks banded; generating
    /// the palette in the same run would keep every frame in memory until the end. Frame rate and width are limited
    /// by the quality setting because GIF stores every frame uncompressed-ish and grows fast.
    /// </summary>
    private static List<FfmpegPass> AnimatedGif(string input, string output, MediaOptions options, MediaInfo info, string workDirectory, double speed)
    {
        var video = info.Video ?? throw new InvalidOperationException("The file has no video stream.");
        var quality = options.Quality;
        var chain = GifFrames(video, options.MaxHeight, fps: Choose(quality, 15, 12, 10), maxWidth: Choose(quality, 640, 480, 320), speed,
            alpha: video.HasAlpha);
        var palette = Path.Combine(workDirectory, $"palette-{Guid.NewGuid():N}.png");
        var colors = Choose(quality, 256, 256, 128);
        // Error diffusion looks best; ordered (Bayer) dithering compresses much better because it does not flicker.
        var dither = Choose(quality, "sierra2_4a", "bayer:bayer_scale=4", "bayer:bayer_scale=5");

        // Pass 1 reports no output time until the palette is written at the very end, so a second, discarded copy
        // of the frames goes to a null output whose per-frame stats (frame_time=<seconds>) serve as progress.
        List<string> first =
        [
            .. Common, "-i", input,
            "-filter_complex", $"[0:V:0]{chain},split[a][b];[a]palettegen=max_colors={colors}[palette]",
            "-map", "[palette]", "-frames:v", "1", "-update", "1", "-f", "image2", palette,
            "-map", "[b]", "-stats_enc_pre", "pipe:1", "-stats_enc_pre_fmt", FfmpegRunner.FrameTimeKey + "={t}", "-f", "null", "-",
        ];
        List<string> second =
        [
            .. Common, "-i", input, "-i", palette,
            "-filter_complex", $"[0:V:0]{chain}[frames];[frames][1:v]paletteuse=dither={dither}:diff_mode=rectangle[gif]",
            "-map", "[gif]", "-loop", "0", "-f", "gif", "-progress", "pipe:1", output,
        ];
        return [new FfmpegPass(first, 0.4), new FfmpegPass(second, 0.6)];
    }

    /// <summary>
    /// Animated PNG with FFmpeg's APNG encoder and muxer: full colour (24-bit RGB, no palette pass), looping, with the
    /// frame rate and width limits of GIF, since every frame is stored losslessly.
    /// </summary>
    private static List<string> AnimatedPng(string input, string output, MediaOptions options, MediaInfo info, double speed)
    {
        var video = info.Video ?? throw new InvalidOperationException("The file has no video stream.");
        var quality = options.Quality;
        var chain = GifFrames(video, options.MaxHeight, fps: Choose(quality, 15, 12, 10), maxWidth: Choose(quality, 640, 480, 320), speed);
        return
        [
            .. Common, "-i", input, "-map", "0:V:0", "-vf", chain, "-an",
            "-c:v", "apng", "-pix_fmt", "rgb24", "-pred", "mixed", "-plays", "0", "-f", "apng", "-progress", "pipe:1", output,
        ];
    }

    /// <summary>
    /// Animated WebP with FFmpeg's libwebp_anim encoder: one looping pass. Without this edge a video reached WebP
    /// through a single still frame (video → PNG → WebP), so the result was not animated.
    /// </summary>
    /// <remarks>
    /// The preset's image options decide the encoding, as for any WebP: "Lossless WEBP" (<see cref="ImageOptions.WebpLossless"/>)
    /// writes every frame losslessly, otherwise the image quality slider (<see cref="ImageOptions.Quality"/>) sets the lossy
    /// quality. Lossy output follows the video quality for frame rate and size limits (never upscaled): a 930 × 480 clip
    /// stays 930 × 480 at every quality, larger videos are scaled down to Full HD, 1280 or 854 px wide. Lossless output
    /// has no width limit (WebP's own limit is 16,383 px) and keeps up to 30 frames per second, so the files are large.
    /// </remarks>
    private static List<string> AnimatedWebp(string input, string output, MediaOptions options, ImageOptions image, MediaInfo info, double speed)
    {
        var video = info.Video ?? throw new InvalidOperationException("The file has no video stream.");
        var quality = options.Quality;
        var lossless = image.WebpLossless;
        var chain = lossless
            ? GifFrames(video, options.MaxHeight, fps: 30, maxWidth: 16_383, speed, alpha: video.HasAlpha)
            : GifFrames(video, options.MaxHeight, fps: Choose(quality, 20, 15, 12), maxWidth: Choose(quality, 1920, 1280, 854), speed, alpha: video.HasAlpha);
        // Lossless: -q:v is the effort spent on compressing (not the picture quality); 75 is a good size for the time.
        var webpQuality = lossless ? 75 : Math.Clamp(image.Quality, 1, 100);
        return
        [
            .. Common, "-i", input, "-map", "0:V:0", "-vf", chain, "-an",
            "-c:v", "libwebp_anim", "-lossless", lossless ? "1" : "0", "-q:v", webpQuality.ToString(CultureInfo.InvariantCulture),
            "-compression_level", "4", "-loop", "0", "-f", "webp", "-progress", "pipe:1", output,
        ];
    }

    /// <summary>
    /// Playback speed, frame rate, square pixels and size of the GIF frames (never upscaled). The speed changes the
    /// timestamps before the frame rate is taken, so a faster clip keeps the frame rate by leaving frames out, and a
    /// slower one repeats frames where the video has too few. HDR becomes SDR (<see cref="WantsSdr"/>), with
    /// <paramref name="alpha"/> where the format keeps transparency.
    /// </summary>
    private static string GifFrames(VideoStreamInfo video, int maxHeight, int fps, int maxWidth, double speed, bool alpha = false)
    {
        var height = maxHeight > 0 ? $"'min(ih,{Math.Max(16, maxHeight)})'" : "ih";
        var timing = double.IsFinite(speed) && speed is > 0 and not 1
            ? $"setpts=PTS/{speed.ToString("0.###", CultureInfo.InvariantCulture)},"
            : "";
        return $"{(video.CanToneMap ? BeforeToSdr(video) : "")}{timing}fps={fps},{SquarePixels(video)}scale=w='min(iw,{maxWidth})':h={height}:force_original_aspect_ratio=decrease:flags=lanczos" +
            (video.CanToneMap ? "," + ToSdrFilter(video, rgb: true, alpha) : "");
    }

    /// <summary>Images have no pixel aspect ratio: anamorphic video (DV, DVD) is stretched to square pixels first.</summary>
    internal static string SquarePixels(VideoStreamInfo video) =>
        Math.Abs(video.SampleAspect - 1) > 0.01 ? "scale=w='trunc(iw*sar/2)*2':h=ih,setsar=1," : "";

    // ───────────────────────── Still frame ─────────────────────────

    /// <summary>
    /// One full-size PNG frame from a tenth into the video (the first frames are often black), the start for video →
    /// image conversions (the image engines take it from there). Without this edge the route planner would reach
    /// images through an animated GIF of the whole video.
    /// </summary>
    private static List<string> PosterFrame(string input, string output, MediaInfo info)
    {
        var video = info.Video ?? throw new InvalidOperationException("The file has no video stream.");
        var seconds = (info.Duration?.TotalSeconds ?? 0) / 10;
        return
        [
            .. Common, "-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", input, "-map", "0:V:0",
            "-vf", SquarePixels(video) + "null", "-frames:v", "1", "-update", "1", "-c:v", "png", "-f", "image2",
            "-progress", "pipe:1", output,
        ];
    }

    // ───────────────────────── Still picture → video ─────────────────────────

    /// <summary>
    /// A video that shows the PNG <paramref name="input"/> for <see cref="StillDuration"/>. The image engines write
    /// that PNG at full size and colour, so pictures never pass through a 256-colour GIF on their way to video.
    /// </summary>
    /// <remarks>
    /// The PNG's ICC profile or colour chunks give the primaries and transfer (a Display P3 photo stays P3 in the
    /// video); RGB becomes BT.709 YUV in TV range, tagged as such. Transparent areas turn black, like the bars around
    /// a video. 30 frames per second play everywhere; identical frames cost x264 (tuned for stills) and VP9 almost
    /// nothing, so the quality is one step above the preset's (Balanced encodes like High): the file is about the
    /// size of one picture either way.
    /// </remarks>
    public static IReadOnlyList<FfmpegPass> PlanStill(string input, string output, string target, MediaOptions options, MediaInfo info)
    {
        var picture = info.Video ?? throw new InvalidOperationException("The file has no picture.");
        if (!PictureToVideoTargets.Contains(target))
            throw new NotSupportedException($"FFmpeg does not turn pictures into '{target}'.");
        var spec = VideoTargets[target];
        var quality = options.Quality == MediaQuality.Small ? MediaQuality.Balanced : MediaQuality.High;

        List<string> args =
        [
            .. Common, "-flags2", "+icc_profiles", "-loop", "1", "-framerate", "30", "-i", input, "-map", "0:V:0",
            "-t", StillDuration.TotalSeconds.ToString(CultureInfo.InvariantCulture),
            "-vf", $"premultiply=inplace=1,{StillScale(picture, options.MaxHeight)}:out_color_matrix=bt709:out_range=tv,format=yuv420p",
            .. VideoCodecArguments(target, spec.VideoCodec!, quality, picture, pal: false),
        ];
        if (spec.VideoCodec == "libx264")
            args.AddRange(["-tune", "stillimage"]);
        args.AddRange(["-colorspace", "bt709", "-an", .. ContainerArguments(target), "-f", spec.Muxer, "-progress", "pipe:1", output]);
        return [new FfmpegPass(args, 1)];
    }

    /// <summary>
    /// The picture's own size, made even (4:2:0) and scaled down only to <paramref name="maxHeight"/> or to what video
    /// players decode (<see cref="MaxVideoPixels"/>, <see cref="MaxVideoSide"/>), keeping the aspect ratio.
    /// </summary>
    internal static string StillScale(VideoStreamInfo picture, int maxHeight)
    {
        double width = picture.Width, height = picture.Height;
        if (width <= 0 || height <= 0)
            return ScaleFilter(maxHeight) + ":flags=lanczos";
        var factor = Math.Min(1, Math.Min(Math.Sqrt(MaxVideoPixels / (width * height)), MaxVideoSide / Math.Max(width, height)));
        if (maxHeight > 0)
            factor = Math.Min(factor, Math.Max(16, maxHeight) / height);
        return $"scale={EvenDown(width * factor)}:{EvenDown(height * factor)}:flags=lanczos";
    }

    // ───────────────────────── Helpers ─────────────────────────

    internal static T Choose<T>(MediaQuality quality, T high, T balanced, T small) => quality switch
    {
        MediaQuality.High => high,
        MediaQuality.Small => small,
        _ => balanced,
    };

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>FFmpeg's <c>-format</c> value for one of the HAP flavours.</summary>
    internal static string HapFormat(VideoCodec codec) => codec switch
    {
        VideoCodec.HapAlpha => "hap_alpha",
        VideoCodec.HapQ => "hap_q",
        _ => "hap",
    };

    internal static int Even(double value) => MultipleOf(value, 2);

    /// <summary>Rounds <paramref name="value"/> to the nearest multiple of <paramref name="multiple"/> (at least <paramref name="multiple"/>).</summary>
    internal static int MultipleOf(double value, int multiple) => Math.Max(multiple, (int)Math.Round(value / multiple) * multiple);

    /// <summary>The even number at or below <paramref name="value"/> (a tiny rounding margin keeps 1080.0000001 at 1080).</summary>
    private static int EvenDown(double value) => Math.Max(2, (int)Math.Floor(value / 2 + 1e-6) * 2);
}
