// Video and audio conversion with FFmpeg (GPL-3.0 build, an optional download run as a separate program in
// engines/ffmpeg): video ↔ video (H.264, HEVC, AV1, …), video → animated GIF / APNG, a still frame or every frame
// (FrameSequenceWriter), audio extraction, subtitle extraction (the first text track as SRT / ASS / WebVTT), audio ↔
// audio and GIF, APNG or a still picture → video, and images → HEIC (FFmpeg's HEVC encoder, Filee's own container
// writer). Container and codec choices live in MediaEncoding, the process handling in FfmpegRunner, hardware encoders
// in HardwareVideo (options) and HardwareProbe (which one works here).
// Live / Motion Photos (Android, iPhone) give their video when a preset asks for it (LivePhotoSource, MotionPhoto), and
// a clip of a video becomes one (LivePhotoWriter). Clips and pictures are joined into one file by IMediaJoiner
// (MediaJoining), and "Remove metadata" copies a file's streams without its tags. "Cut a clip" copies or encodes a part
// of a video (CutClipAsync), and a video is split into parts by stream copy (SplitAsync).

using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Heic;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using Filee.Engines.Metadata;
using Filee.Engines.Ocr;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Engines.Media;

/// <summary>Converts video and audio files with Filee's own copy of FFmpeg.</summary>
/// <param name="logger">Receives which hardware encoders work and why a hardware encode was redone in software.</param>
public sealed partial class FfmpegConverter(ILogger? logger = null) : IConverter, IImageTransformer, IMediaJoiner, IAudioCopyTarget
{
    private static readonly ConcurrentDictionary<string, string> Versions = new();

    /// <summary><c>ffmpeg -version</c> and <c>-encoders</c> answer at once; a copy that does not is broken or hangs.</summary>
    internal static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10);

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    private (string Ffmpeg, string Ffprobe)? _tools;

    /// <summary>
    /// Picks the hardware encoder for (ffmpeg, codec, 10-bit, encoders) instead of <see cref="HardwareProbe.SelectAsync"/>.
    /// Tests put an encoder here that FFmpeg does not have, to see the software retry.
    /// </summary>
    internal Func<string, string, bool, IReadOnlySet<string>?, CancellationToken, Task<HardwareEncoder?>>? SelectHardware { get; init; }

    /// <summary>
    /// Changes what was read from a video before it is converted or joined. Tests see an FFmpeg without zscale or a
    /// Dolby Vision video this way, whatever FFmpeg they run with.
    /// </summary>
    internal Func<MediaInfo, MediaInfo> Probed { get; init; } = info => info;

    /// <summary>
    /// Finds the ExifTool that copies a camera RAW file's EXIF into a HEIC (<see cref="Metadata.RawExif"/>).
    /// </summary>
    internal Func<string?> LocateExifTool { get; init; } = RawExif.Locate;

    public string Id => "ffmpeg";
    public string DisplayName => "FFmpeg";

    /// <summary>
    /// FFmpeg's encoders use every core themselves, so two runs keep the CPU busy between files. Three is the measured
    /// best on a many-core machine, for software and hardware encodes alike, and it stays inside the three concurrent
    /// NVENC sessions GeForce drivers have allowed for years: a fourth job would fall back to a software encode on an older
    /// driver. Machines below 16 logical processors keep two.
    /// </summary>
    public int MaxParallelism => Environment.ProcessorCount >= 16 ? 3 : 2;

    /// <summary>Only HEIC, which ImageMagick reads and turns before x265 encodes it (Heic/HeicWriter); never video.</summary>
    public bool Transforms(string from, string to) => to == "heic" && FormatRegistry.FindById(from)?.Category != FormatCategory.Video;

    public IReadOnlyList<ConversionEdge> Edges { get; } = BuildEdges();

    /// <summary>
    /// Every video format (read by FFmpeg's demuxers) → every video target, animated GIF, APNG or WebP, a still PNG frame,
    /// every frame as PNG or JPG pictures (only when a preset asks for it, see <see cref="ConversionEdge.FrameSequence"/>),
    /// every audio target and SRT / ASS / WebVTT (its subtitles); every audio format → every audio target (including
    /// itself: re-encode with another bitrate); GIF, APNG and PNG → MP4, WEBM, MOV; every image ImageMagick reads →
    /// HEIC. Only formats the pinned build can write are targets (see MediaEncoding).
    /// </summary>
    /// <remarks>
    /// The GIF and APNG edges cost more (slow, large), so video → JPG / PDF / TIFF … goes through the still frame
    /// (video → PNG → image engines) and never renders an animation of a whole film just to take one frame of it.
    /// The other way, a photo (HEIC, JPG, …) reaches video as a full-colour PNG: the image engines' still → GIF and
    /// still → APNG edges cost 12 (<see cref="Magick.ImageEncoder.Edge"/>), so 10 + 11 beats 12 + 10 and 12 + 11.
    /// Animated GIF/WebP and PDF or TIFF pages keep the GIF route (10 + 10, APNG costs 10 + 11), which keeps their
    /// frames; an APNG goes straight to video.
    /// </remarks>
    private static List<ConversionEdge> BuildEdges()
    {
        // Local HLS playlists (.m3u8) are envelopes opened by HlsPlaylistConverter (IEnvelopeOpener) into ts or mp4
        // first; FFmpeg must not read .m3u8 directly so offline and path-safety checks always run.
        var videos = FormatRegistry.Known.Where(f => f.Category == FormatCategory.Video && f.Id is not (DvdVideoIso.IfoFormat or "m3u8")).Select(f => f.Id).ToList();
        var audios = FormatRegistry.Known.Where(f => f.IsSound).Select(f => f.Id);
        var videoTargets = MediaEncoding.VideoTargets.Keys.Append("png").ToList();
        return
        [
            .. from source in videos from target in videoTargets select new ConversionEdge(source, target),
            // A picture turned into a video has no sound: picture → video → audio would only make a silent file.
            .. from source in videos from target in MediaEncoding.AudioTargets.Keys
               select new ConversionEdge(source, target, NotForImageSources: true),
            // "Save every frame": a folder of numbered pictures, only when a preset asks for it (never in another route).
            .. from source in videos from target in MediaOptions.FrameTargets select new ConversionEdge(source, target, FrameSequence: true),
            // Subtitles out of a video. SRT is the hub to the other subtitle formats (the subtitle engine takes it on),
            // so ASS and WebVTT cost a little more and are only taken when they are the target.
            .. from source in videos from target in MediaEncoding.SubtitleTargets.Keys
               select new ConversionEdge(source, target, target == "srt" ? 10 : 11, NotForImageSources: true),
            .. videos.Select(source => new ConversionEdge(source, "gif", 15)),
            .. videos.Select(source => new ConversionEdge(source, "apng", 15)),
            // Animated WebP straight from FFmpeg. Cost 15 beats video → still PNG → WebP (10 + 10), which would make a
            // one-frame picture of the video; it also beats going through an animated GIF or APNG (15 + 10).
            .. videos.Select(source => new ConversionEdge(source, "webp", 15)),
            .. from source in audios from target in MediaEncoding.AudioTargets.Keys select new ConversionEdge(source, target),
            // A DVD-Video disc image (.iso) or folder (.ifo) is read as its chosen or default title (DvdVideoIso); a data
            // disc is refused there and still unpacks as an archive. Its video and its sound only, never as a step of a
            // longer route: a disc isn't a source of pictures, documents or text subtitles (a DVD's subtitles are pictures,
            // kept in MKV, or read with OCR straight into SRT / TXT by TesseractConverter and VisionConverter).
            .. from source in DvdVideoIso.Formats from target in MediaEncoding.VideoTargets.Keys
               select new ConversionEdge(source, target, DirectOnly: true),
            .. from source in DvdVideoIso.Formats from target in MediaEncoding.AudioTargets.Keys
               select new ConversionEdge(source, target, DirectOnly: true, NotForImageSources: true),
            .. MediaEncoding.PictureToVideoTargets.Select(target => new ConversionEdge("gif", target)),
            .. MediaEncoding.PictureToVideoTargets.Select(target => new ConversionEdge("apng", target, 11)),
            .. MediaEncoding.PictureToVideoTargets.Select(target => new ConversionEdge("png", target, 11)),
            // HEIC: ImageMagick reads, x265 encodes, Filee writes the container (see Heic/HeicWriter).
            .. ImageEncoder.Sources.Select(source => new ConversionEdge(source, "heic")),
            // The video of a Live / Motion Photo, only when a preset asks for it (see ConversionEdge.MotionPhoto).
            .. from source in MediaOptions.MotionPhotoSources from target in MediaOptions.MotionPhotoTargets
               select new ConversionEdge(source, target, MotionPhoto: true),
            // A clip of a video as a Live / Motion Photo, only when a preset asks for it (see ConversionEdge.LivePhoto).
            .. from source in videos
               from target in MediaOptions.LivePhotoTargets(LivePhotoKind.Apple).Union(MediaOptions.LivePhotoTargets(LivePhotoKind.Android))
               select new ConversionEdge(source, target, LivePhoto: true),
        ];
    }

    public EngineStatus GetStatus()
    {
        _tools = Locate();
        if (_tools is not { } tools)
            return EngineStatus.Unavailable("engine.reason.not_installed");
        try
        {
            return EngineStatus.Available(tools.Ffmpeg, $"FFmpeg {VersionOf(tools.Ffmpeg)}");
        }
        catch (ConversionRefusedException ex) when (ex.ErrorKey == AppLocalRuntime.BlockedErrorKey)
        {
            // Windows (Smart App Control) blocked ffmpeg.exe or one of its unsigned DLLs (#1847).
            return EngineStatus.Unavailable(AppLocalRuntime.BlockedReasonKey, ex.Detail);
        }
        catch (System.ComponentModel.Win32Exception ex) when (AppLocalRuntime.IsBlockedByWindows(ex))
        {
            return EngineStatus.Unavailable(AppLocalRuntime.BlockedReasonKey, $"{Path.GetFileName(tools.Ffmpeg)}, {ex.Message}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            // Present but broken, e.g. a DLL next to ffmpeg.exe is missing.
            return EngineStatus.Unavailable("engine.reason.error", ex.Message);
        }
    }

    public async Task<string> AudioCopyTargetAsync(string path, CancellationToken cancellationToken)
    {
        var (_, ffprobe) = _tools ?? Locate() ?? throw new InvalidOperationException("FFmpeg was not found.");
        // A playlist's sound is read from its first checked segment; the file itself only lists them.
        var (media, format) = FormatRegistry.Detect(path)?.Id == "m3u8" ? new HlsPlaylistConverter().FirstSegment(path) : (path, null);
        var info = await MediaInfo.ProbeAsync(ffprobe, MediaInput.For(media, format), cancellationToken);
        return info.CopyAudio is { } track ? MediaEncoding.CopyTargetFor(track.Codec) : throw new ConversionRefusedException("error.no_audio");
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var (ffmpeg, ffprobe) = _tools ?? Locate() ?? throw new InvalidOperationException("FFmpeg was not found.");
        await RequireDemuxerAsync(ffmpeg, step.From);
        if (step.MotionPhoto)
            return await ExtractMotionAsync(step, progress, cancellationToken);
        if (step.LivePhoto)
            return await LivePhotoWriter.ConvertAsync(ffmpeg, ffprobe, step, await EncodersOfAsync(ffmpeg), filter => HasFilter(ffmpeg, filter),
                progress, cancellationToken);
        if (step.To == "heic")
            return await HeicWriter.ConvertAsync(ffmpeg, step, progress, LocateExifTool, _logger, cancellationToken);
        var input = MediaInput.For(step.InputPath, step.From, step.WorkDirectory, step.Notice, step.Preset.Media.Dvd?.Title);
        var info = Probed(await MediaInfo.ProbeAsync(ffprobe, input, cancellationToken));
        // The tracks chosen in the "Choose the DVD title" window; without a choice every track is kept.
        if (step.Preset.Media.Dvd is { } dvd && MediaInput.IsDvdVideo(input))
            info = DvdVideoIso.Keep(info, dvd);
        progress?.Report(0.02);

        if (step.FrameSequence)
            return await FrameSequenceWriter.ConvertAsync(ffmpeg, step, input, info, progress, cancellationToken);
        if (step.Preset.CutsClipOf(step.From) && (MediaEncoding.VideoTargets.ContainsKey(step.To) || MediaEncoding.AudioTargets.ContainsKey(step.To)))
            return await CutClipAsync(ffmpeg, ffprobe, step, input, info, progress, cancellationToken);
        if (step.Preset.SplitsVideoOf(step.From) && MediaEncoding.VideoTargets.ContainsKey(step.To))
            return await SplitAsync(ffmpeg, step, input, info, progress, cancellationToken);
        // Subtitles that are all pictures (a Blu-ray or DVD rip) are read with OCR, more slowly, when Tesseract (or Apple
        // Vision) is there: FFmpeg can only take out text.
        if (MediaEncoding.SubtitleTargets.ContainsKey(step.To) && !MediaEncoding.HasTextSubtitles(info)
            && VideoSubtitleOcr.TrackFor(info, OcrLanguages.Parse(step.Preset.Pdf.OcrLanguage).Select(l => l.Code)) is { } pictures)
        {
            var recognizers = VideoSubtitleOcr.RecognizersFor(step.Preset) ?? throw new ConversionRefusedException("error.picture_subtitles_need_ocr");
            return await VideoSubtitleOcr.ConvertAsync(ffmpeg, ffprobe, step, input, pictures, info.Duration ?? TimeSpan.Zero, recognizers,
                progress, cancellationToken, _logger);
        }

        var output = step.Output.Allocate(FormatRegistry.Get(step.To).PrimaryExtension);
        if (output is null)
            return [];

        // A PNG is a still picture (from the image engines), shown for a few seconds.
        var still = step.From == "png";

        var media = step.Preset.Media;
        // "Same format as the audio" (#1490): the sound track as it is, in the format JobQueue read for it.
        var copy = step.Preset.TargetFormat == BuiltInData.SameAsAudio && !still && info.CopyAudio is { } track && MediaEncoding.AudioTargets.ContainsKey(step.To)
            ? MediaEncoding.CopyAudio(input, output, step.To, track)
            // "Remove metadata": the streams as they are, in the same format, without tags.
            : media.RemoveMetadata && step.From == step.To && !still
              && (MediaEncoding.VideoTargets.ContainsKey(step.To) || MediaEncoding.AudioTargets.ContainsKey(step.To))
                ? MediaEncoding.WithoutMetadata(input, output, step.To, info)
                : null;
        if (copy is not null)
        {
            try
            {
                await RunPassesAsync(ffmpeg, [new FfmpegPass(copy, 1)], output, info.Duration, progress, cancellationToken);
            }
            catch
            {
                TryDelete(output);
                throw;
            }
            progress?.Report(1);
            return [output];
        }

        // Album art prepared on the side for Ogg/Matroska, or recovered when FFmpeg couldn't decode or read the source's.
        var cover = !still ? await PrepareCoverAsync(ffmpeg, step, input, info, cancellationToken) : null;

        // The size limit (#553, #680): refused before anything is encoded when not even a low bitrate fits, else one encode with
        // the bitrate capped at what fits (MediaEncoding.ForSizeLimit), and another at that bitrate only if it missed.
        // HAP has no rate control, so size limits and bitrates are ignored for it (#2331).
        // A percentage of a playlist is of its joined segments, the file this step reads: the playlist is a few KB of text.
        var isHap = MediaCodecs.IsHap(step.To, media.VideoCodec);
        var noRateControl = isHap || step.To is "y4m" or "nut";
        var source = step.OriginalSourcePath is { } original && FormatRegistry.Detect(original)?.Id != "m3u8" ? original : step.InputPath;
        var limit = !still && !noRateControl && MediaEncoding.VideoTargets.ContainsKey(step.To) ? SizeLimit.ForVideo(media, source) : 0;
        var kbps = 0;
        if (limit > 0)
        {
            (media, kbps) = MediaEncoding.ForSizeLimit(media, info, limit, MediaEncoding.VideoTargets[step.To].AudioCodec is not null);
            if (kbps == 0 && info.Duration is { TotalSeconds: > 0 })
            {
                var detail = media.MaxSizePercent > 0
                    ? $"{info.Duration.Value.TotalSeconds:0} s in {media.MaxSizePercent}%"
                    : $"{info.Duration.Value.TotalSeconds:0} s in {media.MaxSizeMb:0.##} MB";
                throw new ConversionRefusedException("error.over_size_limit", detail);
            }
        }

        // A set video bitrate (#1616): software rate control, as for the size limit, and a size limit that needs less wins.
        // Not for DVD (VOB), DV, HAP, Y4M or NUT, which have no bitrate control.
        var bitrate = 0;
        if (!still && !noRateControl && media.VideoBitrateKbps > 0 && MediaEncoding.VideoTargets.ContainsKey(step.To) && step.To is not ("vob" or "dv"))
        {
            bitrate = media.VideoBitrateKbps;
            if (kbps > 0 && kbps < bitrate)
            {
                bitrate = kbps;
                step.Notice?.Invoke("notice.bitrate_lowered_for_size");
            }
            if (media.HardwareEncoding)
            {
                media = new Preset { Media = media }.Clone().Media;
                media.HardwareEncoding = false;
            }
        }

        // "Crop video" (#830): the box inside the black bars is found before anything is encoded.
        var crop = !still && VideoCrop.Crops(media.CropFrame) && MediaEncoding.VideoTargets.ContainsKey(step.To) && info.Video is { } shown
            ? await CropFilterAsync(ffmpeg, input, media.CropFrame, media.CropPosition, shown, info.Duration, cancellationToken)
            : null;

        var encoders = still ? null : await EncodersOfAsync(ffmpeg);
        if (crop is not null)
            media = MediaEncoding.CropOptions(step.To, media, info.Video!, encoders);
        // Hardware encoding (preset option): the first GPU encoder that passes its test encode, if any.
        HardwareEncoder? hardware = null;
        if (!still && MediaEncoding.HardwareCodec(step.To, media, info, encode: crop is not null) is { } codec)
        {
            var tenBit = HardwareVideo.TenBit(codec, MediaEncoding.AsEncoded(step.To, media, info.Video!));
            hardware = SelectHardware is { } select
                ? await select(ffmpeg, codec, tenBit, encoders, cancellationToken)
                : await HardwareProbe.SelectAsync(ffmpeg, codec, tenBit, encoders, _logger, cancellationToken);
        }

        // Video → animated GIF / APNG / WebP can play faster or slower (the image options' playback speed).
        var speed = step.To is "gif" or "apng" or "webp" ? step.Preset.Image.PlaybackSpeed : 1;
        IReadOnlyList<FfmpegPass> Plan(HardwareEncoder? encoder, bool subtitles, bool decodeOnGpu = true) => still
            ? MediaEncoding.PlanStill(input, output, step.To, media, info)
            : MediaEncoding.Plan(input, output, step.To, media, info, step.WorkDirectory, cover, encoders, encoder, speed, crop: crop,
                subtitles: subtitles, image: step.Preset.Image, decodeOnGpu: decodeOnGpu);
        IReadOnlyList<FfmpegPass> Capped(bool subtitles, bool decodeOnGpu = true) =>
            bitrate > 0 ? MediaEncoding.AtBitrate(Plan(hardware, subtitles, decodeOnGpu), bitrate, media.ConstantBitrate)
            : kbps > 0 ? MediaEncoding.WithMaxRate(Plan(hardware, subtitles, decodeOnGpu), kbps) : Plan(hardware, subtitles, decodeOnGpu);
        // Throws for a missing stream before anything is written (an existing file of that name stays untouched).
        var passes = Capped(subtitles: true);
        // FFmpeg reports the position in the output, which a speed change makes longer or shorter.
        var duration = still ? MediaEncoding.StillDuration
            : MediaEncoding.RingtoneRange(step.To, media, info) is { } ringtone ? TimeSpan.FromSeconds(ringtone.Length)
            : info.Duration / speed;
        // Picture subtitles (Blu-ray, DVD) can't go into MP4, MOV or WebM: with Tesseract (or Apple Vision) they are read as
        // text after the video is encoded, more slowly, and added as text tracks, unless the preset turns it off. MKV keeps
        // the pictures, faster. A language the video already keeps as text isn't read again.
        var asText = !still && step.Preset.Media.ReadPictureSubtitles && MediaEncoding.TextSubtitleEncoder(step.To) is not null
            ? VideoSubtitleOcr.TracksToRead(info, all: step.Preset.Media.Dvd is not null && MediaInput.IsDvdVideo(input),
                OcrLanguages.Parse(step.Preset.Pdf.OcrLanguage).Select(l => l.Code), into: step.To)
            : [];
        var readers = asText.Count > 0 ? VideoSubtitleOcr.RecognizersFor(step.Preset) : null;
        var whole = progress;
        if (readers is not null)
            progress = VideoSubtitleOcr.Part(whole, 0, 0.6);
        // With a size limit the first encode takes most of the bar, a second one (if needed) the rest.
        var encoding = limit > 0 && progress is not null ? new Progress<double>(p => progress.Report(p * 0.9)) : progress;
        var withoutSubtitles = false;
        try
        {
            withoutSubtitles = await RunWithoutSubtitlesOnFailureAsync(MediaEncoding.MapsSubtitles(passes),
                subtitles => RunWithFallbackAsync(subtitles ? passes : Capped(subtitles: false), hardware,
                    (encoder, decodeOnGpu) => Plan(encoder, subtitles, decodeOnGpu),
                    planned => RunPassesAsync(ffmpeg, planned, output, duration, encoding, cancellationToken), output, _logger, cancellationToken),
                output, _logger, cancellationToken);
            if (limit > 0)
                // A set bitrate (#1616) is where the second try starts, and CBR stays CBR.
                await FitAgainAsync(ffmpeg, step, input, output, media, info, encoders, cover, crop, limit, bitrate > 0 ? bitrate : kbps,
                    bitrate > 0 && media.ConstantBitrate, !withoutSubtitles, progress, cancellationToken);
        }
        catch
        {
            // Never leave a half-written file where the user expects a finished one.
            TryDelete(output);
            throw;
        }

        // MP3 lyrics as the USLT frame players read (#2077); the file is fine without, so a failure only leaves them as they are.
        if (step.To == "mp3" && info.Lyrics is not null && !still)
        {
            try
            {
                Id3Lyrics.ToUslt(output);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Couldn't write the lyrics of {Output} as a USLT frame", output);
            }
        }

        // The picture subtitles read as text. A failure leaves the video as it was encoded, without them, as before; so does
        // a size limit the video with them would miss (they are added after the video was made to fit).
        var readAsText = false;
        if (readers is not null && !withoutSubtitles)
        {
            try
            {
                readAsText = await VideoSubtitleOcr.AddAsTextAsync(ffmpeg, ffprobe, step, input, output, MediaEncoding.SubtitleTracks(step.To, info).Count,
                    asText, info.Duration ?? TimeSpan.Zero, readers, VideoSubtitleOcr.Part(whole, 0.6, 1), cancellationToken, _logger, limit);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Couldn't read the picture subtitles of {File} as text; the video is kept without them",
                    Path.GetFileName(step.InputPath));
            }
        }

        if (step.To == "aac" && !still)
            FitAacTags(output);

        if (!still && info.Video is { } picture)
            TellUnconvertedHdr(step, crop is null && !info.RawStream ? MediaEncoding.UprightOptions(step.To, picture, media) : media, picture,
                encoded: MediaEncoding.EncodesMotion(step.To, passes));

        // After the colours, since a file shows one notice, the last: lost subtitles can't be seen in the result.
        // The user learns that the subtitles are gone (#789); Blu-ray and DVD subtitles can't go into MP4, MOV or WebM,
        // and MKV keeps them: read as text when an OCR engine is there.
        if (withoutSubtitles)
            step.Notice?.Invoke("notice.subtitles_not_kept");
        else if (readAsText)
            step.Notice?.Invoke("notice.picture_subtitles_read_as_text");
        else if (!still && MediaEncoding.LeavesOutPictureSubtitles(step.To, info))
            step.Notice?.Invoke("notice.picture_subtitles_left_out");

        // A ringtone is only a part of the sound (at most 40 s): the result says so instead of leaving the person to wonder.
        if (MediaEncoding.RingtoneCutShort(step.To, media, info))
            step.Notice?.Invoke("notice.ringtone_cut");
        whole?.Report(1);
        return [output];
    }

    /// <summary>
    /// The size limit (#553), after the capped encode: usually it fits. A bitrate is an average, so when it missed, the
    /// video is encoded once more at a bitrate as much lower as it missed by, on the rest of the progress bar. Refuses
    /// when that still doesn't fit (or the length is unknown), rather than hand over a file too large.
    /// </summary>
    private static async Task FitAgainAsync(string ffmpeg, ConversionStep step, string input, string output, MediaOptions fitting,
        MediaInfo info, IReadOnlySet<string>? encoders, CoverExtras? cover, string? crop, long limit, int kbps, bool constant,
        bool subtitles, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var size = new FileInfo(output).Length;
        if (size > limit && kbps > 0)
        {
            kbps = (int)(kbps * (double)limit / size * 0.95);
            var again = progress is null ? null : new Progress<double>(p => progress.Report(0.9 + p * 0.1));
            var passes = MediaEncoding.AtBitrate(MediaEncoding.Plan(input, output, step.To, fitting, info, step.WorkDirectory, cover, encoders, null, 1, crop: crop,
                subtitles: subtitles), kbps, constant);
            await RunPassesAsync(ffmpeg, passes, output, info.Duration, again, cancellationToken);
            size = new FileInfo(output).Length;
        }
        if (size > limit)
            throw new ConversionRefusedException("error.over_size_limit", SizeLimit.Describe(size, limit));
    }

    /// <summary>
    /// The filters that crop the frame for "Crop video": to the ratio, or (<see cref="VideoCrop.Auto"/>) to the largest
    /// box cropdetect ends a few stretches of the video with. Refuses when that is the whole frame, rather than encode
    /// the video again as it was. A ratio box sits at <paramref name="position"/> (<see cref="VideoCrop.Positions"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">cropdetect failed, or wrote nothing, on every stretch.</exception>
    private static async Task<string> CropFilterAsync(string ffmpeg, string input, string frame, string position, VideoStreamInfo video, TimeSpan? duration,
        CancellationToken cancellationToken)
    {
        if (VideoCrop.TryParseRatio(frame, out var width, out var height))
        {
            if (!VideoCrop.TryParsePosition(position, out var fx, out var fy))
                (fx, fy) = (0.5, 0.5);
            var ratio = MediaEncoding.RatioBox(video, width, height, fx, fy);
            return MediaEncoding.IsWholeFrame(ratio, video)
                ? throw new ConversionRefusedException("error.crop_same_frame", frame)
                : MediaEncoding.CropFilter(video, ratio);
        }
        var boxes = new List<CropBox?>();
        var detected = false;
        var failure = "";
        foreach (var (at, seconds) in MediaEncoding.CropDetectStretches(duration?.TotalSeconds))
        {
            var result = await FfmpegRunner.RunAsync(ffmpeg, MediaEncoding.CropDetect(input, at, seconds, video), null, cancellationToken);
            var lines = result.StandardError.Split('\n');
            if (result.ExitCode != 0 || !MediaEncoding.HasCropLine(lines))
            {
                failure = result.StandardError.Trim();
                continue;
            }
            detected = true;
            boxes.Add(MediaEncoding.FinalCrop(lines));
        }
        if (!detected)
            throw new InvalidOperationException($"FFmpeg could not look for black bars: {failure}");
        if (MediaEncoding.LargestCrop(boxes) is not { } box || MediaEncoding.IsWholeFrame(box, video) || MediaEncoding.IsTooSmall(box, video))
            throw new ConversionRefusedException("error.no_black_bars");
        return MediaEncoding.CropFilter(video, box);
    }

    /// <remarks>
    /// Everything that can fail before FFmpeg writes (probing, the picture limit, preparing the slides) happens first, and
    /// nothing here deletes <paramref name="outputPath"/>: with "Overwrite" it may be the user's own file. A join that
    /// fails or is cancelled is undone by the queue, which deletes only paths that were the job's own.
    /// </remarks>
    public async Task JoinAsync(IReadOnlyList<string> inputPaths, string outputPath, string format, Preset preset,
        string workDirectory, IProgress<double>? progress, CancellationToken cancellationToken, Action<string>? notice = null)
    {
        var (ffmpeg, ffprobe) = _tools ?? Locate() ?? throw new InvalidOperationException("FFmpeg was not found.");
        var scratch = Path.Combine(workDirectory, "join-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        var media = preset.Media;

        List<string> args;
        TimeSpan duration;
        double start;
        // Burned-in subtitles use a scratch-relative file name; the burn pass runs in the scratch folder.
        string? workingDirectory = null;
        // Told once the joined file is written: the clips this FFmpeg couldn't turn into SDR (#2090), and a remark.
        List<string> unconverted = [];
        string? remark = null;
        if (media.Slideshow)
        {
            var slides = await PrepareSlidesAsync(ffmpeg, inputPaths, scratch, progress, cancellationToken);
            var encoder = MediaEncoding.VideoEncoder("mp4", "libx264", media.VideoCodec, await EncodersOfAsync(ffmpeg));
            args = MediaJoining.Slideshow(slides, outputPath, media, encoder, scratch);
            duration = MediaJoining.SlideshowDuration(slides.Count, media);
            start = 0.2;
        }
        else if (media.FrameSequence)
        {
            if (inputPaths.Count > MediaOptions.MaxSequenceFrames)
                throw new ConversionRefusedException("error.too_many_sequence_frames", $"{inputPaths.Count} > {MediaOptions.MaxSequenceFrames}");
            if (!MediaEncoding.VideoTargets.TryGetValue(format, out var targetSpec) || targetSpec.VideoCodec is null)
                throw new InvalidOperationException($"FFmpeg cannot write a frame sequence as '{format}'.");
            var firstInfo = await MediaInfo.ProbeAsync(ffprobe, Path.GetFullPath(inputPaths[0]), cancellationToken);
            var firstVideo = firstInfo.Video ?? throw new InvalidOperationException($"{Path.GetFileName(inputPaths[0])} has no image stream.");
            var list = Path.Combine(scratch, "frames.ffconcat");
            var fps = media.EffectiveSequenceFrameRate;
            await File.WriteAllTextAsync(list, MediaJoining.FrameSequenceConcatList(inputPaths, fps),
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
            var encoder = MediaEncoding.VideoEncoder(format, targetSpec.VideoCodec, media.VideoCodec, await EncodersOfAsync(ffmpeg));
            var (frameWidth, frameHeight) = firstVideo.IsRotated ? (firstVideo.Height, firstVideo.Width) : (firstVideo.Width, firstVideo.Height);
            args = MediaJoining.FrameSequence(list, inputPaths.Count, frameWidth, frameHeight, outputPath, format, media, encoder);
            duration = MediaJoining.FrameSequenceDuration(inputPaths.Count, media);
            start = 0.05;
        }
        else if (media.PictureAudioVideo)
        {
            if (inputPaths.Count != 2)
                throw new ConversionRefusedException(PictureAudioVideo.PairErrorKey);
            if (!MediaEncoding.VideoTargets.TryGetValue(format, out var targetSpec) || targetSpec.VideoCodec is null)
                throw new InvalidOperationException($"FFmpeg cannot write a picture + audio video as '{format}'.");
            var picturePath = Path.GetFullPath(inputPaths[0]);
            var audioFormat = FormatRegistry.Detect(inputPaths[1])?.Id;
            await RequireDemuxerAsync(ffmpeg, audioFormat);
            var audioPath = MediaInput.For(inputPaths[1], audioFormat, scratch);
            var pictureInfo = await MediaInfo.ProbeAsync(ffprobe, picturePath, cancellationToken);
            var picture = pictureInfo.Video ?? throw new InvalidOperationException($"{Path.GetFileName(inputPaths[0])} has no image stream.");
            var audioInfo = await MediaInfo.ProbeAsync(ffprobe, audioPath, cancellationToken);
            if (audioInfo.Audio is null)
                throw new ConversionRefusedException("error.no_audio");
            progress?.Report(0.05);
            var encoder = MediaEncoding.VideoEncoder(format, targetSpec.VideoCodec, media.VideoCodec, await EncodersOfAsync(ffmpeg));
            args = MediaJoining.PictureAudioVideo(picturePath, picture, audioPath, audioInfo, outputPath, format, media, encoder);
            duration = audioInfo.Duration ?? TimeSpan.Zero;
            start = 0.05;
        }
        else if (media.AddSubtitles)
        {
            if (inputPaths.Count < 2)
                throw new ConversionRefusedException(VideoSubtitles.PairErrorKey);
            if (!MediaEncoding.VideoTargets.TryGetValue(format, out var targetSpec) || targetSpec.VideoCodec is null
                || !MediaOptions.AddSubtitlesTargets.Contains(format))
                throw new InvalidOperationException($"FFmpeg cannot write subtitles into a video as '{format}'.");
            var subtitlePaths = inputPaths.Skip(1).ToList();
            if (media.BurnSubtitles && subtitlePaths.Count != 1)
                throw new ConversionRefusedException("error.burn_one_subtitle");
            var videoPath = Path.GetFullPath(inputPaths[0]);
            var videoFormat = FormatRegistry.Detect(videoPath)?.Id;
            await RequireDemuxerAsync(ffmpeg, videoFormat);
            var videoInput = MediaInput.For(videoPath, videoFormat, scratch);
            var videoInfo = Probed(await MediaInfo.ProbeAsync(ffprobe, videoInput, cancellationToken));
            if (videoInfo.Video is null)
                throw new ConversionRefusedException("error.no_video");
            var prepared = ExternalSubtitles.Prepare(subtitlePaths, videoPath, scratch, cancellationToken);
            progress?.Report(0.05);
            var encoders = await EncodersOfAsync(ffmpeg);
            if (media.BurnSubtitles)
            {
                var subtitle = prepared[0];
                var filter = MediaEncoding.BurnFilter(subtitle.RelativeName, subtitle.Format);
                var passes = MediaEncoding.Plan(videoInput, outputPath, format, media, videoInfo, scratch, encoders: encoders, burnFilter: filter);
                args = [.. passes[0].Arguments];
                workingDirectory = scratch;
            }
            else
            {
                var tracks = prepared.Select(p => new ExternalSubtitleTrack(p.Path, p.Format, p.Language, p.Title)).ToList();
                var passes = MediaEncoding.Plan(videoInput, outputPath, format, media, videoInfo, scratch, encoders: encoders, externalSubtitles: tracks);
                args = [.. passes[0].Arguments];
            }
            duration = videoInfo.Duration ?? TimeSpan.Zero;
            start = 0.05;
        }
        else
        {
            // Probing takes the first few percent.
            var clips = new List<(string Path, MediaInfo Info)>();
            for (var i = 0; i < inputPaths.Count; i++)
            {
                var clipFormat = FormatRegistry.Detect(inputPaths[i])?.Id;
                await RequireDemuxerAsync(ffmpeg, clipFormat);
                var path = MediaInput.For(inputPaths[i], clipFormat, scratch);
                clips.Add((path, Probed(await MediaInfo.ProbeAsync(ffprobe, path, cancellationToken))));
                progress?.Report(0.05 * (i + 1) / inputPaths.Count);
            }
            duration = TimeSpan.FromSeconds(clips.Sum(c => c.Info.Duration?.TotalSeconds ?? 0));
            start = 0.05;
            if (format == "mp4" && MediaJoining.M4sPair(clips) is { } pair)
            {
                if (!MediaEncoding.CanCopyVideo("mp4", pair.Video.Info.Video!, media)
                    || !MediaEncoding.CanCopyAudio("mp4", pair.Audio.Info.Audio!, media))
                    throw new InvalidOperationException("The selected streams or settings cannot be copied into MP4.");
                args = MediaJoining.MuxM4sPair(pair.Video, pair.Audio, outputPath);
                if (MediaEncoding.LeavesHdr("mp4", media, pair.Video.Info.Video!, encoded: false))
                    unconverted.Add(pair.Video.Path);
                duration = pair.Video.Info.Duration ?? TimeSpan.Zero;
            }
            else if (format == "m4a")
            {
                if (clips.FirstOrDefault(c => c.Info.Audio is null && c.Info.Video is null) is { Path: { } silent })
                    throw new InvalidOperationException($"{Path.GetFileName(silent)} has no sound.");
                args = MediaJoining.EncodeAudio(clips, outputPath, media, scratch);
            }
            else
            {
                // Files without pictures are the music (#1402), in their order, under the videos in theirs.
                var songs = clips.Where(c => c.Info.Video is null).ToList();
                var videos = clips.Where(c => c.Info.Video is not null).ToList();
                if (videos.Count == 0)
                    throw new InvalidOperationException("There is no video to put the music under.");
                JoinMusic? music = null;
                if (songs.Count > 0)
                {
                    if (videos.FirstOrDefault(c => c.Info.Duration is not { TotalSeconds: > 0 }) is { Path: { } unknown })
                        throw new InvalidOperationException($"FFmpeg can't tell how long {Path.GetFileName(unknown)} is, so the music can't be fitted to it.");
                    var seconds = videos.Sum(c => c.Info.Duration!.Value.TotalSeconds);
                    duration = TimeSpan.FromSeconds(seconds);
                    (music, var prepare) = MediaJoining.PlanMusic(songs, seconds, media.LoopMusic, Path.Combine(scratch, "music.flac"));
                    if (prepare is not null)
                    {
                        // Songs that repeat become one file first: a few percent, decoding sound is quick.
                        await RunJoinPassAsync(ffmpeg, prepare, duration, progress, start, start + 0.05, cancellationToken);
                        start += 0.05;
                    }
                }
                if (MediaJoining.CanCopyVideos([.. videos.Select(c => c.Info)], media)
                && MediaJoining.CanUseConcatList(videos.Select(c => c.Path)))
                {
                    var list = Path.Combine(scratch, "clips.txt");
                    await File.WriteAllTextAsync(list, MediaJoining.ConcatList(videos.Select(c => c.Path)), cancellationToken);
                    args = MediaJoining.CopyVideos(list, outputPath, videos[0].Info, music, media, scratch);
                    unconverted.AddRange(videos.Where(v => MediaEncoding.LeavesHdr("mp4", media, v.Info.Video!, encoded: false)).Select(v => v.Path));
                }
                else
                {
                    var encoder = MediaEncoding.VideoEncoder("mp4", "libx264", media.VideoCodec, await EncodersOfAsync(ffmpeg));
                    args = MediaJoining.EncodeVideos(videos, outputPath, media, encoder, scratch, music);
                    if (MediaEncoding.JoinWantsSdr(media, videos.Select(v => v.Info.Video)))
                        unconverted.AddRange(videos.Where(v => MediaEncoding.CannotToneMap(v.Info.Video!)).Select(v => v.Path));
                    if (videos.Any(v => v.Info.Video!.DolbyVisionOnly))
                        remark = "notice.dolby_vision_colors";
                }
            }
        }

        await RunJoinPassAsync(ffmpeg, args, duration, progress, start, 1, cancellationToken, workingDirectory);
        if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
            throw new InvalidOperationException("FFmpeg did not write any output.");
        foreach (var path in unconverted)
            LogUnconvertedHdr(path);
        if (remark is not null)
            notice?.Invoke(remark);
        progress?.Report(1);
    }

    /// <summary>Every picture fitted into the slideshow frame as a small JPEG in the work folder (a fifth of the progress).</summary>
    private static async Task<List<string>> PrepareSlidesAsync(string ffmpeg, IReadOnlyList<string> pictures, string scratch,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        // The queue checks the number of files; a multi-page picture can still give more slides than that.
        if (pictures.Count > MediaOptions.MaxSlides)
            throw new ConversionRefusedException("error.too_many_pictures", $"{pictures.Count} > {MediaOptions.MaxSlides}");
        var slides = new List<string>();
        for (var i = 0; i < pictures.Count; i++)
        {
            var slide = Path.Combine(scratch, $"slide-{i + 1:D4}.jpg");
            await RunJoinPassAsync(ffmpeg, MediaJoining.PrepareSlide(Path.GetFullPath(pictures[i]), slide,
                MediaJoining.SlideshowWidth, MediaJoining.SlideshowHeight), null, null, 0, 0, cancellationToken);
            slides.Add(slide);
            progress?.Report(0.2 * (i + 1) / pictures.Count);
        }
        return slides;
    }

    /// <summary>Runs one join pass, mapping FFmpeg's position onto <paramref name="from"/> … <paramref name="to"/> of the progress.</summary>
    private static async Task RunJoinPassAsync(string ffmpeg, IReadOnlyList<string> arguments, TimeSpan? duration, IProgress<double>? progress,
        double from, double to, CancellationToken cancellationToken, string? workingDirectory = null)
    {
        var total = duration?.TotalSeconds ?? 0;
        Action<double>? onPosition = progress is null || total <= 0
            ? null
            : seconds => progress.Report(from + (to - from) * Math.Clamp(seconds / total, 0, 1));
        var result = await FfmpegRunner.RunAsync(ffmpeg, arguments, onPosition, cancellationToken, workingDirectory: workingDirectory);
        if (result.ExitCode != 0)
        {
            var reason = FfmpegRunner.Summarize(result.StandardError);
            throw new InvalidOperationException($"FFmpeg failed (exit code {result.ExitCode}){(reason.Length > 0 ? ": " + reason : ".")}");
        }
    }

    /// <summary>
    /// "Cut a clip": the clip the window made (<see cref="MediaOptions.Clip"/>, kept inside the video). One stretch as
    /// recorded is copied as it is unless the preset asks for an exact cut (<see cref="MediaOptions.ExactCut"/>); a copy
    /// the target can't take (a codec its container doesn't hold) is encoded exactly instead, like the preset's other
    /// videos. Several parts, speeds, volumes, pauses or fades are encoded through one filter graph.
    /// </summary>
    private async Task<IReadOnlyList<string>> CutClipAsync(string ffmpeg, string ffprobe, ConversionStep step, string input, MediaInfo info,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        // A sound target is written by the sound clip, whatever the file holds besides the sound (an audiobook's chapter
        // pictures are a real video track): the graph leaves the picture out anyway.
        if (info.Video is null || !MediaEncoding.VideoTargets.ContainsKey(step.To))
        {
            if (info.Audio is null || !MediaEncoding.AudioTargets.ContainsKey(step.To))
                throw new InvalidOperationException("The file has no video stream.");
            return await CutSoundClipAsync(ffmpeg, ffprobe, step, input, info, progress, cancellationToken);
        }
        var media = step.Preset.Media;
        var edit = media.Clip!.Clamped(info.Duration?.TotalSeconds);
        // Reading (or a copy) starts at the key frame shown last before the clip's start, so the clip's first frame is
        // the one the clip window showed, also in an MPEG-TS file or an open group of pictures (KeyFrames).
        var seek = await KeyFrames.FindAsync(ffprobe, input, edit.Start, cancellationToken);
        var output = step.Output.Allocate(FormatRegistry.Get(step.To).PrimaryExtension);
        if (output is null)
            return [];
        var duration = TimeSpan.FromSeconds(edit.Length);
        if (!edit.IsPlainCut)
        {
            // Parts, speeds, volumes, pauses or fades: one filter graph, always encoded.
            try
            {
                var musicSources = !media.RemoveAudio
                    ? await PrepareClipMusicAsync(ffmpeg, ffprobe, edit, step.WorkDirectory, cancellationToken) : null;
                var pass = new FfmpegPass(MediaEncoding.ClipEditArguments(input, output, step.To, edit, media, info,
                    await EncodersOfAsync(ffmpeg), seek: seek, workDirectory: step.WorkDirectory, musicSources: musicSources), 1);
                await RunPassesAsync(ffmpeg, [pass], output, duration, progress, cancellationToken);
                await EnsureFramesAsync(ffprobe, output, seek, cancellationToken);
                TellUnconvertedHdr(step, media, info.Video);
            }
            catch
            {
                TryDelete(output);
                throw;
            }
            progress?.Report(1);
            return [output];
        }

        var clip = new ClipRange(edit.Parts[0].Start, edit.Parts[0].End);
        try
        {
            // A stream without a container has no times to place a copy by: encoded exactly instead, as is an HDR video
            // the preset wants in SDR everywhere.
            if (!media.ExactCut && !seek.Raw && !MediaEncoding.MustConvertHdr(media, info.Video))
            {
                try
                {
                    var start = await KeyFrames.CopyEndAsync(ffprobe, input,
                        await KeyFrames.CopyStartAsync(ffmpeg, ffprobe, input, seek, cancellationToken), clip.End, cancellationToken);
                    var copy = new FfmpegPass(MediaEncoding.ClipCopy(input, output, step.To, clip, start, media, info), 1);
                    await RunPassesAsync(ffmpeg, [copy], output, duration, progress, cancellationToken);
                    TellUnconvertedHdr(step, media, info.Video, encoded: false);
                    progress?.Report(1);
                    return [output];
                }
                catch (Exception ex) when (ex is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning("{File}: copying the clip failed ({Reason}); encoding it instead", input, ex.Message);
                    TryDelete(output);
                }
            }

            var encoders = await EncodersOfAsync(ffmpeg);
            HardwareEncoder? hardware = null;
            if (MediaEncoding.HardwareCodec(step.To, media, info, encode: true) is { } codec)
            {
                var tenBit = HardwareVideo.TenBit(codec, MediaEncoding.AsEncoded(step.To, media, info.Video));
                hardware = SelectHardware is { } select
                    ? await select(ffmpeg, codec, tenBit, encoders, cancellationToken)
                    : await HardwareProbe.SelectAsync(ffmpeg, codec, tenBit, encoders, _logger, cancellationToken);
            }
            IReadOnlyList<FfmpegPass> Plan(HardwareEncoder? encoder, bool decodeOnGpu = true) =>
                MediaEncoding.Plan(input, output, step.To, media, info, step.WorkDirectory, encoders: encoders, hardware: encoder, clip: clip,
                    clipSeek: seek, decodeOnGpu: decodeOnGpu);
            var passes = Plan(hardware);
            await RunWithFallbackAsync(passes, hardware, Plan,
                planned => RunPassesAsync(ffmpeg, planned, output, duration, progress, cancellationToken), output, _logger, cancellationToken);
            await EnsureFramesAsync(ffprobe, output, seek, cancellationToken);
            TellUnconvertedHdr(step, media, info.Video);
        }
        catch
        {
            TryDelete(output);
            throw;
        }
        progress?.Report(1);
        return [output];
    }

    /// <summary>
    /// Once a video is written: an HDR one this FFmpeg couldn't turn into SDR (#2090) is named in the log. One that is
    /// only Dolby Vision gets a notice on its result, since its colours come out wrong whatever the preset says; a copy
    /// still plays right.
    /// </summary>
    /// <param name="media">The options the video was written with.</param>
    /// <param name="encoded">False for a copy.</param>
    private void TellUnconvertedHdr(ConversionStep step, MediaOptions media, VideoStreamInfo video, bool encoded = true)
    {
        if (video.DolbyVisionOnly && encoded)
            step.Notice?.Invoke("notice.dolby_vision_colors");
        else if (MediaEncoding.LeavesHdr(step.To, media, video, encoded))
            LogUnconvertedHdr(step.InputPath);
    }

    private void LogUnconvertedHdr(string input) =>
        _logger.LogInformation("{File}: HDR video written without converting it to SDR, since no zscale and tonemap filters were found in this FFmpeg; it may look pale", input);

    /// <summary>
    /// A clip of a stream without a container (<see cref="SeekPoint.Raw"/>), whose length is unknown or only estimated
    /// from its bit rate, so a clip may not be kept within it beforehand (<see cref="ClipEdit.Clamped"/>): one past its
    /// end holds no frame, and fails as a clip with no part of the video left does. Only its first packet is read: a
    /// count of every packet of a large clip on a slow disk could run past the time limit.
    /// </summary>
    private static async Task EnsureFramesAsync(string ffprobe, string output, SeekPoint seek, CancellationToken cancellationToken)
    {
        if (!seek.Raw)
            return;
        var counted = await ProcessRunner.RunAsync(ffprobe,
            ["-hide_banner", "-v", "error", "-select_streams", "V:0", "-read_intervals", "%+#1", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0",
                output], TimeSpan.FromMinutes(1), cancellationToken);
        // csv: the count, then a comma in some formats (MPEG program streams).
        if (counted.ExitCode == 0 && !(long.TryParse(counted.StandardOutput.Trim().Split(',')[0], System.Globalization.CultureInfo.InvariantCulture,
                out var packets) && packets > 0))
            throw new InvalidOperationException("The clip has no part of the video left.");
    }

    /// <summary>
    /// "Cut a clip" of a sound (an MP3, a recording): the parts, volumes, speeds, fades and music the window made, always
    /// encoded through one filter graph (a sound takes moments to encode, and the cut is exact), written in the sound's
    /// own format.
    /// </summary>
    private async Task<IReadOnlyList<string>> CutSoundClipAsync(string ffmpeg, string ffprobe, ConversionStep step, string input, MediaInfo info,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var media = step.Preset.Media;
        var edit = media.Clip!.Clamped(info.Duration?.TotalSeconds);
        var output = step.Output.Allocate(FormatRegistry.Get(step.To).PrimaryExtension);
        if (output is null)
            return [];
        try
        {
            var cover = await PrepareCoverAsync(ffmpeg, step, input, info, cancellationToken);
            var musicSources = await PrepareClipMusicAsync(ffmpeg, ffprobe, edit, step.WorkDirectory, cancellationToken);
            var pass = new FfmpegPass(MediaEncoding.ClipSoundArguments(input, output, step.To, edit, media, info,
                workDirectory: step.WorkDirectory, musicSources: musicSources, cover: cover), 1);
            await RunPassesAsync(ffmpeg, [pass], output, TimeSpan.FromSeconds(edit.Length), progress, cancellationToken);
        }
        catch
        {
            TryDelete(output);
            throw;
        }
        if (step.To == "aac")
            FitAacTags(output);
        progress?.Report(1);
        return [output];
    }

    /// <summary>Keeps the tags of an AAC file short enough for Windows (#2404); other players read long ones too, so a failure is only logged.</summary>
    private void FitAacTags(string output)
    {
        try
        {
            AacTags.Fit(output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't shorten the tags of {Output}", output);
        }
    }

    /// <summary>
    /// Probes each song of <paramref name="edit"/>'s music for its audio track and, when several songs repeat past the
    /// end of the list (#1432), joins them into one FLAC in <paramref name="workDirectory"/> so <c>-stream_loop -1</c>
    /// repeats the whole list. Shared by export and <see cref="ClipPreview"/>.
    /// </summary>
    internal static async Task<IReadOnlyList<(string Path, int Track)>?> PrepareClipMusicAsync(
        string ffmpeg, string ffprobe, ClipEdit edit, string workDirectory, CancellationToken cancellationToken)
    {
        if (edit.Music is not { } song)
            return null;
        var playlist = song.Playlist;
        if (playlist.Count == 0)
            return null;
        var probed = new List<(string Path, int Track)>(playlist.Count);
        foreach (var item in playlist)
        {
            var full = Path.GetFullPath(item.Path);
            probed.Add((full, await MediaInfo.AudioTrackAsync(ffprobe, full, cancellationToken).ConfigureAwait(false)));
        }
        var prepared = Path.Combine(workDirectory, "clip-music-" + Guid.NewGuid().ToString("N")[..8] + ".flac");
        var (sources, prepare) = MediaEncoding.PlanClipMusic(edit, probed, prepared, workDirectory);
        if (prepare is not null)
        {
            Directory.CreateDirectory(workDirectory);
            var result = await FfmpegRunner.RunAsync(ffmpeg, prepare, null, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                var reason = FfmpegRunner.Summarize(result.StandardError);
                throw new InvalidOperationException($"FFmpeg failed (exit code {result.ExitCode}){(reason.Length > 0 ? ": " + reason : ".")}");
            }
        }
        return sources;
    }

    /// <summary>
    /// Prepares side inputs for cover art: Ogg/Opus comments and Matroska attachments from an ffprobe-visible stream,
    /// raw-packet recovery for an undecodable cover stream (e.g. JPEG data tagged as <c>image/png</c>), or a fallback
    /// read from a FLAC's PICTURE block when FFmpeg's demuxer dropped it (empty or >= 64-byte MIME).
    /// </summary>
    private static async Task<CoverExtras?> PrepareCoverAsync(string ffmpeg, ConversionStep step, string input, MediaInfo info,
        CancellationToken cancellationToken)
    {
        if (!MediaEncoding.AudioTargets.ContainsKey(step.To))
            return null;
        if (info.CoverStreamIndex is { } coverStream)
            return await CoverArt.PrepareAsync(ffmpeg, input, coverStream, step.To, step.WorkDirectory, cancellationToken, info.CoverCodec);
        if (info.UndecodableCoverStreamIndex is { } undecodableStream && CoverArt.KeepsCover(step.To)
            && await CoverArt.ExtractRawAsync(ffmpeg, input, undecodableStream, step.WorkDirectory, cancellationToken) is { } recovered)
            return await CoverArt.PrepareAsync(ffmpeg, input, recovered, step.To, step.WorkDirectory, cancellationToken);
        if (step.From == "flac" && CoverArt.KeepsCover(step.To)
            && FlacPicture.ReadCover(input, cancellationToken) is { } picture)
            return await CoverArt.PrepareAsync(ffmpeg, input, picture, step.To, step.WorkDirectory, cancellationToken);
        return null;
    }

    /// <summary>
    /// A video in parts (#1259), every so many seconds or in equal parts, copied as it is (<see cref="MediaEncoding.SplitCopy"/>).
    /// FFmpeg writes the parts into the work directory, and only once all are written do they move to their places as
    /// <c>name_part1</c>, <c>name_part2</c>, …: a failed or cancelled split leaves nothing half-done next to the video,
    /// and the number of parts (a key frame decides where each ends) is known before any name is taken.
    /// </summary>
    private static async Task<IReadOnlyList<string>> SplitAsync(string ffmpeg, ConversionStep step, string input, MediaInfo info,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        // A file split into its own format holds its streams already.
        if (step.From != step.To && !MediaEncoding.SplitTakes(step.To, info, step.Preset.Media))
            throw new ConversionRefusedException("error.split_needs_copy", $"{info.Video?.Codec}/{info.Audio?.Codec} → {step.To}");
        var extension = FormatRegistry.Get(step.To).PrimaryExtension.TrimStart('.');
        // In the job's work directory, which the queue deletes afterwards, after a failure too.
        var scratch = Directory.CreateDirectory(Path.Combine(step.WorkDirectory, "split-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        // The segment muxer reads % in the name as the part number: a % in the folder stays a %.
        var pattern = Path.Combine(scratch.Replace("%", "%%"), "part%04d." + extension);
        var pass = new FfmpegPass(MediaEncoding.SplitCopy(input, pattern, step.To, step.Preset.Media, info), 1);
        await RunPassAsync(ffmpeg, pass, info.Duration, progress, 0, cancellationToken);
        var parts = Directory.GetFiles(scratch, "part*." + extension).Order(StringComparer.Ordinal).ToList();
        if (parts.Count == 0 || parts.Any(part => new FileInfo(part).Length == 0))
            throw new InvalidOperationException("FFmpeg did not write any output.");

        var written = new List<string>();
        var digits = parts.Count.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        for (var i = 0; i < parts.Count; i++)
        {
            var output = step.Output.Allocate(extension, PartSuffix(i + 1, digits));
            if (output is null)
                continue;
            File.Move(parts[i], output, overwrite: true);
            written.Add(output);
        }
        progress?.Report(1);
        return written;
    }

    /// <summary>
    /// The name suffix of part <paramref name="number"/>: <c>_part1</c>, or <c>_part01</c> when there are ten or more, so
    /// the parts sort in order everywhere.
    /// </summary>
    internal static string PartSuffix(int number, int digits) =>
        "_part" + number.ToString(new string('0', Math.Max(1, digits)), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The video of a Live / Motion Photo as <see cref="ConversionStep.To"/>: copied out of the photo (or from next to
    /// it) into the work directory, converted there like any video and moved into place once finished, so a failure
    /// never touches a file the output would replace.
    /// </summary>
    private async Task<IReadOnlyList<string>> ExtractMotionAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var (video, companion) = await LivePhotoSource.ExtractAsync(step.InputPath, step.From, step.WorkDirectory, _logger, cancellationToken);
        var staged = new StagedOutput(step.Output, step.WorkDirectory, companion);
        var written = await ConvertAsync(step with { InputPath = video, From = "mov", MotionPhoto = false, Output = staged },
            progress, cancellationToken);
        return staged.Commit(written);
    }

    /// <summary>
    /// Hands out paths in the work directory for outputs whose real path comes from <paramref name="final"/>. That one
    /// is never <paramref name="companion"/>: with "overwrite", IMG_0001.HEIC → MOV would otherwise be written over
    /// IMG_0001.MOV, the Live Photo's own video, so it gets a numbered name instead.
    /// </summary>
    private sealed class StagedOutput(IOutputAllocator final, string workDirectory, string? companion) : IOutputAllocator
    {
        private readonly Dictionary<string, string> _paths = [];

        public string? Allocate(string extension, string? suffix = null)
        {
            var path = final.Allocate(extension, suffix);
            for (var n = 2; path is not null && companion is not null && SamePath(path, companion); n++)
                path = final.Allocate(extension, $"{suffix} ({n})");
            if (path is null)
                return null;
            var temp = Path.Combine(workDirectory, Guid.NewGuid().ToString("N") + "." + extension.TrimStart('.'));
            _paths[temp] = path;
            return temp;
        }

        public IReadOnlyList<string> Commit(IReadOnlyList<string> written) =>
            written.Select(temp =>
            {
                File.Move(temp, _paths[temp], overwrite: true);
                return _paths[temp];
            }).ToList();

        private static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Runs <paramref name="passes"/>, planned with <paramref name="hardware"/>. When a hardware encode fails (a driver
    /// error, a picture larger than the chip encodes, …) the file is encoded again as <paramref name="plan"/> plans it
    /// without hardware: an encoder that passed its test encode can still refuse one particular video, and the user
    /// asked for a converted file, not for the GPU. When the pictures were decoded on the chip too, the first retry
    /// drops only the decoder (<paramref name="plan"/> with <c>decodeOnGpu: false</c>): a card that encodes HEVC but
    /// can't decode the file, or a picture above its decoder's limit, keeps the fast encoder instead of falling all the
    /// way back to x264/x265. The failures are logged, not reported. Cancellation is never retried.
    /// </summary>
    internal static async Task RunWithFallbackAsync(IReadOnlyList<FfmpegPass> passes, HardwareEncoder? hardware,
        Func<HardwareEncoder?, bool, IReadOnlyList<FfmpegPass>> plan, Func<IReadOnlyList<FfmpegPass>, Task> run, string output, ILogger logger,
        CancellationToken cancellationToken)
    {
        if (hardware is null)
        {
            await run(passes);
            return;
        }
        try
        {
            await run(passes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Only the GPU decoder can be dropped on its own, and only if this plan used it.
            var gpuFrames = passes.Any(pass => pass.Arguments.Contains("-hwaccel"));
            if (gpuFrames)
            {
                logger.LogWarning("{File}: hardware encoder {Encoder} failed with the decoder on the graphics chip ({Reason}); encoding it again with the software decoder",
                    output, hardware.Name, ex.Message);
                TryDelete(output);
                try
                {
                    await run(plan(hardware, false));
                    return;
                }
                catch (Exception again) when (again is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning("{File}: hardware encoder {Encoder} failed again ({Reason}); encoding it again with the software encoder",
                        output, hardware.Name, again.Message);
                    TryDelete(output);
                }
            }
            else
            {
                logger.LogWarning("{File}: hardware encoder {Encoder} failed ({Reason}); encoding it again with the software encoder",
                    output, hardware.Name, ex.Message);
                TryDelete(output);
            }
            // An FFmpeg without x265 or an AV1 encoder says so here: the hardware encoder was its only way to write it.
            await run(plan(null, false));
        }
    }

    /// <summary>
    /// Runs the conversion with the subtitle tracks (<paramref name="run"/>(true)); when FFmpeg fails with them, once more
    /// without (#789). A video converted before subtitles were kept must not start failing over a track FFmpeg can't
    /// convert or mux. Returns true when the subtitles were left out. Cancellation and failures that are about the
    /// output, not the subtitles (<see cref="RetriesWithoutSubtitles"/>), are not retried.
    /// </summary>
    internal static async Task<bool> RunWithoutSubtitlesOnFailureAsync(bool mapsSubtitles, Func<bool, Task> run, string output, ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!mapsSubtitles)
        {
            await run(true);
            return false;
        }
        try
        {
            await run(true);
            return false;
        }
        catch (Exception ex) when (RetriesWithoutSubtitles(ex, cancellationToken))
        {
            logger.LogWarning("{File}: FFmpeg failed with the subtitle tracks ({Reason}); converting it again without them", output, ex.Message);
            TryDelete(output);
            await run(false);
            return true;
        }
    }

    /// <summary>
    /// True when a conversion that failed with subtitle tracks is worth running again without them: FFmpeg itself failed
    /// (not cancelled, not stalled), and not because the output can't be written (a full disk, no permission), which
    /// would fail the same way again.
    /// </summary>
    internal static bool RetriesWithoutSubtitles(Exception error, CancellationToken cancellationToken) =>
        error is InvalidOperationException && !cancellationToken.IsCancellationRequested
        && !OutputErrors.Any(reason => error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase));

    /// <summary>FFmpeg's words (its C library's error texts) for an output it can't write.</summary>
    private static readonly string[] OutputErrors = ["No space left on device", "Permission denied", "File too large", "Disk quota exceeded"];

    /// <summary>Runs every pass, then checks that FFmpeg wrote something.</summary>
    private static async Task RunPassesAsync(string ffmpeg, IReadOnlyList<FfmpegPass> passes, string output, TimeSpan? duration,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var done = 0.0;
        foreach (var pass in passes)
        {
            await RunPassAsync(ffmpeg, pass, duration, progress, done, cancellationToken);
            done += pass.Weight;
        }
        if (!File.Exists(output) || new FileInfo(output).Length == 0)
            throw new InvalidOperationException("FFmpeg did not write any output.");
    }

    /// <summary>Runs one pass and maps FFmpeg's position (seconds) onto this pass' share of the progress.</summary>
    internal static async Task RunPassAsync(string ffmpeg, FfmpegPass pass, TimeSpan? duration, IProgress<double>? progress, double done, CancellationToken cancellationToken)
    {
        var total = duration?.TotalSeconds ?? 0;
        Action<double>? onPosition = progress is null || total <= 0
            ? null
            : seconds => progress.Report(0.02 + 0.97 * (done + pass.Weight * Math.Clamp(seconds / total, 0, 1)));

        ProcessResult result;
        // Without a duration (raw streams) there is nothing to measure against: show an estimate instead.
        using (total <= 0 ? ProgressEstimate.Start(progress, TimeSpan.FromSeconds(20), 0.02 + 0.97 * done, 0.02 + 0.97 * (done + pass.Weight)) : null)
            result = await FfmpegRunner.RunAsync(ffmpeg, pass.Arguments, onPosition, cancellationToken);

        if (result.ExitCode != 0)
        {
            var reason = FfmpegRunner.Summarize(result.StandardError);
            throw new InvalidOperationException($"FFmpeg failed (exit code {result.ExitCode}){(reason.Length > 0 ? ": " + reason : ".")}");
        }
    }

    /// <summary>Both tools must come from the same installation.</summary>
    internal static (string Ffmpeg, string Ffprobe)? Locate()
    {
        var folder = EngineEnvironment.OwnCopyFolder("ffmpeg")
            ?? (EngineEnvironment.FindBundled("ffmpeg") is { } bundled ? EngineEnvironment.FolderWithPrograms("ffmpeg", bundled) : null)
            ?? EngineEnvironment.SystemCopyFolder("ffmpeg");
        return folder is null ? null : (Path.Combine(folder, EngineEnvironment.ProgramName("ffmpeg.exe")),
            Path.Combine(folder, EngineEnvironment.ProgramName("ffprobe.exe")));
    }

    /// <summary>"9.1" from <c>ffmpeg -version</c>; cached per executable so re-checking the engines stays cheap.</summary>
    /// <exception cref="InvalidOperationException">FFmpeg does not start, fails or does not answer within <paramref name="timeout"/>.</exception>
    internal static string VersionOf(string ffmpeg, TimeSpan? timeout = null) =>
        Versions.GetOrAdd($"{ffmpeg}|{File.GetLastWriteTimeUtc(ffmpeg).Ticks}", _ =>
        {
            ProcessResult result;
            try
            {
                result = FfmpegRunner.RunBriefly(ffmpeg, ["-hide_banner", "-version"], timeout ?? QueryTimeout);
            }
            catch (TimeoutException)
            {
                throw new InvalidOperationException("FFmpeg did not start in time.");
            }
            if (AppLocalRuntime.IsBlockedByWindows(result.ExitCode))
                throw AppLocalRuntime.Blocked(ffmpeg, $"0x{result.ExitCode:X8}");
            if (result.ExitCode != 0)
                throw new InvalidOperationException($"FFmpeg does not start (exit code {result.ExitCode}).");
            // "ffmpeg version 9.1-full_build-www.gyan.dev Copyright …" → "9.1"
            var firstLine = result.StandardOutput.Split('\n', 2)[0];
            var match = VersionPattern().Match(firstLine);
            return match.Success ? match.Groups[1].Value : firstLine.Trim();
        });

    [GeneratedRegex(@"version\s+n?(\d+(?:\.\d+)+|\S+)")]
    private static partial Regex VersionPattern();

    private static readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlySet<string>?>>> Encoders = new();

    /// <summary>
    /// The encoders of <paramref name="ffmpeg"/> (<c>ffmpeg -encoders</c>), cached per executable: a copy the user
    /// picked may lack x265 or SVT-AV1. Null (assume Filee's build) when the list can't be read.
    /// Queried once at a time and kept when read; asked again after a failure.
    /// </summary>
    internal static Task<IReadOnlySet<string>?> EncodersOfAsync(string ffmpeg, TimeSpan? timeout = null) =>
        QueryOnceAsync(Encoders, ffmpeg, "-encoders", timeout, ParseEncoders);

    private static readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlySet<string>?>>> Decoders = new();

    /// <summary>
    /// The decodable codec names of this ffmpeg, cached per executable. Null assumes every codec can be decoded
    /// when the table cannot be read.
    /// Queried once at a time and kept when read; asked again after a failure.
    /// </summary>
    internal static Task<IReadOnlySet<string>?> DecodableCodecsOfAsync(string ffmpeg, TimeSpan? timeout = null) =>
        QueryOnceAsync(Decoders, ffmpeg, "-codecs", timeout, ParseDecodableCodecs);

    private static readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlySet<string>?>>> Demuxers = new();

    /// <summary>
    /// The demuxer names of this ffmpeg (<c>ffmpeg -demuxers</c>), cached per executable. Null when the list can't be
    /// read. Queried once at a time and kept when read; asked again after a failure.
    /// </summary>
    internal static Task<IReadOnlySet<string>?> DemuxersOfAsync(string ffmpeg, TimeSpan? timeout = null) =>
        QueryOnceAsync(Demuxers, ffmpeg, "-demuxers", timeout, ParseDemuxers);

    /// <summary>Tracker modules (#1376): FFmpeg has no demuxer of its own for them, only the external libraries'.</summary>
    internal static readonly IReadOnlySet<string> TrackerModules = new HashSet<string>(["xm", "it", "s3m"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an FFmpeg with these demuxers reads tracker modules: libopenmpt (Filee's Windows and Linux downloads have
    /// it) or the older libmodplug. Homebrew's FFmpeg has neither. Assumed when the list couldn't be read (null).
    /// </summary>
    internal static bool ReadsTrackerModules(IReadOnlySet<string>? demuxers) =>
        demuxers is null || demuxers.Contains("libopenmpt") || demuxers.Contains("libmodplug");

    /// <summary>
    /// Refuses a tracker module, or a DVD disc image, with Filee's message when this FFmpeg has no demuxer for it, before
    /// FFmpeg reports "Invalid data found when processing input" or "Unknown input format".
    /// </summary>
    internal static async Task RequireDemuxerAsync(string ffmpeg, string? format)
    {
        if (format is not null && TrackerModules.Contains(format) && !ReadsTrackerModules(await DemuxersOfAsync(ffmpeg)))
            throw new ConversionRefusedException("error.tracker_needs_openmpt");
        // A DVD-Video disc image or folder is read by the dvdvideo demuxer (libdvdnav, libdvdread): Filee's Windows
        // (gyan.dev full) and Linux (BtbN GPL) downloads have it, Homebrew's FFmpeg does not.
        if (DvdVideoIso.IsFormat(format) && await DemuxersOfAsync(ffmpeg) is { } demuxers && !demuxers.Contains(DvdVideoIso.Demuxer))
            throw new ConversionRefusedException("error.dvd_needs_dvdvideo");
    }

    private static async Task<IReadOnlySet<string>?> QueryOnceAsync(
        ConcurrentDictionary<string, Lazy<Task<IReadOnlySet<string>?>>> cache, string ffmpeg, string option,
        TimeSpan? timeout, Func<string, IReadOnlySet<string>> parse)
    {
        var key = $"{ffmpeg}|{File.GetLastWriteTimeUtc(ffmpeg).Ticks}";
        var entry = cache.GetOrAdd(key, _ => new Lazy<Task<IReadOnlySet<string>?>>(() => Task.Run(Query)));
        try
        {
            var result = await entry.Value.ConfigureAwait(false);
            if (result is null)
                cache.TryRemove(KeyValuePair.Create(key, entry));
            return result;
        }
        catch
        {
            cache.TryRemove(KeyValuePair.Create(key, entry));
            throw;
        }

        IReadOnlySet<string>? Query()
        {
            try
            {
                var result = FfmpegRunner.RunBriefly(ffmpeg, ["-hide_banner", option], timeout ?? QueryTimeout);
                return result.ExitCode == 0 ? parse(result.StandardOutput) : null;
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
            {
                return null;
            }
        }
    }

    private static readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlySet<string>?>>> Filters = new();

    /// <summary>
    /// The filter names of this ffmpeg (<c>ffmpeg -filters</c>), cached per executable: a copy the user picked may lack
    /// zscale. Null when the list can't be read. Queried once at a time and kept when read; asked again after a
    /// failure.
    /// </summary>
    internal static Task<IReadOnlySet<string>?> FiltersOfAsync(string ffmpeg, TimeSpan? timeout = null) =>
        QueryOnceAsync(Filters, ffmpeg, "-filters", timeout, ParseFilters);

    /// <summary>
    /// True when <paramref name="ffmpeg"/> has the filter <paramref name="name"/> (<see cref="FiltersOfAsync"/>).
    /// Assumed when the list can't be read.
    /// </summary>
    internal static bool HasFilter(string ffmpeg, string name) =>
        FiltersOfAsync(ffmpeg).GetAwaiter().GetResult() is not { } filters || filters.Contains(name);

    /// <summary>The filter names in <c>ffmpeg -filters</c> output (" .S zscale  V->V  Apply resizing, …").</summary>
    internal static IReadOnlySet<string> ParseFilters(string list) =>
        list.Split('\n')
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 3 && parts[0].Length is 2 or 3 && parts[0].All(c => c is '.' or 'T' or 'S' or 'C')
                            && parts[2].Contains("->", StringComparison.Ordinal))
            .Select(parts => parts[1])
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The demuxer names in <c>ffmpeg -demuxers</c> output, each name of a shared line on its own.</summary>
    internal static IReadOnlySet<string> ParseDemuxers(string list) =>
        // " D   libopenmpt      Tracker formats (libopenmpt)", " D   mov,mp4,m4a,3gp,3g2,mj2 QuickTime / MOV",
        // " D d dshow           DirectShow capture"; the legend above them (" D.. = Demuxing supported") has no name.
        list.Split('\n')
            .Select(line => DemuxerLine().Match(line))
            .Where(match => match.Success)
            .SelectMany(match => match.Groups["names"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"^ D[E. ]?[d. ]? +(?<names>[a-z0-9_][\w,.-]*)")]
    private static partial Regex DemuxerLine();

    /// <summary>The encoder names in <c>ffmpeg -encoders</c> output.</summary>
    internal static IReadOnlySet<string> ParseEncoders(string list) =>
        // " V....D libx265              libx265 H.265 / HEVC (codec hevc)"
        list.Split('\n')
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2 && parts[0].Length == 6 && parts[0][0] is 'V' or 'A' or 'S')
            .Select(parts => parts[1])
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The decodable codec names in <c>ffmpeg -codecs</c> output.</summary>
    internal static IReadOnlySet<string> ParseDecodableCodecs(string list) =>
        // " DEA.L. aac  AAC (Advanced Audio Coding) (decoders: aac aac_fixed)"
        // " ..A.L. apple_apac  Apple Positional Audio Codec"
        list.Split('\n')
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2 && parts[0].Length == 6 && parts[0][0] == 'D'
                && parts[0][2] is 'V' or 'A' or 'S' or 'D' or 'T')
            .Select(parts => parts[1])
            .ToHashSet(StringComparer.Ordinal);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
