// XLS (Excel 97–2003, BIFF8, also .xlt and the older BIFF2–5) → Workbook without Excel or LibreOffice: the binary
// records are read by ExcelDataReader (MIT), values are formatted with the same number formats as XLSX
// (NumberFormatter), plus merged cells, column widths, row heights, hidden rows / columns / sheets and alignment.
// Fonts, fills, borders and the full alignment (BIFF8), widths, heights and the page setup come from the BIFF records
// themselves (XlsLayout), which ExcelDataReader doesn't expose, and so are the charts (embedded ones and chart sheets,
// BiffChartReader).

using System.Text;
using ExcelDataReader;
using ExcelDataReader.Exceptions;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Office.Sheets;

internal static class XlsReader
{
    /// <summary>Most non-empty cells a workbook may hold, matching <see cref="OdsReader"/>.</summary>
    internal const long MaxCells = 10_000_000;

    /// <summary>Total cell text characters across the workbook, matching <see cref="OdsReader"/>.</summary>
    internal const long MaxTextCharacters = BoundedXml.MaxPartBytes;

    /// <summary>Reads every visible sheet of <paramref name="path"/>.</summary>
    public static Workbook Read(string path) => Read(path, MaxCells, MaxTextCharacters);

    /// <summary>Reads every visible sheet of <paramref name="path"/> with explicit cell and text budgets.</summary>
    internal static Workbook Read(string path, long maxCells, long maxTextCharacters)
    {
        // Web apps often save XLSX with an .xls name; the XLSX reader keeps more of such files (fonts, fills).
        if (StartsWith(path, "PK"u8))
            return XlsxReader.Read(path);

        // BIFF5 and older store text in the workbook's ANSI code page (cp1252, cp949, ...).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = ExcelReaderFactory.CreateReader(stream);
            var formatter = new NumberFormatter(); // ExcelDataReader already turns 1904-based dates into DateTime
            var layout = XlsLayout.Read(path);
            var book = new Workbook();
            if (layout?.DefaultFontName is { } fontName)
                book.DefaultFontName = fontName;
            if (layout?.DefaultFontSize is { } fontSize)
                book.DefaultFontSize = fontSize;
            var cellsLeft = maxCells;
            var textLeft = maxTextCharacters;
            var index = 0;
            var shown = new List<int>(); // visible worksheets before each worksheet, and in all at the end
            do
            {
                shown.Add(book.Sheets.Count);
                if (reader.VisibleState is null or "visible")
                    book.Sheets.Add(ReadSheet(reader, formatter, layout?.Sheets.ElementAtOrDefault(index), layout?.Styles ?? [],
                        ref cellsLeft, maxCells, ref textLeft, maxTextCharacters));
                index++;
            }
            while (reader.NextResult());
            shown.Add(book.Sheets.Count);
            // Chart sheets print between the worksheets around them.
            foreach (var chartSheet in layout?.ChartSheets ?? [])
            {
                if (chartSheet.Visible && chartSheet.Chart is { } chart)
                {
                    book.ChartSheets.Add((shown[Math.Min(chartSheet.WorksheetsBefore, shown.Count - 1)], new Worksheet(chartSheet.Name.Length > 0 ? chartSheet.Name : "Chart")
                    {
                        PageSetup = chartSheet.Layout.PageSetup,
                        Chart = chart,
                    }));
                }
            }
            return book;
        }
        catch (InvalidPasswordException)
        {
            throw new InvalidDataException("The workbook is protected with a password (encrypted). Remove the password in Excel and convert it again.");
        }
        catch (HeaderException)
        {
            throw new InvalidDataException(StartsWith(path, "<"u8) || StartsWith(path, [0xEF, 0xBB, 0xBF, (byte)'<'])
                ? "The file is not an Excel 97–2003 workbook but a web page or XML file saved with an .xls name. Open it in Excel and save it as XLSX."
                : "The file is not an Excel 97–2003 workbook.");
        }
        // ExcelDataReader reads past the end of short or damaged records and sector tables with indexes it doesn't check.
        catch (Exception ex) when (ex is ExcelReaderException or NotSupportedException or EndOfStreamException or ArgumentException
            or IndexOutOfRangeException or OverflowException or InvalidCastException)
        {
            throw new InvalidDataException("The Excel 97–2003 workbook could not be read: " + ex.Message, ex);
        }
    }

    /// <param name="layout">Widths, heights, cell formats and the page setup from the BIFF records; null to use what ExcelDataReader reports.</param>
    /// <param name="styles">Cell formats by XF index (BIFF8).</param>
    /// <param name="cellsLeft">Non-empty cells the workbook may still hold (of <paramref name="maxCells"/>).</param>
    /// <param name="textLeft">Cell text characters the workbook may still hold (of <paramref name="maxTextCharacters"/>).</param>
    private static Worksheet ReadSheet(IExcelDataReader reader, NumberFormatter formatter, XlsLayout.Sheet? layout, List<CellStyle> styles,
        ref long cellsLeft, long maxCells, ref long textLeft, long maxTextCharacters)
    {
        var sheet = new Worksheet(string.IsNullOrEmpty(reader.Name) ? "Sheet" : reader.Name);
        var heights = new Dictionary<int, double>();
        var row = -1;
        while (reader.Read())
        {
            row++;
            heights[row] = reader.RowHeight;
            for (var c = 0; c < reader.FieldCount; c++)
            {
                var style = layout is not null && layout.Cells.TryGetValue((row, c), out var xf) && xf < styles.Count ? styles[xf] : null;
                if (Cell(reader, c, formatter, style) is { HasContent: true } cell)
                {
                    if (--cellsLeft < 0)
                        throw new ConversionRefusedException("error.document_too_large", $"{sheet.Name}: over {maxCells:N0} cells");
                    textLeft -= cell.Text.Length;
                    if (textLeft < 0)
                        throw new ConversionRefusedException("error.document_too_large", $"the cell text is over {maxTextCharacters:N0} characters");
                    sheet.Set(row, c, cell);
                }
            }
        }

        if (layout is not null)
        {
            // Blank cells with a fill or borders (ExcelDataReader returns no value for them).
            foreach (var ((r, c), xf) in layout.Cells)
            {
                if (xf < styles.Count && sheet.Get(r, c) is null && styles[xf] is { } blank && (blank.Fill is not null || blank.HasBorders))
                    sheet.Set(r, c, new SheetCell("", blank));
            }
            sheet.PageSetup = layout.PageSetup;
            sheet.Drawings.AddRange(layout.Charts);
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
            if (layout.DefaultColumnWidth is { } standard and > 0)
            {
                sheet.DefaultColumnWidth = standard;
                sheet.HasDefaultColumnWidth = true;
            }
            foreach (var (c, (width, hidden)) in layout.Columns)
            {
                if (hidden)
                    sheet.HiddenColumns.Add(c);
                else
                    sheet.ColumnWidths[c] = width;
            }
            foreach (var (r, (points, custom, hidden)) in layout.Rows)
            {
                if (hidden)
                    sheet.HiddenRows.Add(r);
                else if (custom)
                    sheet.RowHeights[r] = points;
                else if (points > 0)
                    sheet.AutoRowHeights[r] = points;
            }
        }
        else
        {
            // ExcelDataReader reports hidden rows with height 0 and every other row's height, custom or not: keep
            // the heights unlike the sheet's usual row height.
            var usual = heights.Values.Where(h => h > 0).GroupBy(h => h).MaxBy(g => g.Count())?.Key;
            foreach (var (r, height) in heights)
            {
                if (height <= 0)
                    sheet.HiddenRows.Add(r);
                else if (height != usual)
                    sheet.RowHeights[r] = height;
            }
            // Hidden columns report width 0; columns without a width report Excel's standard width.
            for (var c = 0; c < reader.FieldCount; c++)
            {
                var width = reader.GetColumnWidth(c);
                if (width <= 0)
                    sheet.HiddenColumns.Add(c);
                else if (Math.Abs(width - Worksheet.StandardColumnWidth) > 0.005)
                    sheet.ColumnWidths[c] = width;
            }
        }

        // ExcelDataReader reads the merged rows as signed 16-bit numbers: rows past 32,767 come out negative.
        static int Row(int row) => row < 0 ? row + 65_536 : row;
        foreach (var merge in reader.MergeCells ?? [])
        {
            var (top, bottom) = (Row(merge.FromRow), Row(merge.ToRow));
            if (bottom > top || merge.ToColumn > merge.FromColumn)
                sheet.Merges.Add(new CellRange(top, merge.FromColumn, bottom, merge.ToColumn));
        }
        return sheet;
    }

    /// <param name="own">The cell's format from its XF record, when the BIFF records were read.</param>
    private static SheetCell? Cell(IExcelDataReader reader, int column, NumberFormatter formatter, CellStyle? own)
    {
        var value = reader.GetValue(column);
        var style = own ?? Style(reader.GetCellStyle(column));
        if (reader.GetCellError(column) is { } error)
            return new SheetCell(ErrorText(error), style) { IsError = true };

        double number;
        switch (value)
        {
            case null:
                return null; // blank cells: their fills and borders are not available
            case string text:
                return new SheetCell(text, style);
            case bool on:
                return new SheetCell(on ? "TRUE" : "FALSE", style) { Value = on ? 1 : 0, IsBoolean = true };
            case DateTime date:
                number = NumberFormatter.ToSerial(date);
                break;
            case TimeSpan duration:
                number = duration.TotalDays;
                break;
            default:
                number = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
                break;
        }

        // Built-in formats the XLSX reader knows (dates in ISO order, East Asian ids by locale) look the same from
        // XLS; ExcelDataReader's string is used for the workbook's own formats and other localized built-ins.
        var index = reader.GetNumberFormatIndex(column);
        var format = formatter.BuiltIn(index) ?? reader.GetNumberFormatString(column);
        return new SheetCell(formatter.Format(number, format), style, IsNumber: true)
        {
            Value = number,
            NumberFormat = NumberFormatter.IsGeneral(format) ? null : format,
        };
    }

    private static CellStyle Style(ExcelDataReader.CellStyle? style)
    {
        if (style is null)
            return CellStyle.Default;
        var align = style.HorizontalAlignment switch
        {
            HorizontalAlignment.Left or HorizontalAlignment.Filled or HorizontalAlignment.Justified or HorizontalAlignment.Distributed => CellAlign.Left,
            HorizontalAlignment.Center or HorizontalAlignment.Centered or HorizontalAlignment.CenteredAcrossSelection => CellAlign.Center,
            HorizontalAlignment.Right => CellAlign.Right,
            _ => CellAlign.General,
        };
        var vertical = style.VerticalAlignment switch
        {
            VerticalAlignment.Top => CellVerticalAlign.Top,
            VerticalAlignment.Center or VerticalAlignment.Justify or VerticalAlignment.Distributed => CellVerticalAlign.Center,
            _ => CellVerticalAlign.Bottom,
        };
        return align == CellAlign.General && vertical == CellVerticalAlign.Bottom
            ? CellStyle.Default
            : CellStyle.Default with { Align = align, VerticalAlign = vertical };
    }

    private static string ErrorText(CellError error) => error switch
    {
        CellError.NULL => "#NULL!",
        CellError.DIV0 => "#DIV/0!",
        CellError.VALUE => "#VALUE!",
        CellError.REF => "#REF!",
        CellError.NAME => "#NAME?",
        CellError.NUM => "#NUM!",
        CellError.NA => "#N/A",
        _ => "#GETTING_DATA",
    };

    internal static bool StartsWith(string path, ReadOnlySpan<byte> signature)
    {
        Span<byte> head = stackalloc byte[signature.Length];
        using var stream = File.OpenRead(path);
        return stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length && head.SequenceEqual(signature);
    }
}
