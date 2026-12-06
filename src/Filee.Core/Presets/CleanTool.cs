// "Clean" (a tool, like Pixelate / blur): before a picture or a PDF is shared, personal and secret information on it is
// covered, its metadata removed and, if asked, the file shrunk to a size. The window finds the information with text
// recognition and the detectors (auto) or lets the user draw (manual), shows every box to turn on or off, and then the
// tool becomes an ordinary conversion into the file's own format, so the job queue, the toast, cancelling and the
// output rules work as for any other file. A picture carries its boxes (ImageOptions.HiddenAreas, covered by AreaHider
// as Pixelate / blur's are); a PDF carries what to look for (PdfOptions.Redact), and the PDF engine takes the text out
// of the pages it is on. Metadata always goes; the shrink runs last, on the cleaned file.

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

/// <summary>What the PDF engine takes out of a PDF for "Clean" (<see cref="PdfOptions.Redact"/>).</summary>
public sealed class PdfRedaction
{
    /// <summary>Ids of the detectors turned off.</summary>
    public List<string> DisabledDetectors { get; set; } = [];

    /// <summary>How the places the text was are covered on the page.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<HideStyle>))]
    public HideStyle Style { get; set; } = HideStyle.Box;

    /// <summary>
    /// Pages without a text layer (scans) are read with text recognition first. Off, they are left as they are, and the
    /// job says so.
    /// </summary>
    public bool RecognizeScans { get; set; } = true;

    /// <summary>Parts of pages the user drew, by page index (0 = first page); none for auto only.</summary>
    public List<PdfPageArea> Areas { get; set; } = [];

    public PdfRedaction Clone()
    {
        var copy = (PdfRedaction)MemberwiseClone();
        copy.DisabledDetectors = [.. DisabledDetectors];
        copy.Areas = [.. Areas.Select(a => a.Clone())];
        return copy;
    }
}

/// <summary>A part of a PDF page to cover, as a part of the page from its top-left corner.</summary>
public sealed class PdfPageArea
{
    public int Page { get; set; }
    public HiddenArea Area { get; set; } = new();
    public PdfPageArea Clone() => new() { Page = Page, Area = Area.Clone() };
}

public static class CleanTool
{
    /// <summary>The name a cleaned copy gets: <c>photo.clean.jpg</c> next to <c>photo.jpg</c>.</summary>
    public const string FileNamePattern = "{name}.clean";

    /// <summary>True when a <paramref name="sourceFormat"/> file can be cleaned: a picture or a PDF.</summary>
    public static bool CanClean(string sourceFormat) => sourceFormat == "pdf" || HideTool.CanHide(sourceFormat);

    /// <summary>
    /// The conversion that writes a cleaned copy of a <paramref name="sourceFormat"/> file: a picture with
    /// <paramref name="areas"/> covered, a PDF with what the detectors find (and <paramref name="pdfAreas"/>) taken out;
    /// either without its metadata and, with <paramref name="targetBytes"/>, shrunk. The tool itself is left as it is.
    /// </summary>
    public static Preset ConversionOf(Preset tool, string sourceFormat, RoutePlanner planner, IEnumerable<HiddenArea>? areas,
        long targetBytes = 0, IEnumerable<PdfPageArea>? pdfAreas = null)
    {
        var preset = tool.Clone();
        preset.Kind = PresetKind.Convert;
        preset.Tool = null;
        preset.SubPresetIds = [];
        // Never the original's own name, never "Only if smaller": the uncleaned original would be handed over instead.
        preset.Output.OnlyIfSmaller = false;
        preset.Output.ReplaceOriginal = false;
        if (string.IsNullOrWhiteSpace(preset.Output.FileNamePattern))
            preset.Output.FileNamePattern = FileNamePattern;
        var style = tool.Clean.Style;

        if (sourceFormat == "pdf")
        {
            preset.TargetFormat = "pdf";
            preset.Pdf.RemoveMetadata = true;
            preset.Pdf.Redact = new PdfRedaction
            {
                DisabledDetectors = [.. tool.Clean.DisabledDetectors],
                Style = style,
                Areas = [.. (pdfAreas ?? []).Select(a => a.Clone())],
            };
            preset.Pdf.TargetSizeBytes = Math.Max(0, targetBytes);
            return preset;
        }

        preset.TargetFormat = HideTool.TargetFor(sourceFormat, planner);
        preset.Image.HiddenAreas = [.. (areas ?? []).Select(HideTool.Clamp).OfType<HiddenArea>()
            .Select(a => { a.Style ??= style; return a; })];
        preset.Image.HideStyle = style;
        preset.Image.HideStrength = HideTool.ClampStrength(preset.Image.HideStrength);
        preset.Image.KeepMetadata = false;
        preset.Image.TargetSizeBytes = Math.Max(0, targetBytes);
        return preset;
    }

    /// <summary>Keeps the window's choices in <paramref name="tool"/> for the next time.</summary>
    public static void Remember(Preset tool, CleanMode mode, HideStyle style, string targetSize)
    {
        tool.Clean.Mode = mode;
        tool.Clean.Style = style;
        tool.Clean.TargetSize = targetSize.Trim();
    }

    /// <summary>The detectors <paramref name="tool"/> leaves on.</summary>
    public static IReadOnlyList<IPiiDetector> Detectors(Preset tool) => PiiDetectors.Enabled(tool.Clean.DisabledDetectors);

    /// <summary>The detectors a PDF redaction leaves on.</summary>
    public static IReadOnlyList<IPiiDetector> Detectors(PdfRedaction redaction) => PiiDetectors.Enabled(redaction.DisabledDetectors);

    /// <summary>
    /// The boxes the detectors find on <paramref name="page"/>, as parts of the picture, each with the style asked for.
    /// </summary>
    public static List<(RedactionHit Hit, HiddenArea Area)> Suggest(RecognizedPage page, IReadOnlyList<IPiiDetector> detectors, HideStyle style) =>
        [.. BoxMapper.Map(page, detectors)
            .Select(hit => (hit, area: hit.AreaOn(page.Width, page.Height, style)))
            .Where(x => x.area is not null)
            .Select(x => (x.hit, x.area!))];
}
