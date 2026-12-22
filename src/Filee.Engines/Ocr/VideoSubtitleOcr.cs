// A video's picture subtitles (Blu-ray PGS, DVD subpictures: an MKV, TS, M2TS or VOB rip, a DVD title) read with OCR
// into text. Two uses:
// - video → SRT / ASS / WebVTT, when the video has no text track for FFmpeg to take out (ConvertAsync);
// - video → MP4, MOV, WebM, which can't hold pictures: the tracks are read into SRT files after the video is encoded
//   and added to it as text tracks, timed text or WebVTT, with their languages (AddAsTextAsync). MKV keeps the
//   pictures as they are, which is faster.
// FFmpeg copies the tracks out as they are in one read of the video (PGS into a .sup, a DVD track into an MPEG program
// stream), then Filee's own readers (PgsReader, DvdSubtitleReader) and SubtitleOcr read them as a .sup or a DVD's
// subtitles are read. DVB subtitles have no reader and are left out.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Media;
using Filee.Engines.Subtitles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Engines.Ocr;

/// <summary>Reads the picture subtitle tracks of a video with OCR (Tesseract, or Apple Vision on a Mac).</summary>
internal static class VideoSubtitleOcr
{
    /// <summary>FFmpeg's name for Blu-ray subtitles.</summary>
    internal const string PgsCodec = "hdmv_pgs_subtitle";

    /// <summary>The picture subtitle codecs Filee reads: Blu-ray PGS and DVD subpictures.</summary>
    internal static readonly IReadOnlySet<string> Codecs = new HashSet<string>([PgsCodec, DvdSubtitles.Codec]);

    /// <summary>Copying the tracks reads the whole video: this share of the progress; reading the pictures the rest.</summary>
    private const double Copied = 0.2;

    /// <summary>
    /// The picture track to read into one subtitle file: the first in one of <paramref name="ocrLanguages"/> (Tesseract
    /// codes, the preset's), else the first Filee can read; null when the video has none.
    /// </summary>
    internal static SubtitleStreamInfo? TrackFor(MediaInfo info, IEnumerable<string> ocrLanguages) =>
        TracksToRead(info, all: false, ocrLanguages).FirstOrDefault();

    /// <summary>
    /// The picture tracks read as text for a video: every one Filee reads with <paramref name="all"/> (those ticked in
    /// "Choose the DVD title", which are all <paramref name="info"/> still has), else those in one of
    /// <paramref name="ocrLanguages"/>, or else the first. A film with twenty languages isn't read twenty times.
    /// With <paramref name="into"/> (MP4, MOV, WebM), a track whose language the video keeps a text track of there is
    /// left out: a rip often has both an English SRT and an English PGS, and the OCR of the second takes minutes for a
    /// worse copy. Nothing is read when the text tracks already give an OCR language.
    /// </summary>
    internal static IReadOnlyList<SubtitleStreamInfo> TracksToRead(MediaInfo info, bool all, IEnumerable<string> ocrLanguages, string? into = null)
    {
        HashSet<string> asText = into is null ? [] : TextLanguages(info, into);
        var readable = info.Subtitles.Where(s => s.Codec is { } codec && Codecs.Contains(codec)
            && (LanguageKey(s.Language) is not { } key || !asText.Contains(key))).ToList();
        if (all || readable.Count == 0)
            return readable;
        var wanted = ocrLanguages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inLanguage = readable.Where(s => DvdSubtitles.OcrLanguageOf(s.Language) is { } code && wanted.Contains(code)).ToList();
        if (inLanguage.Count > 0)
            return inLanguage;
        // The OCR language is there as text already: the other languages aren't read in its place.
        return wanted.Overlaps(asText) ? [] : [readable[0]];
    }

    /// <summary>The languages of the text subtitle tracks <paramref name="info"/> keeps in <paramref name="target"/>.</summary>
    private static HashSet<string> TextLanguages(MediaInfo info, string target)
    {
        var kept = MediaEncoding.SubtitleTracks(target, info).Select(t => t.Index).ToHashSet();
        return info.Subtitles.Where(s => kept.Contains(s.Index) && (s.Codec is null || !Codecs.Contains(s.Codec)))
            .Select(s => LanguageKey(s.Language)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A track's language to compare by: the Tesseract code (<c>fre</c>, <c>fra</c> and <c>fr</c> are all <c>fra</c>),
    /// else the tag as it is; null when the video doesn't say (<c>und</c>).
    /// </summary>
    private static string? LanguageKey(string? language) =>
        string.IsNullOrWhiteSpace(language) || language.Trim().ToLowerInvariant() is "und" or "unk" or "mul" or "zxx" or "mis"
            ? null
            : DvdSubtitles.OcrLanguageOf(language) ?? language.Trim().ToLowerInvariant();

    /// <summary>
    /// The recognizer for picture subtitles on this computer, for a track's language: Apple Vision on a Mac when it reads
    /// the preset's OCR languages, else Tesseract when it is installed; null when neither is there.
    /// </summary>
    internal static Func<string?, CancellationToken, Task<Recognizer>>? RecognizersFor(Preset preset)
    {
        var languages = OcrLanguages.Parse(preset.Pdf.OcrLanguage);
        return VisionConverter.TrackRecognizers(languages)
            ?? (TesseractConverter.Locate() is { } tesseract ? TesseractConverter.TrackRecognizers(tesseract, languages) : null);
    }

    /// <summary>
    /// Writes <see cref="ConversionStep.To"/> (SRT, ASS, WebVTT) from picture track <paramref name="track"/> of
    /// <paramref name="input"/>, read in the track's language when <paramref name="recognizerFor"/> knows it. Refused
    /// when no picture held any text.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> ConvertAsync(string ffmpeg, string ffprobe, ConversionStep step, string input,
        SubtitleStreamInfo track, TimeSpan length, Func<string?, CancellationToken, Task<Recognizer>> recognizerFor,
        IProgress<double>? progress, CancellationToken cancellationToken, ILogger? logger = null)
    {
        var scratch = Path.Combine(step.WorkDirectory, "picsub-" + Guid.NewGuid().ToString("N")[..8]);
        var captions = (await ExtractAsync(ffmpeg, ffprobe, input, [track], scratch, length, Part(progress, 0, Copied), cancellationToken))[0];
        var recognize = await recognizerFor(track.Language, cancellationToken);
        var written = await SubtitleOcr.ConvertCaptionsAsync(step, captions, null, null, recognize, Part(progress, Copied, 1),
                cancellationToken, logger)
            ?? throw new ConversionRefusedException("error.picture_subtitles_no_text");
        progress?.Report(1);
        return written;
    }

    /// <summary>
    /// Reads <paramref name="tracks"/> of <paramref name="input"/> with OCR and adds them to <paramref name="video"/> (an
    /// MP4, MOV or WebM just encoded from it, holding <paramref name="textTracks"/> subtitle tracks already) as text tracks
    /// with their languages. False, the video left as it is, when none held text or when the video with them would be
    /// over <paramref name="limit"/> bytes (the preset's size limit, 0 for none); a failure throws, the video untouched.
    /// </summary>
    internal static async Task<bool> AddAsTextAsync(string ffmpeg, string ffprobe, ConversionStep step, string input, string video,
        int textTracks, IReadOnlyList<SubtitleStreamInfo> tracks, TimeSpan length, Func<string?, CancellationToken, Task<Recognizer>> recognizerFor,
        IProgress<double>? progress, CancellationToken cancellationToken, ILogger? logger = null, long limit = 0)
    {
        var scratch = Path.Combine(step.WorkDirectory, "picsub-" + Guid.NewGuid().ToString("N")[..8]);
        var captions = await ExtractAsync(ffmpeg, ffprobe, input, tracks, scratch, length, Part(progress, 0, Copied), cancellationToken);
        var read = new List<(string Path, string? Language)>();
        var share = (0.95 - Copied) / tracks.Count;
        for (var i = 0; i < tracks.Count; i++)
        {
            var srt = Path.Combine(scratch, $"track-{tracks[i].Index}.srt");
            var recognize = await recognizerFor(tracks[i].Language, cancellationToken);
            var written = await SubtitleOcr.ConvertCaptionsAsync(step with { To = "srt", Output = new FixedOutput(srt) }, captions[i], null, null,
                recognize, Part(progress, Copied + i * share, Copied + (i + 1) * share), cancellationToken, logger);
            if (written is { Count: > 0 })
                read.Add((srt, tracks[i].Language));
            else
                (logger ?? NullLogger.Instance).LogInformation("Subtitle track {Track} of {File} holds no text; left out",
                    tracks[i].Index, Path.GetFileName(step.InputPath));
        }
        if (read.Count == 0)
            return false;

        var joined = Path.Combine(scratch, "joined" + Path.GetExtension(video));
        var result = await FfmpegRunner.RunAsync(ffmpeg, AddArguments(video, read, textTracks, step.To, joined), null, cancellationToken)
            .ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var reason = FfmpegRunner.Summarize(result.StandardError);
            throw new InvalidOperationException($"FFmpeg couldn't add the subtitles read as text{(reason.Length > 0 ? ": " + reason : ".")}");
        }
        if (!Fits(joined, limit))
        {
            (logger ?? NullLogger.Instance).LogInformation("{File} with its subtitles read as text would be over the size limit; kept without them",
                Path.GetFileName(step.InputPath));
            File.Delete(joined);
            return false;
        }
        File.Move(joined, video, overwrite: true);
        progress?.Report(1);
        return true;
    }

    /// <summary>
    /// FFmpeg turns a language into QuickTime's own number for a MOV, and knows one spelling of each. A track with the
    /// other one (French is "fre" on a Blu-ray) would lose its language.
    /// </summary>
    private static readonly Dictionary<string, string> MovLanguages = new()
    {
        ["fre"] = "fra",
        ["deu"] = "ger",
        ["swe"] = "sve",
        ["rum"] = "ron",
        ["cze"] = "ces",
        ["slo"] = "slk",
        ["nld"] = "dut",
        ["ell"] = "gre",
        ["zho"] = "chi",
        ["isl"] = "ice",
        ["sqi"] = "alb",
        ["fas"] = "per",
    };

    /// <summary>
    /// FFmpeg's arguments that copy <paramref name="video"/> with <paramref name="subtitles"/> (SRT files) added after its
    /// <paramref name="textTracks"/> subtitle tracks, in the text format <paramref name="target"/> holds (timed text in
    /// MP4 and MOV, WebVTT in WebM), each with its language.
    /// </summary>
    internal static List<string> AddArguments(string video, IReadOnlyList<(string Path, string? Language)> subtitles, int textTracks,
        string target, string output)
    {
        var encoder = MediaEncoding.TextSubtitleEncoder(target) ?? throw new NotSupportedException($"'{target}' doesn't take text subtitles.");
        List<string> arguments = [.. MediaEncoding.Common, "-i", video];
        foreach (var (path, _) in subtitles)
            arguments.AddRange(["-i", path]);
        // Without the data tracks: FFmpeg writes the chapters and the timecode again itself, and refuses to copy its own
        // chapter track into a MOV or its timecode track into an MP4.
        arguments.AddRange(["-map", "0", "-map", "-0:d"]);
        for (var i = 0; i < subtitles.Count; i++)
            arguments.AddRange(["-map", $"{i + 1}:0"]);
        arguments.AddRange(["-c", "copy"]);
        for (var i = 0; i < subtitles.Count; i++)
        {
            var track = textTracks + i;
            arguments.AddRange([$"-c:s:{track}", encoder]);
            // As the video gives it (fre, eng): FFmpeg writes it in each container's own way.
            if (subtitles[i].Language is { Length: > 0 } language && language is not ("und" or "unk"))
                arguments.AddRange([$"-metadata:s:s:{track}", $"language={(target == "mov" ? MovLanguages.GetValueOrDefault(language, language) : language)}"]);
        }
        return [.. arguments, .. MediaEncoding.ContainerArguments(target), "-f", MediaEncoding.VideoTargets[target].Muxer, output];
    }

    /// <summary>
    /// FFmpeg's arguments that copy <paramref name="tracks"/> of <paramref name="input"/> into <paramref name="outputs"/>
    /// in one read: a Blu-ray track into a .sup, a DVD track into an MPEG program stream with the video's times.
    /// </summary>
    internal static List<string> ExtractArguments(string input, IReadOnlyList<SubtitleStreamInfo> tracks, IReadOnlyList<string> outputs)
    {
        List<string> arguments = [.. MediaEncoding.Common, "-progress", "pipe:1", "-i", input];
        for (var i = 0; i < tracks.Count; i++)
        {
            arguments.AddRange(["-map", $"0:{tracks[i].Index}", "-c", "copy"]);
            arguments.AddRange(tracks[i].Codec == DvdSubtitles.Codec ? ["-f", "vob", "-muxpreload", "0", "-muxdelay", "0"] : ["-f", "sup"]);
            arguments.Add(outputs[i]);
        }
        return arguments;
    }

    /// <summary>The captions of each of <paramref name="tracks"/>, in the same order, copied out in one read of the video.</summary>
    private static async Task<IReadOnlyList<IEnumerable<PgsCaption>>> ExtractAsync(string ffmpeg, string ffprobe, string input,
        IReadOnlyList<SubtitleStreamInfo> tracks, string folder, TimeSpan length, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        // A DVD track needs its palette, which the video carries with it (the .idx header in an MKV, the title's on a DVD).
        var palettes = tracks.Any(t => t.Codec == DvdSubtitles.Codec)
            ? (await DvdSubtitles.ProbeAsync(ffprobe, input, cancellationToken)).Tracks.ToDictionary(t => t.Index, t => t.Palette)
            : [];
        var outputs = tracks.Select(t => Path.Combine(folder, $"track-{t.Index}" + (t.Codec == DvdSubtitles.Codec ? ".vob" : ".sup"))).ToList();
        var result = await FfmpegRunner.RunAsync(ffmpeg, ExtractArguments(input, tracks, outputs),
            seconds => progress?.Report(length > TimeSpan.Zero ? Math.Clamp(seconds / length.TotalSeconds, 0, 1) : 0),
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var reason = FfmpegRunner.Summarize(result.StandardError);
            throw new InvalidOperationException($"FFmpeg couldn't copy the picture subtitles{(reason.Length > 0 ? ": " + reason : ".")}");
        }
        progress?.Report(1);
        var captions = new List<IEnumerable<PgsCaption>>(tracks.Count);
        for (var i = 0; i < tracks.Count; i++)
        {
            var data = await File.ReadAllBytesAsync(outputs[i], cancellationToken);
            captions.Add(tracks[i].Codec == DvdSubtitles.Codec
                ? DvdSubtitleReader.Read(data, palettes.GetValueOrDefault(tracks[i].Index) ?? [], cancellationToken)
                : PgsReader.Read(new MemoryStream(data), cancellationToken));
        }
        return captions;
    }

    /// <summary>True when <paramref name="file"/> is at most <paramref name="limit"/> bytes, or there is no limit (0).</summary>
    internal static bool Fits(string file, long limit) => limit <= 0 || new FileInfo(file).Length <= limit;

    /// <summary><paramref name="progress"/> for a part of the work, from <paramref name="from"/> to <paramref name="to"/>.</summary>
    internal static IProgress<double>? Part(IProgress<double>? progress, double from, double to) =>
        progress is null ? null : new PartProgress(progress, from, to);

    private sealed class PartProgress(IProgress<double> inner, double from, double to) : IProgress<double>
    {
        public void Report(double value) => inner.Report(from + (to - from) * Math.Clamp(value, 0, 1));
    }

    /// <summary>Gives the one path it was made with.</summary>
    private sealed class FixedOutput(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }
}
