// XLS (Excel 97–2003, also .xlt and the older versions back to Excel 2) → Workbook without Excel or LibreOffice: the
// file's BIFF records are found and decrypted by XlsFile, the cells read by XlsCells and everything around them (cell
// formats, widths, heights, the page setup, charts, pictures and shapes) by XlsLayout, in one walk; here they become worksheets. Values are
// formatted with the same number formats as XLSX (NumberFormatter).
//
// Excel's default password is tried on encrypted files, as Excel does, also on an encrypted XLSX or XLSB package that
// carries an .xls name; files with a password of their own are refused.

using Filee.Engines.Documents;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office.OfficeArt;
using Filee.Engines.Office.Ooxml;

namespace Filee.Engines.Office.Sheets;

internal static class XlsReader
{
    /// <summary>Most non-empty cells a workbook may hold, matching <see cref="OdsReader"/>.</summary>
    internal const long MaxCells = 10_000_000;

    /// <summary>Total cell text characters across the workbook, matching <see cref="OdsReader"/>.</summary>
    internal const long MaxTextCharacters = BoundedXml.MaxPartBytes;

    /// <summary>Reads every visible sheet of <paramref name="path"/>.</summary>
    public static Workbook Read(string path, CancellationToken cancellationToken = default) => Read(path, MaxCells, MaxTextCharacters, cancellationToken);

    /// <summary>Reads <paramref name="path"/> as far as its output needs it.</summary>
    /// <param name="whole">For another spreadsheet: also what only spreadsheets keep (hidden sheets, hyperlinks, formulas).</param>
    internal static Workbook Read(string path, bool whole, CancellationToken cancellationToken = default) =>
        Read(path, MaxCells, MaxTextCharacters, cancellationToken, whole);

    /// <summary>Reads every visible sheet of <paramref name="path"/> with explicit cell and text budgets.</summary>
    /// <param name="whole">For another spreadsheet: also what only spreadsheets keep (hidden sheets, hyperlinks, formulas).</param>
    internal static Workbook Read(string path, long maxCells, long maxTextCharacters, CancellationToken cancellationToken = default, bool whole = false)
    {
        // Web apps often save XLSX with an .xls name.
        if (StartsWith(path, "PK"u8))
            return XlsxReader.Read(path, DocumentLimits.Default, whole);
        if (StartsWith(path, "<"u8) || StartsWith(path, [0xEF, 0xBB, 0xBF, (byte)'<']))
            throw new InvalidDataException("The file is not an Excel 97–2003 workbook but a web page or XML file saved with an .xls name. Open it in Excel and save it as XLSX.");
        if (CompoundFile.HasSignature(path)
            && PackageDecryption.Decrypt(path, () => new InvalidDataException(XlsFile.Protected), cancellationToken) is { } package)
        {
            return ReadPackage(package, whole);
        }

        var file = XlsFile.Open(path, cancellationToken);
        var cells = new XlsCells(file, maxCells, maxTextCharacters) { Rich = whole };
        var layout = XlsLayout.Read(file, cells, whole);
        var book = new Workbook();
        if (layout.DefaultFontName is { } fontName)
            book.DefaultFontName = fontName;
        if (layout.DefaultFontSize is { } fontSize)
            book.DefaultFontSize = fontSize;
        var shown = new List<int>(); // visible worksheets before each worksheet, and in all at the end
        if (whole && file.HasProperties)
            book.LeaveOut(SheetLosses.PropertiesPart);
        if (whole && cells.HasPhonetic)
            book.LeaveOut(SheetLosses.PhoneticPart);
        foreach (var sheet in layout.Sheets)
        {
            shown.Add(book.Sheets.Count);
            if (sheet.Content is { } content)
            {
                book.Sheets.Add(Arrange(book, content, sheet, whole));
                content.Visibility = sheet.Visible ? SheetVisibility.Visible : sheet.VeryHidden ? SheetVisibility.VeryHidden : SheetVisibility.Hidden;
                if (whole)
                {
                    if (sheet.Active)
                        book.ActiveSheet = content;
                    book.FormulaSheet = (0x10000, 0x100);
                    book.KeepsFormulas = layout.KeepsFormulas && !layout.Sheets.Exists(s => s.Iterates);
                    foreach (var (row, column, formula, style) in sheet.Formulas)
                        SheetFormulas.Add(book, content, row, column, formula, style);
                    sheet.Formulas.Clear();
                    content.Comments.AddRange(sheet.Notes);
                    book.LeaveOut(SheetNotes.Part, sheet.LostNotes);
                    foreach (var (kind, count) in sheet.NotRead)
                        book.LeaveOut(kind, count);
                    foreach (var validation in sheet.Validations)
                        SheetValidations.Add(book, content, validation);
                    if (sheet.HasFilter && sheet.FilterRange is { } filtered && SheetFilters.OnSheet(filtered))
                        content.Filter = new SheetFilter(filtered, [.. sheet.FilterColumns.Select(c => SheetFilters.Checked(book, c, filtered)).OfType<FilterColumn>()]);
                    else if (sheet.HasFilter)
                        book.LeaveOut(SheetFilters.Part);
                }
                foreach (var (range, address, location, tooltip) in whole ? sheet.Links : [])
                    SheetLinks.Add(book, content, range, address, location, tooltip);
            }
        }
        if (layout.Sheets.Count == 0)
            book.Sheets.Add(new Worksheet("Sheet")); // chart sheets only, or nothing at all
        shown.Add(book.Sheets.Count);
        foreach (var (name, formula) in layout.Names)
            book.Names[name] = formula;
        book.HiddenNames.UnionWith(layout.HiddenNames);
        book.Protection = layout.Protection;
        foreach (var (kind, count) in whole ? layout.NotRead : [])
            book.LeaveOut(kind, count);
        // Hidden sheets are read only when a conditional format's formula points to them (through a name).
        var hidden = layout.Sheets.Where(s => s.Hidden is not null).Select(s => s.Hidden!.Value).ToList();
        if (hidden.Count > 0 && layout.ReadHidden is { } read && ConditionalFormatting.SheetsPointedTo(book) is { Count: > 0 } wanted)
            book.FormulaSheets.AddRange(hidden.Where(sheet => wanted.Contains(sheet.Name)).Select(read));
        // Chart sheets print between the worksheets around them.
        foreach (var chartSheet in layout.ChartSheets)
        {
            if (chartSheet.Visible && chartSheet.Chart is { } chart)
            {
                book.ChartSheets.Add((shown[Math.Min(chartSheet.WorksheetsBefore, shown.Count - 1)], new Worksheet(chartSheet.Name.Length > 0 ? chartSheet.Name : "Chart")
                {
                    PageSetup = chartSheet.Layout.PageSetup,
                    Chart = chart,
                }));
            }
            else if (whole)
            {
                book.LeaveOut(SpreadsheetConverter.ChartsPart);
            }
        }
        return book;
    }

    /// <summary>A decrypted package, which the XLSX and XLSB readers open as a file.</summary>
    private static Workbook ReadPackage(byte[] package, bool whole)
    {
        var folder = Directory.CreateTempSubdirectory("filee-xls-").FullName;
        try
        {
            var path = Path.Combine(folder, "workbook.xlsb");
            File.WriteAllBytes(path, package);
            return XlsbReader.Read(path, DocumentLimits.Default, whole); // reads an XLSX package too
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Gives a sheet its widths, heights, page setup and what lies over its cells.</summary>
    /// <param name="whole">Hidden columns and rows keep the size they have when they are shown again.</param>
    private static Worksheet Arrange(Workbook book, Worksheet sheet, XlsLayout.Sheet layout, bool whole)
    {
        sheet.PageSetup = layout.PageSetup;
        sheet.ConditionalFormats.AddRange(layout.ConditionalFormats);
        sheet.PrintArea.AddRange(layout.PrintArea);
        sheet.TitleRows = layout.TitleRows ?? sheet.TitleRows;
        sheet.TitleColumns = layout.TitleColumns;
        sheet.RowBreaks.UnionWith(layout.RowBreaks);
        sheet.ColumnBreaks.UnionWith(layout.ColumnBreaks);
        sheet.DefaultRowHeight = layout.DefaultRowHeight;
        sheet.BaseColumnWidth = layout.BaseColumnWidth;
        sheet.RightToLeft = layout.RightToLeft;
        sheet.FrozenRows = layout.FrozenRows;
        sheet.View = layout.View;
        sheet.TabColor = layout.TabColor;
        sheet.Protection = layout.Protection;
        foreach (var (from, to) in new[] { (layout.RowOutline, sheet.RowOutline), (layout.ColumnOutline, sheet.ColumnOutline) })
        {
            to.SummaryBefore = from.SummaryBefore;
            to.Collapsed.UnionWith(from.Collapsed);
            foreach (var (at, level) in from.Levels)
                to.Levels[at] = level;
        }
        if (layout.DefaultColumnWidth is { } standard and > 0)
        {
            sheet.DefaultColumnWidth = standard;
            sheet.HasDefaultColumnWidth = true;
        }
        foreach (var (c, (width, hidden)) in layout.Columns)
        {
            if (hidden)
                sheet.HiddenColumns.Add(c);
            if (!hidden || whole && width > 0)
                sheet.ColumnWidths[c] = width;
        }
        foreach (var (r, (points, custom, hidden)) in layout.Rows)
        {
            if (hidden)
                sheet.HiddenRows.Add(r);
            if (hidden && !(whole && custom && points > 0))
                continue;
            if (custom)
                sheet.RowHeights[r] = points;
            else if (points > 0)
                sheet.AutoRowHeights[r] = points;
        }
        if (layout.Drawings.Count == 0)
            return sheet;
        // The offsets are shares of the cells they are in, and adjust values are measured in the shape's own space, DrawingML's
        // by its shorter side: the sizes of the columns and rows decide both.
        using var fonts = new SheetFonts();
        var places = new SheetDrawingPlaces(sheet, fonts.Pixels(book.DefaultFontName, book.DefaultFontSize).DigitWidth);
        double Across(int column, double share) => share * (places.Left(column + 1) - places.Left(column));
        double Down(int row, double share) => share * (places.Top(row + 1) - places.Top(row));
        foreach (var (anchored, adjust) in layout.Drawings)
        {
            var drawing = anchored with
            {
                OffsetX = Across(anchored.Column, anchored.OffsetX),
                OffsetY = Down(anchored.Row, anchored.OffsetY),
                To = anchored.To is { } to ? (to.Row, to.Column, Across(to.Column, to.OffsetX), Down(to.Row, to.OffsetY)) : null,
            };
            var box = places.Of(drawing);
            if (drawing is SheetShape shape && adjust is not null && OfficeArtPresets.Reads(shape.Preset))
                drawing = shape with { Adjust = OfficeArtPresets.Read(shape.Preset, box.Width, box.Height, adjust) };
            sheet.Drawings.Add(drawing with { Size = (box.Width, box.Height) }); // documents place pictures by it
        }
        return sheet;
    }

    internal static bool StartsWith(string path, ReadOnlySpan<byte> signature)
    {
        Span<byte> head = stackalloc byte[signature.Length];
        using var stream = File.OpenRead(path);
        return stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length && head.SequenceEqual(signature);
    }
}
