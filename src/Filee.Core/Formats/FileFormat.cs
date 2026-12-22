// Describes a file format Filee understands (e.g. "png", "hwpx") and groups formats into categories.

namespace Filee.Core.Formats;

/// <summary>Broad family a format belongs to. Toolbar profiles and the UI group formats by this.</summary>
public enum FormatCategory
{
    Image,
    Pdf,
    Document,
    Spreadsheet,
    Presentation,
    Hwp,
    Text,
    Video,
    Audio,
    Ebook,
    Archive,
    Vector,
    Cad,
    Font,
    Subtitle,
    Data,
    Model3D,
    Geo,
}

/// <summary>
/// A file format known to Filee.
/// </summary>
/// <param name="Id">Stable lower-case identifier used in presets and converter edges (e.g. <c>"jpg"</c>).</param>
/// <param name="DisplayName">Short label shown in the UI (e.g. <c>"JPG"</c>).</param>
/// <param name="Category">Format family.</param>
/// <param name="Extensions">
/// File extensions without the dot; the first one is used for output files. Compound extensions such as
/// <c>"tar.gz"</c> are allowed.
/// </param>
/// <param name="Writable">False for formats Filee only reads (camera RAW, Apple Pages, ...): not offered as a target.</param>
/// <param name="Readable">
/// False for output-only formats that share their file extension with a readable format (for example Final Cut Pro 7
/// XML, which writes <c>.xml</c> while incoming <c>.xml</c> files remain generic XML).
/// </param>
/// <param name="Sound">
/// False for symbolic music notation in <see cref="FormatCategory.Audio"/> (such as MIDI and MusicXML) that is not a
/// waveform or audio stream; ignored for other categories (use <see cref="IsSound"/>).
/// </param>
public sealed record FileFormat(string Id, string DisplayName, FormatCategory Category, IReadOnlyList<string> Extensions, bool Writable = true, bool Readable = true, bool Sound = true)
{
    /// <summary>Extension (without dot) used when writing a file of this format.</summary>
    public string PrimaryExtension => Extensions[0];

    /// <summary>
    /// True for waveform / audio-stream formats (<see cref="FormatCategory.Audio"/> with <see cref="Sound"/> true)
    /// handled by FFmpeg, Whisper and audio media tools; false for symbolic music notation such as MIDI and MusicXML.
    /// </summary>
    public bool IsSound => Category == FormatCategory.Audio && Sound;
}
