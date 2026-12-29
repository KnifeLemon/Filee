// What the FFmpeg engine needs to know about a media file before encoding it (duration, first video and first
// decodable audio stream, cover picture), read from ffprobe's JSON output.

using System.Globalization;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Media;

/// <summary>The first real video stream of a file (cover pictures are not counted).</summary>
/// <param name="Width">Coded width in pixels.</param>
/// <param name="Height">Coded height in pixels.</param>
/// <param name="SampleAspect">Pixel aspect ratio (1 for square pixels, 8/9 for NTSC DV 4:3, ...).</param>
/// <param name="Rotation">Display rotation in degrees from the display matrix (phones record portrait video this way).</param>
/// <param name="FrameRate">Average frames per second, 0 when unknown.</param>
/// <param name="Codec">FFmpeg's codec name (<c>h264</c>, <c>hevc</c>, …), null when unknown.</param>
/// <param name="PixelFormat">FFmpeg's pixel format (<c>yuv420p</c>, <c>yuv420p10le</c>, …), null when unknown.</param>
/// <param name="Color">Colour primaries, transfer and matrix as FFmpeg names them (<c>bt2020</c>, <c>smpte2084</c>, …).</param>
/// <param name="HeaderHash">
/// A hash of the codec's setup data (H.264 / HEVC parameter sets), equal only for streams a decoder reads with the same
/// setup; null when the file has none.
/// </param>
internal sealed record VideoStreamInfo(int Width, int Height, double SampleAspect, int Rotation, double FrameRate,
    string? Codec = null, string? PixelFormat = null, VideoColor? Color = null, string? HeaderHash = null)
{
    /// <summary>
    /// True for more than 8 bits per sample (yuv420p10le, p010le, yuv422p12le, …): phones' HDR video, ProRes, 10-bit
    /// HEVC and AV1. HEVC and AV1 targets keep 10 bits for these.
    /// </summary>
    public bool IsHighBitDepth => PixelFormat is { } format
        && (HighBitDepthSuffixes.Any(s => format.Contains(s, StringComparison.Ordinal))
            || HighBitDepthPrefixes.Any(p => format.StartsWith(p, StringComparison.Ordinal)));

    private static readonly string[] HighBitDepthSuffixes = ["p10", "p12", "p14", "p16"];
    private static readonly string[] HighBitDepthPrefixes = ["p010", "p012", "p016", "p210", "p216", "p410", "p416", "y210", "y212", "v210"];

    /// <summary>
    /// True when the decoded pictures carry an alpha channel: ProRes 4444 (yuva444p…), QuickTime Animation (argb), PNG
    /// in MOV and APNG (rgba), GIF (FFmpeg always decodes it to bgra, so an opaque GIF counts too). Palette formats
    /// (pal8) are left out, since they are as often opaque. A VP9 WebM with alpha reads as yuv420p: the alpha is a
    /// side stream that only libvpx's decoder reads.
    /// </summary>
    public bool HasAlpha => PixelFormat is { } format && AlphaPrefixes.Any(p => format.StartsWith(p, StringComparison.Ordinal));

    private static readonly string[] AlphaPrefixes = ["yuva", "rgba", "bgra", "argb", "abgr", "gbrap", "ya8", "ya16", "ayuv", "vuya"];

    /// <summary>True for HDR video: PQ (HDR10, Dolby Vision) or HLG transfer.</summary>
    public bool IsHdr => Color?.Transfer is "smpte2084" or "arib-std-b67";

    /// <summary>
    /// Dolby Vision without a picture other decoders can show (profile 5, AV1's 10.0): its colours are in Dolby's own
    /// space, which FFmpeg decodes as if they were ordinary ones, so they can't be converted. An iPhone's (8.4) has an
    /// HLG picture inside and isn't one.
    /// </summary>
    public bool DolbyVisionOnly { get; init; }

    /// <summary>
    /// The FFmpeg in use can turn this video's HDR into SDR (<see cref="MediaEncoding.ToSdrFilter"/>); false for an SDR
    /// video. Set by <see cref="MediaInfo.ProbeAsync"/>.
    /// </summary>
    public bool CanToneMap { get; init; }

    /// <summary>True when the picture is shown turned by 90° (FFmpeg rotates it upright while decoding).</summary>
    public bool IsRotated => Math.Abs(Rotation % 180) == 90;

    /// <summary>Height of the picture as it is displayed (the width for portrait phone videos).</summary>
    public int DisplayHeight => IsRotated ? Width : Height;

    /// <summary>Width ÷ height as the picture is displayed: pixel aspect and rotation applied.</summary>
    public double DisplayAspect
    {
        get
        {
            if (Width <= 0 || Height <= 0)
                return 16 / 9.0;
            var aspect = Width * SampleAspect / Height;
            return IsRotated ? 1 / aspect : aspect;
        }
    }
}

/// <summary>Colour description of a video stream, in FFmpeg's names; null parts are unknown.</summary>
internal sealed record VideoColor(string? Primaries, string? Transfer, string? Matrix, string? Range);

/// <summary>A subtitle stream of a file.</summary>
/// <param name="Index">The stream's index in the file (for <c>-map 0:index</c>).</param>
/// <param name="Codec">FFmpeg's codec name (<c>subrip</c>, <c>ass</c>, <c>mov_text</c>, <c>hdmv_pgs_subtitle</c>, …).</param>
/// <param name="Language">The language tag (<c>kor</c>, <c>eng</c>, …), null when the file doesn't say.</param>
internal sealed record SubtitleStreamInfo(int Index, string? Codec, string? Language);

/// <summary>An audio stream of a file.</summary>
/// <param name="Codec">FFmpeg's codec name (<c>aac</c>, <c>opus</c>, …), null when unknown.</param>
/// <param name="Ordinal">The audio track number in the file, including undecodable tracks (for <c>-map 0:a:Ordinal</c>).</param>
/// <param name="Language">The language tag (<c>fre</c>, <c>eng</c>, …), null when the file doesn't say.</param>
internal sealed record AudioStreamInfo(int Channels, int SampleRate, string? Codec = null, int Ordinal = 0, string? Language = null);

/// <summary>Summary of a media file.</summary>
/// <param name="Duration">Playing time, null when the container does not say (raw streams).</param>
/// <param name="Video">First video stream that is not a cover picture, if any.</param>
/// <param name="Audio">First audio stream FFmpeg can decode, or the first audio stream when none can be decoded;
/// a stream ffprobe names no codec for counts as undecodable when the codec table is known.</param>
/// <param name="CoverStreamIndex">Index of the chosen embedded cover picture (front cover or largest picture), if any.</param>
/// <param name="SubtitleStreams">Every subtitle stream in file order, null when there is none.</param>
/// <param name="RawStream">
/// A bare H.264 / H.265 stream with no container (a camera's .h264 / .h265): its frames carry no timestamps, so it is
/// always encoded, never copied into a container.
/// </param>
/// <param name="HasAttachments">The file carries attachments (an MKV's subtitle fonts).</param>
/// <param name="AudioStreams">Decodable audio streams in file order (all when none can be decoded), null for none or only one;
/// a stream ffprobe names no codec for counts as undecodable when the codec table is known.</param>
/// <param name="CopyAudio">The track "Same format as the audio" copies (#1490): the one marked default, else the first,
/// decodable or not; null for none.</param>
/// <param name="CoverCodec">FFmpeg's codec name for <paramref name="CoverStreamIndex"/> (<c>mjpeg</c>, <c>png</c>, <c>webp</c>, …), null when none or unknown.</param>
/// <param name="Lyrics">The file's lyrics tag (#2077): its name as FFmpeg reads it (<c>LYRICS</c>, <c>UNSYNCEDLYRICS</c>,
/// <c>lyrics-eng</c> from an MP3, …) and the text; null when there is none.</param>
/// <param name="UndecodableCoverStreamIndex">Index of an attached picture stream FFmpeg couldn't decode (width or height ≤ 0, e.g. JPEG data tagged as PNG), kept for raw-packet recovery.</param>
/// <param name="IsOgg">The source is an Ogg container, where FFmpeg exposes music tags on the audio stream.</param>
internal sealed record MediaInfo(TimeSpan? Duration, VideoStreamInfo? Video, AudioStreamInfo? Audio, int? CoverStreamIndex,
    IReadOnlyList<SubtitleStreamInfo>? SubtitleStreams = null, bool RawStream = false, bool HasAttachments = false,
    IReadOnlyList<AudioStreamInfo>? AudioStreams = null, AudioStreamInfo? CopyAudio = null, string? CoverCodec = null,
    (string Key, string Text)? Lyrics = null, int? UndecodableCoverStreamIndex = null, bool IsOgg = false)
{
    /// <summary>Decodable audio streams in file order (all when none can be decoded): <see cref="Audio"/> first;
    /// a stream ffprobe names no codec for counts as undecodable when the codec table is known.</summary>
    public IReadOnlyList<AudioStreamInfo> AudioTracks => AudioStreams ?? (Audio is null ? [] : [Audio]);

    /// <summary>
    /// The file is a stream without a container (a raw <c>.h264</c>, <c>.m2v</c>, <c>.m4v</c>:
    /// <c>KeyFrames.RawStreams</c>), whose frames FFmpeg times itself; <see cref="RawStream"/> is the H.264 and H.265
    /// ones.
    /// </summary>
    internal bool WithoutContainer { get; init; }

    /// <summary>
    /// The frame rate a stream without a container is read at (<c>-r</c> before <c>-i</c>, <see cref="ReadInput"/>): an
    /// MPEG-4 Part 2 stream's (<see cref="SeekPoint.ReadRate"/>), whose times FFmpeg makes a thousand times too small
    /// at NTSC rates; null for any other file.
    /// </summary>
    internal (long Num, long Den)? ReadRate { get; init; }

    /// <summary>The input options that read the file at <see cref="ReadRate"/>, if any.</summary>
    internal string[] ReadInput => KeyFrames.ReadArguments(ReadRate);

    /// <summary>
    /// The time base the frames of a stream without a container are timed in as FFmpeg decodes them (1/1200000, or for
    /// one read at <see cref="ReadRate"/>, one frame a tick, which FFmpeg's 1/1200000 holds exactly); null for any
    /// other file. An encode that keeps each frame's time encodes in it, or in 1/120000 where it is finer: left to
    /// FFmpeg's guess of the rate, a 120 fps H.264 stream's frames fell on one time.
    /// </summary>
    internal (long Num, long Den)? StreamTimeBase { get; init; }

    /// <summary>Every subtitle stream, in file order.</summary>
    public IReadOnlyList<SubtitleStreamInfo> Subtitles => SubtitleStreams ?? [];

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Runs ffprobe on <paramref name="input"/>; throws with FFmpeg's message when the file cannot be read, or refuses an
    /// .m4s media segment that needs its init segment (<see cref="DashSegment"/>). Audio selection follows the codecs
    /// that the ffmpeg beside this ffprobe can decode; the codec table is read on a worker thread, never on the caller's.
    /// </summary>
    public static async Task<MediaInfo> ProbeAsync(string ffprobe, string input, CancellationToken cancellationToken)
    {
        DashSegment.ThrowIfNeedsInitSegment(input);
        var result = await ProcessRunner.RunAsync(ffprobe,
            ["-hide_banner", "-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_data_hash", "MD5", .. MediaInput.Open(input)],
            ProbeTimeout, cancellationToken);
        if (result.ExitCode != 0)
        {
            var reason = FfmpegRunner.Summarize(result.StandardError);
            throw new InvalidOperationException($"FFmpeg cannot read this file{(reason.Length > 0 ? ": " + reason : ".")}");
        }
        var ffmpeg = Path.Combine(Path.GetDirectoryName(ffprobe) ?? "", EngineEnvironment.ProgramName("ffmpeg.exe"));
        var info = Parse(result.StandardOutput, await FfmpegConverter.DecodableCodecsOfAsync(ffmpeg).ConfigureAwait(false));
        // ffprobe's rate of a stream without a container is FFmpeg's guess, 25 fps, or its headers', which may be twice
        // it: its frames' own is timed from them (KeyFrames.RawRateAsync), so an encode's rate keeps every frame.
        if (info is { WithoutContainer: true, Video: { } video }
            && await KeyFrames.RawRateAsync(ffmpeg, ffprobe, input, cancellationToken).ConfigureAwait(false) is var ((num, den), paced, ticks))
            info = info with { Video = video with { FrameRate = num / (double)den }, ReadRate = paced ? (num, den) : null, StreamTimeBase = ticks };
        return info.Video is { IsHdr: true } ? info.WithToneMapping(await FfmpegConverter.FiltersOfAsync(ffmpeg).ConfigureAwait(false)) : info;
    }

    /// <summary>
    /// This file with <see cref="VideoStreamInfo.CanToneMap"/> set for an HDR video, where <paramref name="filters"/>,
    /// the filters of the FFmpeg in use, can convert it. Not when they couldn't be read (null): the video is then
    /// written as by an FFmpeg without them, where a missing filter would stop the conversion.
    /// </summary>
    internal MediaInfo WithToneMapping(IReadOnlySet<string>? filters) =>
        Video is { IsHdr: true, DolbyVisionOnly: false } hdr && filters is not null && filters.Contains("zscale") && filters.Contains("tonemap")
            ? this with { Video = hdr with { CanToneMap = true } }
            : this;

    /// <summary>
    /// The audio track Filee maps for the file (the first one FFmpeg can decode); 0 when it can't be probed,
    /// so FFmpeg reports the problem as before.
    /// </summary>
    internal static async Task<int> AudioTrackAsync(string ffprobe, string input, CancellationToken cancellationToken)
    {
        try
        {
            return (await ProbeAsync(ffprobe, input, cancellationToken).ConfigureAwait(false)).Audio?.Ordinal ?? 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception
            or IOException or ConversionRefusedException)
        {
            return 0;
        }
    }

    /// <summary>Parses ffprobe's JSON; null <paramref name="decodable"/> assumes every codec can be decoded;
    /// a stream ffprobe names no codec for counts as undecodable when the codec table is known.</summary>
    public static MediaInfo Parse(string json, IReadOnlySet<string>? decodable = null)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        VideoStreamInfo? video = null;
        (int Index, string Codec, bool IsFront, long Pixels, bool DirectCopy)? cover = null;
        (int Index, bool IsFront)? undecodableCover = null;
        List<SubtitleStreamInfo> subtitles = [];
        List<AudioStreamInfo> audios = [];
        List<AudioStreamInfo> undecodable = [];
        var audioOrdinal = 0;
        AudioStreamInfo? copy = null;
        var copyIsDefault = false;
        var attachments = false;
        double longestStream = 0;
        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                longestStream = Math.Max(longestStream, Number(stream, "duration"));
                switch (Text(stream, "codec_type"))
                {
                    case "video" when IsAttachedPicture(stream):
                        // Album art and thumbnails: kept for audio targets that can hold a cover, never encoded as video.
                        // Prefer the front cover over icons or back covers, then the largest picture, then JPEG/PNG that
                        // can be stream-copied without re-encoding.
                        var coverIndex = (int)Number(stream, "index");
                        var isFront = stream.TryGetProperty("tags", out var coverTags)
                            && string.Equals(Text(coverTags, "comment"), "Cover (front)", StringComparison.OrdinalIgnoreCase);
                        var coverWidth = (int)Number(stream, "width");
                        var coverHeight = (int)Number(stream, "height");
                        if (coverWidth <= 0 || coverHeight <= 0)
                        {
                            // FFmpeg couldn't decode this cover (e.g. JPEG data tagged as image/png): keep it out of
                            // CoverStreamIndex so it is never mapped directly, and remember it for raw-packet recovery.
                            if (undecodableCover is not { } bad || isFront && !bad.IsFront)
                                undecodableCover = (coverIndex, isFront);
                        }
                        else if (Text(stream, "codec_name") is { } coverCodec)
                        {
                            var directCopy = coverCodec is "mjpeg" or "png";
                            if (directCopy || decodable is null || decodable.Contains(coverCodec))
                            {
                                var pixels = (long)coverWidth * coverHeight;
                                if (cover is not { } best || (isFront, pixels, directCopy).CompareTo((best.IsFront, best.Pixels, best.DirectCopy)) > 0)
                                    cover = (coverIndex, coverCodec, isFront, pixels, directCopy);
                            }
                        }
                        break;
                    case "video" when video is null:
                        video = new VideoStreamInfo(
                            (int)Number(stream, "width"),
                            (int)Number(stream, "height"),
                            Ratio(Text(stream, "sample_aspect_ratio"), ':') is var sar and > 0 ? sar : 1,
                            RotationOf(stream),
                            FrameRateOf(stream),
                            Text(stream, "codec_name"),
                            Text(stream, "pix_fmt"),
                            ColorOf(stream),
                            Text(stream, "extradata_hash"))
                        { DolbyVisionOnly = IsDolbyVisionOnly(stream) };
                        break;
                    case "audio":
                        var sound = new AudioStreamInfo((int)Number(stream, "channels"), (int)Number(stream, "sample_rate"),
                            Text(stream, "codec_name"), audioOrdinal++,
                            stream.TryGetProperty("tags", out var audioTags) ? Text(audioTags, "language") : null);
                        if (copy is null || !copyIsDefault && Disposition(stream, "default"))
                            (copy, copyIsDefault) = (sound, Disposition(stream, "default"));
                        if (decodable is null || sound.Codec is { } name && decodable.Contains(name))
                            audios.Add(sound);
                        else
                            undecodable.Add(sound);
                        break;
                    case "attachment":
                        attachments = true;
                        break;
                    case "subtitle":
                        subtitles.Add(new SubtitleStreamInfo((int)Number(stream, "index"), Text(stream, "codec_name"),
                            stream.TryGetProperty("tags", out var tags) ? Text(tags, "language") : null));
                        break;
                }
            }
        }

        if (audios.Count == 0)
            audios = undecodable;
        var audio = audios.FirstOrDefault();
        var hasFormat = root.TryGetProperty("format", out var format);
        var seconds = hasFormat ? Number(format, "duration") : 0;
        if (seconds <= 0)
            seconds = longestStream;
        var container = hasFormat ? Text(format, "format_name") : null;
        return new MediaInfo(seconds > 0 ? TimeSpan.FromSeconds(seconds) : null, video, audio, cover?.Index,
            subtitles.Count > 0 ? subtitles : null, container is "h264" or "hevc", attachments,
            audios.Count > 1 ? audios : null, copy, cover?.Codec,
            hasFormat ? LyricsOf(format) : null, UndecodableCoverStreamIndex: undecodableCover?.Index, IsOgg: container == "ogg")
        {
            WithoutContainer = container?.Split(',').Any(KeyFrames.RawStreams.Contains) == true,
        };
    }

    /// <summary>
    /// The lyrics tag of the file (#2077), by any of the names taggers and FFmpeg give it. One named exactly
    /// <c>lyrics</c> wins wherever it stands: it often holds timed lyrics, with the plain text beside it as
    /// <c>UNSYNCEDLYRICS</c>, and is written under its own name, so another tag must not replace it.
    /// </summary>
    private static (string Key, string Text)? LyricsOf(JsonElement format)
    {
        if (!format.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object)
            return null;
        (string Key, string Text)? other = null;
        foreach (var tag in tags.EnumerateObject())
        {
            if (tag.Value.ValueKind != JsonValueKind.String || tag.Value.GetString() is not { Length: > 0 } text || !IsLyricsTag(tag.Name))
                continue;
            if (tag.Name.Equals("lyrics", StringComparison.OrdinalIgnoreCase))
                return (tag.Name, text);
            other ??= (tag.Name, text);
        }
        return other;
    }

    internal static bool IsLyricsTag(string name) =>
        name.Equals("lyrics", StringComparison.OrdinalIgnoreCase)
        || name.Equals("unsyncedlyrics", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("lyrics-", StringComparison.OrdinalIgnoreCase);

    /// <summary>The colour tags of a video stream; null when it has none ("unknown" counts as none).</summary>
    private static VideoColor? ColorOf(JsonElement stream)
    {
        string? Known(string name) => Text(stream, name) is { } value && value != "unknown" ? value : null;
        var color = new VideoColor(Known("color_primaries"), Known("color_transfer"), Known("color_space"), Known("color_range"));
        return color is { Primaries: null, Transfer: null, Matrix: null, Range: null } ? null : color;
    }

    /// <summary>
    /// <see cref="VideoStreamInfo.DolbyVisionOnly"/>: profile 5, or AV1's 10 with no compatible picture.
    /// </summary>
    private static bool IsDolbyVisionOnly(JsonElement stream) =>
        stream.TryGetProperty("side_data_list", out var sideData) && sideData.ValueKind == JsonValueKind.Array
        && sideData.EnumerateArray().Any(item => Number(item, "dv_profile") is var profile
            && (profile == 5 || profile == 10 && Number(item, "dv_bl_signal_compatibility_id") == 0));

    private static bool IsAttachedPicture(JsonElement stream) => Disposition(stream, "attached_pic");

    private static bool Disposition(JsonElement stream, string name) =>
        stream.TryGetProperty("disposition", out var disposition)
        && disposition.TryGetProperty(name, out var flag)
        && flag.ValueKind == JsonValueKind.Number && flag.GetInt32() == 1;

    /// <summary>Average frame rate; the nominal rate when the average is missing or nonsense (e.g. "0/0").</summary>
    private static double FrameRateOf(JsonElement stream)
    {
        var average = Ratio(Text(stream, "avg_frame_rate"), '/');
        if (average is > 0 and < 1000)
            return average;
        var nominal = Ratio(Text(stream, "r_frame_rate"), '/');
        return nominal is > 0 and < 1000 ? nominal : 0;
    }

    /// <summary>Rotation from the display matrix side data, or the older "rotate" tag.</summary>
    private static int RotationOf(JsonElement stream)
    {
        if (stream.TryGetProperty("side_data_list", out var sideData) && sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in sideData.EnumerateArray())
            {
                if (item.TryGetProperty("rotation", out var rotation) && rotation.ValueKind == JsonValueKind.Number)
                    return (int)Math.Round(rotation.GetDouble());
            }
        }
        return stream.TryGetProperty("tags", out var tags) && int.TryParse(Text(tags, "rotate"), out var rotate) ? rotate : 0;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>ffprobe writes most numbers as strings ("2.000000"), some as JSON numbers.</summary>
    private static double Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
            return 0;
        if (value.ValueKind == JsonValueKind.Number)
            return value.GetDouble();
        return value.ValueKind == JsonValueKind.String
               && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
               && double.IsFinite(number)
            ? number
            : 0;
    }

    /// <summary>"30000/1001" → 29.97, "16:9" → 1.78; 0 for missing or invalid values.</summary>
    private static double Ratio(string? text, char separator)
    {
        var parts = text?.Split(separator);
        return parts is [var n, var d]
               && double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
               && double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
               && den > 0
            ? num / den
            : 0;
    }
}
