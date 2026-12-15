// "Clean" (a tool, like Pixelate / blur): before a picture is shared, personal and secret information on it is covered,
// its metadata removed and, if asked, the picture shrunk to a size. The window finds the information with text
// recognition and the detectors (auto) or lets the user draw (manual), shows every box to turn on or off, and then the
// tool becomes an ordinary conversion into the picture's own format, so the job queue, the toast, cancelling and the
// output rules work as for any other file. The boxes are ImageOptions.HiddenAreas, covered by AreaHider as Pixelate /
// blur's are; the shrink (ImageOptions.TargetSizeBytes) runs last, on the cleaned picture. A PDF only has its metadata
// removed here: redacting PDFs is #2091's, with its own review window.

using System.Text.Json.Serialization;
using Filee.Core.Conversion;
using Filee.Core.Redaction;

namespace Filee.Core.Presets;

/// <summary>How the Clean window opens.</summary>
public enum CleanMode
{
    /// <summary>Text is read and every hit boxed, ready to review.</summary>
    Auto,

    /// <summary>No boxes: the user draws them (auto suggestions a click away).</summary>
    Manual,
}

/// <summary>What "Clean" remembers between uses (<see cref="Preset.Clean"/>).</summary>
public sealed class CleanOptions
{
    [JsonConverter(typeof(LenientEnumJsonConverter<CleanMode>))]
    public CleanMode Mode { get; set; } = CleanMode.Auto;

    /// <summary>How the boxes are covered: a solid box by default, the only style nothing can be read back from.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<HideStyle>))]
    public HideStyle Style { get; set; } = HideStyle.Box;

    /// <summary>Ids of the detectors turned off (<see cref="IPiiDetector.Id"/>).</summary>
    public List<string> DisabledDetectors { get; set; } = [];

    /// <summary>The size to shrink to as the user typed it ("200 KB"), or a size preset's id; empty for none.</summary>
    public string TargetSize { get; set; } = "";

    public CleanOptions Clone()
    {
        var copy = (CleanOptions)MemberwiseClone();
        copy.DisabledDetectors = [.. DisabledDetectors];
        return copy;
    }
}

public static class CleanTool
{
    /// <summary>The name a cleaned copy gets: <c>photo.clean.jpg</c> next to <c>photo.jpg</c>.</summary>
    public const string FileNamePattern = "{name}.clean";

    /// <summary>The Clean options of <paramref name="tool"/>, made when a tool saved without them has none.</summary>
    public static CleanOptions OptionsOf(Preset tool) => tool.Clean ??= new();

    /// <summary>
    /// True when a <paramref name="sourceFormat"/> file can be cleaned: a picture (covered, no metadata, shrunk) or a PDF
    /// (no metadata).
    /// </summary>
    public static bool CanClean(string sourceFormat) => sourceFormat == "pdf" || HideTool.CanHide(sourceFormat);

    /// <summary>
    /// The conversion that writes a cleaned copy of a <paramref name="sourceFormat"/> file: a picture with
    /// <paramref name="areas"/> covered, without its metadata and, with <paramref name="targetBytes"/>, shrunk; a PDF
    /// without its metadata, and nothing else (no redaction, no shrink). The tool itself is left as it is.
    /// </summary>
    public static Preset ConversionOf(Preset tool, string sourceFormat, RoutePlanner planner, IEnumerable<HiddenArea>? areas,
        long targetBytes = 0)
    {
        var style = OptionsOf(tool).Style;
        var preset = tool.Clone();
        // The conversion is an ordinary one: the window's choices stay with the tool.
        preset.Clean = null;
        preset.Kind = PresetKind.Convert;
        preset.Tool = null;
        preset.SubPresetIds = [];
        // Never the original's own name, never "Only if smaller": the uncleaned original would be handed over instead.
        preset.Output.OnlyIfSmaller = false;
        preset.Output.ReplaceOriginal = false;
        if (string.IsNullOrWhiteSpace(preset.Output.FileNamePattern))
            preset.Output.FileNamePattern = FileNamePattern;

        if (sourceFormat == "pdf")
        {
            preset.TargetFormat = "pdf";
            preset.Pdf.RemoveMetadata = true;
            preset.Pdf.Compression = PdfCompression.None;
            return preset;
        }

        preset.TargetFormat = HideTool.TargetFor(sourceFormat, planner);
        preset.Image.HiddenAreas = [.. (areas ?? []).Select(HideTool.Clamp).OfType<HiddenArea>()
            .Select(a => { a.Style ??= style; return a; })];
        preset.Image.HideStyle = style;
        preset.Image.HideStrength = HideTool.ClampStrength(preset.Image.HideStrength);
        preset.Image.KeepMetadata = false;
        preset.Image.TargetSizeBytes = targetBytes > 0 ? targetBytes : null;
        return preset;
    }

    /// <summary>Keeps the window's choices in <paramref name="tool"/> for the next time.</summary>
    public static void Remember(Preset tool, CleanMode mode, HideStyle style, string targetSize)
    {
        var options = OptionsOf(tool);
        options.Mode = mode;
        options.Style = style;
        options.TargetSize = targetSize.Trim();
    }

    /// <summary>The detectors <paramref name="tool"/> leaves on.</summary>
    public static IReadOnlyList<IPiiDetector> Detectors(Preset tool) => PiiDetectors.Enabled(OptionsOf(tool).DisabledDetectors);

    /// <summary>
    /// The boxes the detectors find on <paramref name="page"/>, as parts of the picture, each with the style asked for.
    /// </summary>
    public static List<(RedactionHit Hit, HiddenArea Area)> Suggest(RecognizedPage page, IReadOnlyList<IPiiDetector> detectors, HideStyle style) =>
        [.. BoxMapper.Map(page, detectors)
            .Select(hit => (hit, area: hit.AreaOn(page.Width, page.Height, style)))
            .Where(x => x.area is not null)
            .Select(x => (x.hit, x.area!))];
}
