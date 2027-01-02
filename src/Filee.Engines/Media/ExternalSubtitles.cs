// Reads and validates external subtitle files for "Add subtitles to video" (#2563): every text format Filee reads is
// decoded with the subtitle engine (so CP949/EUC-KR, GBK, UTF-16 and BOM files become clean UTF-8), validated to hold at
// least one cue, and written into the job's scratch folder as a file FFmpeg can mux or burn in. ASS/SSA keep their
// original text and styles; all other text formats become UTF-8 SRT.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Subtitles;

namespace Filee.Engines.Media;

/// <summary>A validated subtitle ready for FFmpeg, with its track metadata.</summary>
/// <param name="SourcePath">The user's original subtitle file.</param>
/// <param name="Path">Normalised UTF-8 file in the job's scratch folder.</param>
/// <param name="Format">Normalised format: <c>srt</c>, <c>ass</c> or <c>ssa</c>.</param>
/// <param name="Language">ISO 639-2 language tag for the track, or null when unknown.</param>
/// <param name="Title">Track title for players, or null.</param>
internal sealed record PreparedSubtitle(string SourcePath, string Path, string Format, string? Language, string? Title)
{
    /// <summary>File name relative to the scratch working directory (used by the burn-in filter).</summary>
    public string RelativeName => System.IO.Path.GetFileName(Path);
}

/// <summary>Turns external subtitle files into validated scratch files and metadata.</summary>
internal static class ExternalSubtitles
{
    /// <summary>Largest subtitle file accepted: a feature-length styled ASS is a few megabytes at most.</summary>
    internal const long MaxBytes = 64L * 1024 * 1024;

    /// <summary>
    /// Validates and normalises <paramref name="paths"/> into <paramref name="scratch"/>. Throws
    /// <see cref="ConversionRefusedException"/> with <c>error.unsupported_subtitle</c> for picture subtitles (SUP, IDX)
    /// and <c>error.invalid_subtitle</c> for unreadable, empty, malformed or oversized files.
    /// </summary>
    public static List<PreparedSubtitle> Prepare(IReadOnlyList<string> paths, string videoPath, string scratch,
        CancellationToken cancellationToken)
    {
        var prepared = new List<PreparedSubtitle>(paths.Count);
        for (var i = 0; i < paths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            prepared.Add(PrepareOne(paths[i], videoPath, scratch, i, paths.Count));
        }
        return prepared;
    }

    private static PreparedSubtitle PrepareOne(string path, string videoPath, string scratch, int index, int count)
    {
        var name = System.IO.Path.GetFileName(path);
        var format = FormatRegistry.Detect(path)?.Id;
        if (format is null || !Filee.Core.Conversion.VideoSubtitles.TextFormats.Contains(format, StringComparer.OrdinalIgnoreCase))
            throw new ConversionRefusedException("error.unsupported_subtitle", name);

        var info = new FileInfo(path);
        if (!info.Exists)
            throw new ConversionRefusedException("error.invalid_subtitle", name);
        if (info.Length > MaxBytes)
            throw new ConversionRefusedException("error.invalid_subtitle", $"{name}: larger than {MaxBytes / (1024 * 1024)} MB");

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConversionRefusedException("error.invalid_subtitle", $"{name}: {ex.Message}");
        }

        SubtitleDocument document;
        try
        {
            document = SubtitleReader.Read(format, bytes);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException or DecoderFallbackException)
        {
            throw new ConversionRefusedException("error.invalid_subtitle", $"{name}: {ex.Message}");
        }

        var ass = format is "ass" or "ssa";
        byte[] output;
        if (ass)
        {
            // Keep the original ASS/SSA text and styles, only decoded to clean UTF-8 without a BOM.
            var text = SubtitleEncoding.Decode(bytes).TrimStart('\uFEFF');
            output = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        }
        else
        {
            output = SubtitleWriter.Write(document, "srt");
            if (output.Length >= 3 && output[0] == 0xEF && output[1] == 0xBB && output[2] == 0xBF)
                output = output[3..];
        }

        Directory.CreateDirectory(scratch);
        var normalizedFormat = ass ? format : "srt";
        var target = System.IO.Path.Combine(scratch, $"sub-{index}.{normalizedFormat}");
        File.WriteAllBytes(target, output);

        var metadata = SubtitleLanguage.Resolve(path, videoPath, document.Language,
            count == 1 ? "Subtitles" : $"Subtitles {index + 1}");
        return new PreparedSubtitle(path, target, normalizedFormat, metadata.Language, metadata.Title);
    }
}
