// What the drawings' readers name as not drawn ("SmartArt", "linked pictures", "arrowheads"), counted by what the note of
// a spreadsheet → spreadsheet conversion calls it.

namespace Filee.Engines.Office.Sheets;

internal static class SheetDrawingLosses
{
    /// <summary>What <see cref="Workbook.LeaveOut"/> counts these under.</summary>
    public const string SmartArtPart = "smartart", ObjectsPart = "objects", InkPart = "ink", WordArtPart = "wordart", EffectsPart = "effects";

    /// <summary>Counted for shapes that are there, but not quite as they were (a pattern as one colour, a turned group unturned).</summary>
    public const string DetailsPart = "shape_details";

    /// <summary>Counts something a drawings' reader left out in the workbook read whole.</summary>
    /// <param name="what">As the readers name it for the printer.</param>
    public static void Count(Workbook? book, string what) => book?.LeaveOut(PartOf(what));

    /// <summary>What <see cref="Workbook.LeaveOut"/> counts it under.</summary>
    public static string PartOf(string what) => what switch
    {
        "charts" => SpreadsheetConverter.ChartsPart,
        "pictures" or "linked pictures" or "EMF and WMF pictures" or "SVG pictures" or "TIFF pictures" => SpreadsheetConverter.PicturesPart,
        "SmartArt" => SmartArtPart,
        "embedded objects" or "grouped charts and objects" => ObjectsPart,
        "ink" => InkPart,
        "form controls" or "slicers" => SpreadsheetConverter.ControlsPart,
        "text along a path" => WordArtPart,
        "effects" => EffectsPart,
        "gradient fills" or "pattern fills" or "picture fills" or "gradient lines" or "pattern lines" or "arrowheads" or "turned groups" or "text on lines" or "turned lines"
            => DetailsPart,
        _ => SpreadsheetConverter.ShapesPart,
    };
}
