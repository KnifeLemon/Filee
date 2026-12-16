// A video's picture subtitles (Blu-ray PGS, DVD subpictures: an MKV, TS, M2TS or VOB rip) read with OCR into a text
// subtitle file, when the video has no text track for FFmpeg's video → SRT / ASS / WebVTT step to take out. FFmpeg copies
// the one track out as it is (PGS into a .sup, a DVD track into an MPEG program stream), then Filee's own readers
// (PgsReader, DvdSubtitleReader) and SubtitleOcr read it as a .sup or a DVD's subtitles are read. DVB subtitles have no
// reader and stay refused.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Media;
using Filee.Engines.Subtitles;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Ocr;

/// <summary>Reads a picture subtitle track of a video with OCR (Tesseract, or Apple Vision on a Mac).</summary>
internal static class VideoSubtitleOcr
{
    /// <summary>FFmpeg's name for Blu-ray subtitles.</summary>
    internal const string PgsCodec = "hdmv_pgs_subtitle";

    /// <summary>The picture subtitle codecs Filee reads: Blu-ray PGS and DVD subpictures.</summary>
    internal static readonly IReadOnlySet<string> Codecs = new HashSet<string>([PgsCodec, DvdSubtitles.Codec]);

    /// <summary>
    /// The picture track to read: the first in one of <paramref name="ocrLanguages"/> (Tesseract codes, the preset's),
    /// else the first Filee can read; null when the video has none.
    /// </summary>
    internal static SubtitleStreamInfo? TrackFor(MediaInfo info, IEnumerable<string> ocrLanguages)
    {
        var readable = info.Subtitles.Where(s => s.Codec is { } codec && Codecs.Contains(codec)).ToList();
        var wanted = ocrLanguages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return readable.FirstOrDefault(s => DvdSubtitles.OcrLanguageOf(s.Language) is { } code && wanted.Contains(code))
            ?? readable.FirstOrDefault();
    }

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
    /// <paramref name="input"/>, read in the track's language when <paramref name="recognizerFor"/> knows it. Copying the
    /// track reads the whole video: the first fifth of the progress; reading the pictures the rest. Refused when no
    /// picture held any text.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> ConvertAsync(string ffmpeg, string ffprobe, ConversionStep step, string input,
        SubtitleStreamInfo track, TimeSpan length, Func<string?, CancellationToken, Task<Recognizer>> recognizerFor,
        IProgress<double>? progress, CancellationToken cancellationToken, ILogger? logger = null)
    {
        const double copied = 0.2;
        var scratch = Path.Combine(step.WorkDirectory, "picsub-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        var copyProgress = progress is null ? null : new Progress<double>(value => progress.Report(copied * Math.Clamp(value, 0, 1)));
        IEnumerable<PgsCaption> captions;
        if (track.Codec == DvdSubtitles.Codec)
        {
            // A DVD track needs its palette, which the video carries with it (the .idx header in an MKV).
            var (tracks, _) = await DvdSubtitles.ProbeAsync(ffprobe, input, cancellationToken);
            var dvd = tracks.FirstOrDefault(t => t.Index == track.Index) ?? new DvdSubtitles.Track(track.Index, track.Language, []);
            var file = (await DvdSubtitles.ExtractAsync(ffmpeg, input, [dvd], scratch, length, copyProgress, cancellationToken))[0];
            captions = DvdSubtitleReader.Read(await File.ReadAllBytesAsync(file, cancellationToken), dvd.Palette, cancellationToken);
        }
        else
        {
            var sup = Path.Combine(scratch, $"track-{track.Index}.sup");
            await CopyPgsAsync(ffmpeg, input, track.Index, sup, length, copyProgress, cancellationToken);
            captions = PgsReader.Read(new MemoryStream(await File.ReadAllBytesAsync(sup, cancellationToken)), cancellationToken);
        }
        var recognize = await recognizerFor(track.Language, cancellationToken);
        var progressAfter = progress is null ? null : new Progress<double>(value => progress.Report(copied + (1 - copied) * Math.Clamp(value, 0, 1)));
        var written = await SubtitleOcr.ConvertCaptionsAsync(step, captions, null, null, recognize, progressAfter, cancellationToken, logger)
            ?? throw new ConversionRefusedException("error.picture_subtitles_no_text");
        progress?.Report(1);
        return written;
    }

    /// <summary>FFmpeg's arguments that copy PGS track <paramref name="index"/> of <paramref name="input"/> into a .sup file.</summary>
    internal static List<string> PgsArguments(string input, int index, string output) =>
        [.. MediaEncoding.Common, "-progress", "pipe:1", "-i", input, "-map", $"0:{index}", "-c", "copy", "-f", "sup", output];

    private static async Task CopyPgsAsync(string ffmpeg, string input, int index, string output, TimeSpan length, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var result = await FfmpegRunner.RunAsync(ffmpeg, PgsArguments(input, index, output),
            seconds => progress?.Report(length > TimeSpan.Zero ? Math.Clamp(seconds / length.TotalSeconds, 0, 1) : 0),
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var reason = FfmpegRunner.Summarize(result.StandardError);
            throw new InvalidOperationException($"FFmpeg couldn't copy the Blu-ray subtitles{(reason.Length > 0 ? ": " + reason : ".")}");
        }
        progress?.Report(1);
    }
}
