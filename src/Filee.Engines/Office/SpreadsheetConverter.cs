// Spreadsheets between XLSX, XLS, ODS, CSV and TSV without Excel or LibreOffice. XLS and its template XLT are written
// by XlsWriter (BIFF8); XLSB, jamovi OMV, the XLSM / XLTX variants and the OpenDocument template and flat file, OTS /
// FODS, are read, not written (OTS and FODS come from the ODS through OdfVariantConverter). The edges cost less than
// LibreOffice's (25), which is left the formats only it reads.
// XLSX / XLS / ODS → PDF are printed by SheetPrintConverter; CSV / TSV → PDF and every sheet → HWPX and HTML go
// through the HWPX writer (sheets become 한글 tables), see HwpxConverter and SheetDocument.

using Filee.Core.Conversion;
using Filee.Engines.Documents;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Office;

/// <summary>Converts between spreadsheet formats in-process.</summary>
public sealed class SpreadsheetConverter : IConverter
{
    private static readonly string[] Sources = ["xlsx", "xlsm", "xltx", "xlsb", "xls", "xlt", "ods", "ots", "fods", "sxc", "csv", "tsv", "omv"];
    private static readonly string[] Targets = ["xlsx", "xls", "xlt", "ods", "csv", "tsv"];

    public string Id => "spreadsheet";
    public string DisplayName => "Spreadsheets (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
        // XLSM / XLTX → XLSX is left to the ooxml engine, which keeps the whole package instead of rewriting the sheets,
        // and OTS / FODS → ODS to the OpenDocument forms engine, which keeps the whole document.
        [.. Sources.SelectMany(from => Targets.Where(to => to != from && !(to == "xlsx" && from is "xlsm" or "xltx") && !(to == "ods" && from is "ots" or "fods" or "sxc"))
            .Select(to => new ConversionEdge(from, to)))];

    public EngineStatus GetStatus() =>
        EngineStatus.Available("XLSX, XLSB, XLS, ODS, OTS, FODS, CSV, TSV, OMV (jamovi) → XLSX, XLS, XLT, ODS, CSV, TSV",
            EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            progress?.Report(0.1);
            var book = Read(step.InputPath, step.From, cancellationToken, whole: step.To is "xlsx" or "xls" or "xlt" or "ods");
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(0.6);

            var outputs = Write(book, step);
            // CSV and TSV hold only text, which no one takes for the whole workbook: just the pictures that are cells' values are named.
            var pictures = book.CellPicturesLeftOut + (step.To is "xlsx" or "ods" ? 0 : book.Sheets.Sum(s => s.Pictures().Count()));
            var leftOut = step.To is "csv" or "tsv" ? pictures > 0 ? PicturesLeftOut(pictures) : null : NotKept(book, step.To, pictures);
            if (outputs.Count > 0 && leftOut is not null)
                step.LeftOut?.Invoke(leftOut);
            progress?.Report(1);
            return outputs;
        }, cancellationToken);

    /// <summary>What a workbook written as another spreadsheet lost, or null for nothing: what the writers don't have and what they counted (<see cref="Workbook.LeftOut"/>).</summary>
    /// <param name="cellPictures">The pictures of cells that aren't in the output.</param>
    internal static LeftOutNotice? NotKept(Workbook book, string format, int cellPictures)
    {
        int Of(string kind) => book.LeftOut.GetValueOrDefault(kind);
        // What the writers of the others can't write they count.
        var drawings = (format is "xls" or "xlt" ? book.Sheets.SelectMany(s => s.Drawings) : []).Concat(book.ChartSheets.SelectMany(s => s.Sheet.Drawings)).ToList();
        var charts = drawings.Count(d => d is SheetChart);
        var pictures = drawings.Count(d => d is SheetPicture);
        var parts = new List<LeftOutPart>();
        Add("notice.renderer_left_out.charts", charts + book.ChartSheets.Count + Of(ChartsPart));
        Add("notice.sheets_left_out.charts_pictured", Of(SheetCharts.PicturedPart));
        Add("notice.sheets_left_out.charts_copied", Of(SheetCharts.CopiedPart));
        Add("notice.renderer_left_out.pictures", cellPictures + pictures + Of(PicturesPart));
        Add("notice.sheets_left_out.formulas", Of(SheetFormulas.Part));
        Add("notice.renderer_left_out.conditional_formats", Of(SheetRules.Part));
        Add("notice.renderer_left_out.shapes_left_out", drawings.Count - charts - pictures + Of(ShapesPart));
        Say("notice.sheets_left_out.shape_details", SheetDrawingLosses.DetailsPart);
        Say("notice.renderer_left_out.wordart", SheetDrawingLosses.WordArtPart);
        Say("notice.renderer_left_out.effects", SheetDrawingLosses.EffectsPart);
        Add("notice.renderer_left_out.smartart", Of(SheetDrawingLosses.SmartArtPart));
        Add("notice.renderer_left_out.objects", Of(SheetDrawingLosses.ObjectsPart));
        Add("notice.renderer_left_out.ink", Of(SheetDrawingLosses.InkPart));
        Add("notice.renderer_left_out.form_controls", Of(ControlsPart));
        Add("notice.renderer_left_out.sparklines", Of(SheetRules.SparklinesPart));
        Add("notice.sheets_left_out.links", Of(SheetLinks.Part));
        Add("notice.sheets_left_out.comments", Of(SheetNotes.Part));
        Say("notice.sheets_left_out.validation", ValidationPart);
        Say("notice.sheets_left_out.filters", SheetFilters.Part);
        Add("notice.sheets_left_out.tables", Of(SheetFilters.TablesPart));
        // XLS has no tables: they are named above.
        if (format is not ("xls" or "xlt") && book.Sheets.Any(s => s.DataTables.Exists(t => t.Styled)))
            parts.Add(new LeftOutPart("notice.sheets_left_out.table_styles", 0));
        Add("notice.sheets_left_out.pivots", Of(SheetFilters.PivotsPart));
        Add("notice.sheets_left_out.names", Of(SheetNames.Part));
        Say("notice.sheets_left_out.protection", ProtectionPart);
        Say("notice.sheets_left_out.protection_password", Sheets.SheetProtection.PasswordPart);
        Say("notice.sheets_left_out.protection_rules", Sheets.SheetProtection.RulesPart);
        Say("notice.sheets_left_out.external", SheetLosses.ExternalPart);
        Say("notice.sheets_left_out.connections", SheetLosses.ConnectionsPart);
        Say("notice.sheets_left_out.scenarios", SheetLosses.ScenariosPart);
        Say("notice.sheets_left_out.history", SheetLosses.HistoryPart);
        Say("notice.sheets_left_out.properties", SheetLosses.PropertiesPart);
        Say("notice.sheets_left_out.phonetic", SheetLosses.PhoneticPart);
        Add("notice.sheets_left_out.sheets", Of(SheetLosses.SheetsPart));
        Say("notice.sheets_left_out.macros", MacrosPart);
        Say("notice.sheets_left_out.fills", FillsPart);
        Say("notice.sheets_left_out.print_settings", PrintPart);
        Say("notice.sheets_left_out.view", SheetView.Part);
        return parts.Count == 0 ? null : new("notice.sheets_left_out", parts);

        void Add(string key, int count)
        {
            if (count > 0)
                parts.Add(new LeftOutPart(key, count));
        }

        // What no one would count.
        void Say(string key, string kind)
        {
            if (Of(kind) > 0)
                parts.Add(new LeftOutPart(key, 0));
        }
    }

    /// <summary>What readers count under in <see cref="Workbook.LeaveOut"/> for things they don't read.</summary>
    internal const string ChartsPart = "charts", PicturesPart = "pictures", ShapesPart = "shapes", ControlsPart = "form_controls", ValidationPart = "validation", ProtectionPart = "protection", MacrosPart = "macros";

    /// <summary>What readers and writers count print settings under that a file can't say as the source had them (header pictures, odd paper sizes, long headers).</summary>
    internal const string PrintPart = "print_settings";

    /// <summary>What writers count looks of cells under whose pattern or gradient their format has only a plain colour for.</summary>
    internal const string FillsPart = "fills";

    /// <summary>The note that <paramref name="count"/> pictures of a workbook's cells aren't in the output.</summary>
    internal static LeftOutNotice PicturesLeftOut(int count) =>
        new("notice.renderer_left_out", [new LeftOutPart("notice.renderer_left_out.pictures", count)]);

    /// <summary>
    /// The notice of a printed workbook, or null when everything was drawn: one for all kinds, as a file shows only the
    /// last one it gets.
    /// </summary>
    /// <param name="hint">Say that LibreOffice would draw the rest (it isn't installed, and it is what draws them).</param>
    internal static LeftOutNotice? LeftOut(int pictures, Sheets.SheetLeftOut cells, bool hint)
    {
        var parts = new List<LeftOutPart>();
        if (pictures > 0)
            parts.Add(new LeftOutPart("notice.renderer_left_out.pictures", pictures));
        if (cells.ConditionalFormats > 0)
            parts.Add(new LeftOutPart("notice.renderer_left_out.conditional_formats", cells.ConditionalFormats));
        if (cells.Sparklines > 0)
            parts.Add(new LeftOutPart("notice.renderer_left_out.sparklines", cells.Sparklines));
        return parts.Count == 0 ? null : new(hint && cells.Any ? "notice.renderer_left_out_libreoffice" : "notice.renderer_left_out", parts);
    }

    /// <summary>Writes a workbook as the step's XLSX, XLS, XLT, ODS, CSV or TSV (also the output of PdfTablesConverter and DocumentTablesConverter).</summary>
    internal static List<string> Write(Workbook book, ConversionStep step)
    {
        var outputs = new List<string>();
        switch (step.To)
        {
            case "xlsx" or "ods":
                if (step.Output.Allocate(step.To) is { } path)
                {
                    if (step.To == "xlsx")
                        XlsxWriter.Write(book, path);
                    else
                        OdsWriter.Write(book, path);
                    outputs.Add(path);
                }
                break;
            case "xls" or "xlt":
                // Excel 97–2003 holds 65,536 rows and 256 columns: the note says when the workbook didn't fit.
                if (step.Output.Allocate(step.To) is { } xls)
                {
                    if (XlsWriter.Write(book, xls, template: step.To == "xlt"))
                        step.Notice?.Invoke("notice.xls_limits");
                    outputs.Add(xls);
                }
                break;
            default:
                // CSV and TSV hold one sheet: a workbook with several sheets becomes one file per sheet.
                var sheets = book.Sheets.Where(s => s.UsedRange() is not null).ToList();
                if (sheets.Count == 0 && book.Sheets.Count > 0)
                    sheets = [book.Sheets[0]];
                foreach (var sheet in sheets)
                {
                    var file = step.Output.Allocate(step.To, sheets.Count > 1 ? "_" + SafeName(sheet.Name) : null);
                    if (file is null)
                        continue;
                    CsvFormat.Write(sheet, file, step.To == "tsv" ? CsvFormat.Tab : ',');
                    outputs.Add(file);
                }
                break;
        }
        return outputs;
    }

    /// <summary>Reads a spreadsheet of a format id this engine accepts.</summary>
    /// <param name="whole">For another spreadsheet: also what only spreadsheets keep, which nothing that shows a workbook has a use for.</param>
    internal static Workbook Read(string path, string format, CancellationToken cancellationToken = default, bool whole = false) => format switch
    {
        "xls" or "xlt" => XlsReader.Read(path, whole, cancellationToken),
        XlsbReader.Format => XlsbReader.Read(path, DocumentLimits.Default, whole),
        // An OpenDocument template is the package with another media type; a flat file is read as the package it splits into.
        "ods" or "ots" => OdsReader.Read(path, whole),
        "fods" => Odf.OdfVariants.Read(path, "fods", Path.GetTempPath(), package => OdsReader.Read(package, whole), cancellationToken),
        // OpenOffice.org 1.x: the package its XML translates into.
        "sxc" => Odf.OdfVariants.Read(path, "sxc", Path.GetTempPath(), package => OdsReader.Read(package, whole), cancellationToken),
        "csv" => CsvFormat.Read(path),
        "tsv" => CsvFormat.ReadTsv(path),
        "omv" => OmvReader.Read(path, cancellationToken),
        _ => XlsxReader.Read(path, DocumentLimits.Default, whole),
    };

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string([.. name.Select(ch => invalid.Contains(ch) ? '_' : ch)]).Trim();
        return clean.Length == 0 ? "Sheet" : clean;
    }
}
