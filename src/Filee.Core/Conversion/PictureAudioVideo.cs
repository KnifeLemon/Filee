// Plans "Picture + audio to video" (#2562): accepts exactly one picture and one audio file, in either order, and
// refuses any other selection with a clear error key.

using Filee.Core.Formats;

namespace Filee.Core.Conversion;

/// <summary>A validated picture + audio pair, with each file's index and detected format.</summary>
/// <param name="PictureIndex">Zero-based index of the picture in the caller's input list.</param>
/// <param name="AudioIndex">Zero-based index of the audio file in the caller's input list.</param>
/// <param name="PictureFormat">Detected format of the picture.</param>
/// <param name="AudioFormat">Detected format of the audio file.</param>
public sealed record PictureAudioPair(int PictureIndex, int AudioIndex, FileFormat PictureFormat, FileFormat AudioFormat);

/// <summary>Pure selection planning for "Picture + audio to video" (#2562).</summary>
public static class PictureAudioVideo
{
    /// <summary>Refusal key when the dropped files are not exactly one picture and one audio file.</summary>
    public const string PairErrorKey = "error.picture_audio_pair";

    /// <summary>True when <paramref name="format"/> is a still picture or vector image.</summary>
    public static bool IsPicture(FileFormat? format) => format?.Category is FormatCategory.Image or FormatCategory.Vector;

    /// <summary>True when <paramref name="format"/> is a waveform / audio-stream format FFmpeg reads.</summary>
    public static bool IsAudio(FileFormat? format) => format?.IsSound == true;

    /// <summary>
    /// Validates that <paramref name="paths"/> contains exactly one picture and one audio file, in either order.
    /// Returns <c>null</c> for any other selection (wrong count, folder, unknown format, video, two pictures, two audio files).
    /// </summary>
    public static PictureAudioPair? Plan(IReadOnlyList<string> paths, IReadOnlySet<string>? folders = null)
    {
        if (paths.Count != 2)
            return null;

        var pictureIndex = -1;
        var audioIndex = -1;
        FileFormat? pictureFormat = null;
        FileFormat? audioFormat = null;

        for (var i = 0; i < 2; i++)
        {
            var path = paths[i];
            if (string.IsNullOrWhiteSpace(path) || folders?.Contains(path) == true)
                return null;
            var format = FormatRegistry.Detect(path);
            if (IsPicture(format) && pictureIndex < 0)
            {
                pictureIndex = i;
                pictureFormat = format;
            }
            else if (IsAudio(format) && audioIndex < 0)
            {
                audioIndex = i;
                audioFormat = format;
            }
            else
            {
                return null;
            }
        }

        return pictureIndex >= 0 && audioIndex >= 0
            ? new PictureAudioPair(pictureIndex, audioIndex, pictureFormat!, audioFormat!)
            : null;
    }
}
