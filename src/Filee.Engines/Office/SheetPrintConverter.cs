// XLSX (and XLSM / XLTX), XLSB, XLS (and XLT) and ODS (and OTS / FODS / SXC) → PDF printed the way Excel prints them, without Excel or LibreOffice:
// the built-in readers (Office/Sheets) keep each sheet's page setup, and SheetPrinter lays the pages out with Excel's
// page logic and writes them with the PDF writer of the Filee renderer. CSV and TSV have no page setup and keep their
// route through the HWPX writer (each sheet fitted to the page width).
//
// What the printer doesn't draw yet (some charts, SmartArt, form controls, the drawings of XLS and ODS files, a few
// conditional formats and sparklines: SheetCapabilities) is looked for first. A workbook with any of it is handed to
// LibreOffice when it is installed, inside this step rather than by a planned route (ConversionEdge.Checked): some of
// it only shows once the workbook is read or printed. Without LibreOffice the workbook is printed all the same, with a notice that something was left out; conditional formats and
// sparklines are named with their number.

using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Typesetting;

namespace Filee.Engines.Office;

/// <summary>Prints spreadsheets to PDF in-process.</summary>
public sealed class SheetPrintConverter : IConverter
{
    /// <summary>
    /// With the most an engine left out of the priority list adds (9): 21, below the HWPX writer and rhwp (about 31)
    /// and LibreOffice's fallback (25 + 9).
    /// </summary>
    internal const int Cost = 12;

    /// <summary>Shown with a workbook printed without what <see cref="SheetCapabilities"/> named.</summary>
    internal const string LeftOutNotice = "notice.sheet_objects_left_out";

    private static readonly string[] Sources = ["xlsx", "xlsm", "xltx", "xlsb", "xls", "xlt", "ods", "ots", "fods", "sxc"];

    public string Id => "sheet-print";
    public string DisplayName => "Spreadsheet printing (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } = [.. Sources.Select(from => new ConversionEdge(from, "pdf", Cost))];

    /// <summary>
    /// Hands a workbook with something this engine doesn't draw to the engine that draws it (LibreOffice:
    /// <see cref="WithFallback"/>); returns null while that engine isn't installed. Null prints everything here.
    /// </summary>
    internal Func<ConversionStep, IProgress<double>?, CancellationToken, Task<IReadOnlyList<string>>?>? Fallback { get; set; }

    public EngineStatus GetStatus() => EngineStatus.Available("XLSX, XLSB, XLS, ODS, OTS, FODS → PDF", EngineVersions.BuiltIn);

    /// <summary>Gives the sheet printer among <paramref name="converters"/> LibreOffice, when it is there, for what it doesn't draw.</summary>
    internal static IReadOnlyList<IConverter> WithFallback(IReadOnlyList<IConverter> converters)
    {
        if (converters.OfType<LibreOfficeConverter>().FirstOrDefault() is { } libreOffice)
        {
            foreach (var printer in converters.OfType<SheetPrintConverter>())
                printer.Fallback = (step, progress, cancellationToken) =>
                    libreOffice.Found ? libreOffice.ConvertAsync(step, progress, cancellationToken) : null;
        }
        return converters;
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        (await PrintAsync(step, progress, cancellationToken)).Outputs;

    /// <summary><see cref="ConvertAsync"/>, and whether the workbook was handed over (<see cref="Fallback"/>).</summary>
    internal async Task<(IReadOnlyList<string> Outputs, bool HandedOver)> PrintAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var leftOut = await Task.Run(() => SheetCapabilities.FirstUnsupported(step.InputPath, step.From), cancellationToken);
        if (leftOut is not null && Fallback?.Invoke(step, progress, cancellationToken) is { } handedOver)
            return (await handedOver, true);
        progress?.Report(0.05);
        // Conditional formats and sparklines are looked for in the workbook as read, before it is printed.
        var book = await Task.Run(() => SpreadsheetConverter.Read(step.InputPath, step.From), cancellationToken);
        if (SheetCapabilities.LeftOut(book).Any && Fallback?.Invoke(step, progress, cancellationToken) is { } handed)
            return (await handed, true);
        var undrawn = default(SheetLeftOut);
        var pdf = await Task.Run(() =>
        {
            if (DocumentFonts.Missing(step.OriginalSourcePath ?? step.InputPath) is [_, ..] missing)
                step.MissingFonts?.Invoke(missing);
            using var fonts = SystemFonts.Hold();
            progress?.Report(0.2);
            var pages = progress is null ? null : new Progress<double>(p => progress.Report(0.2 + 0.8 * p));
            return SheetPrinter.ToPdf(book, SheetPrintSource.Of(step.OriginalSourcePath ?? step.InputPath), cancellationToken, pages,
                pdfA: step.Preset.Document.PdfA, leftOut: what => undrawn = what);
        }, cancellationToken);
        // A rule can also turn out not to be workable on the way (its formula asks for something Filee doesn't know).
        if (undrawn.Any && Fallback?.Invoke(step, progress, cancellationToken) is { } late)
            return (await late, true);
        if (step.Output.Allocate("pdf") is not { } target)
            return ([], false);
        await File.WriteAllBytesAsync(target, pdf, cancellationToken);
        progress?.Report(1);
        if (SpreadsheetConverter.LeftOut(book.CellPicturesLeftOut, undrawn, hint: true) is { } notice)
            step.LeftOut?.Invoke(notice);
        if (leftOut is not null)
            step.Notice?.Invoke(LeftOutNotice);
        return ([target], false);
    }
}
