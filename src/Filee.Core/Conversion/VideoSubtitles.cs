// Plans "Add subtitles to video" (#2563): accepts exactly one video and one or more text subtitle files in any drop
// order, and refuses every other selection with a clear error key.

using Filee.Core.Formats;

namespace Filee.Core.Conversion;

/// <summary>One subtitle file of a video + subtitles selection.</summary>
/// <param name="Index">Zero-based index of the subtitle in the caller's input list.</param>
/// <param name="Format">Detected subtitle format.</param>
public sealed record SubtitleSelection(int Index, FileFormat Format);

/// <summary>A validated video and its external subtitles.</summary>
/// <param name="VideoIndex">Zero-based index of the video in the caller's input list.</param>
/// <param name="VideoFormat">Detected video format.</param>
/// <param name="Subtitles">Subtitle files in the order they were given.</param>
public sealed record VideoSubtitlePair(int VideoIndex, FileFormat VideoFormat, IReadOnlyList<SubtitleSelection> Subtitles);

/// <summary>Pure selection planning for "Add subtitles to video" (#2563).</summary>
public static class VideoSubtitles
{
    /// <summary>Refusal key when the dropped files are not one video plus one or more subtitle files.</summary>
    public const string PairErrorKey = "error.video_subtitles_pair";

    /// <summary>
    /// Subtitle formats Filee's built-in subtitle reader can turn into text tracks: SRT, ASS/SSA, WebVTT, SAMI, LRC,
    /// KRC, TTML, MicroDVD, SCC and YouTube SBV. Picture subtitles (SUP, IDX) need OCR first.
    /// </summary>
    public static readonly IReadOnlyList<string> TextFormats =
        ["srt", "ass", "ssa", "vtt", "smi", "lrc", "krc", "ttml", "sub", "scc", "sbv"];

    /// <summary>True when <paramref name="format"/> is a video format.</summary>
    public static bool IsVideo(FileFormat? format) => format?.Category == FormatCategory.Video;

    /// <summary>True when <paramref name="format"/> is any subtitle format Filee recognizes.</summary>
    public static bool IsSubtitle(FileFormat? format) => format?.Category == FormatCategory.Subtitle;

    /// <summary>True when <paramref name="format"/> is a text subtitle format the built-in reader understands.</summary>
    public static bool IsTextSubtitle(FileFormat? format) =>
        format is { Category: FormatCategory.Subtitle } && TextFormats.Contains(format.Id, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Validates that <paramref name="paths"/> has exactly one video and at least one subtitle, with every file one of
    /// those two kinds (in any order). Returns <c>null</c> for any other selection (wrong count, folder, unknown format,
    /// two videos, a non-subtitle extra file).
    /// </summary>
    public static VideoSubtitlePair? Plan(IReadOnlyList<string> paths, IReadOnlySet<string>? folders = null)
    {
        if (paths.Count < 2)
            return null;

        var videoIndex = -1;
        FileFormat? videoFormat = null;
        var subtitles = new List<SubtitleSelection>();
        for (var i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            if (string.IsNullOrWhiteSpace(path) || folders?.Contains(path) == true)
                return null;
            var format = FormatRegistry.Detect(path);
            if (IsVideo(format) && videoIndex < 0)
            {
                videoIndex = i;
                videoFormat = format;
            }
            else if (IsSubtitle(format))
            {
                subtitles.Add(new SubtitleSelection(i, format!));
            }
            else
            {
                return null;
            }
        }

        return videoIndex >= 0 && subtitles.Count > 0
            ? new VideoSubtitlePair(videoIndex, videoFormat!, subtitles)
            : null;
    }
}
