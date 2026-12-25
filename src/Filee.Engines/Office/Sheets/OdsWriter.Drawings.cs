// The pictures, shapes and charts on the sheets of the ODS writer: each in the cell it starts in, as OpenDocument has
// them (ODF 1.3, 9.2), written by the writer of presentations (OdpWriter). One that moves and sizes with its cells
// names the cell it ends in; a group's members stand on their own. Charts follow the spreadsheet's cells when all they
// show comes from cells, else they keep a copy of the values.

using System.Globalization;
using Filee.Engines.Charts;
using Filee.Engines.Odf.Draw;

namespace Filee.Engines.Office.Sheets;

internal static partial class OdsWriter
{
    /// <summary>The objects of a sheet's cells: the elements, back to front, by the cell they are anchored to.</summary>
    /// <param name="cells">The cells of the charts written, by chart: what the writer asks for when it writes them.</param>
    /// <param name="names">The sheets' names in the file by the workbook's.</param>
    private static Dictionary<(int Row, int Column), string> Drawings(Workbook book, Worksheet sheet, string name, OdpWriter.ForSheets writer,
        Dictionary<Chart, IReadOnlyDictionary<ChartSeries, ChartCells>?> cells, IReadOnlyDictionary<string, string> names, int digit)
    {
        var result = new Dictionary<(int, int), string>();
        if (sheet.Drawings.Count == 0)
            return result;
        var places = new SheetDrawingPlaces(sheet, digit);
        for (var i = 0; i < sheet.Drawings.Count; i++)
        {
            var drawing = sheet.Drawings[i];
            var box = places.Of(drawing);
            // One Office can't show as a chart of OpenDocument is a picture of itself.
            if (drawing is SheetChart { Chart: var chart } own)
            {
                if (OdfChartWriter.Content(chart, (float)box.Width, (float)box.Height) is null)
                {
                    if (SheetSlides.Drawn(own, box) is { } picture)
                    {
                        drawing = picture;
                        book.LeaveOut(SheetCharts.PicturedPart);
                    }
                }
                else
                {
                    cells[chart] = ChartCellsOf(book, sheet, chart, names);
                }
            }
            var turned = drawing.Rotation != 0;
            var (row, column, x, y) = drawing.Part is null && !turned ? (drawing.Row, drawing.Column, drawing.OffsetX, drawing.OffsetY) : places.Cell(box.X, box.Y);
            var attributes = "";
            if (drawing.To is not null && !drawing.KeepsSize && !turned)
            {
                var (bottom, right, x2, y2) = drawing.Part is null ? drawing.To.Value : places.Cell(box.X + box.Width, box.Y + box.Height);
                attributes = string.Create(CultureInfo.InvariantCulture,
                    $" table:end-cell-address=\"{Escape(Address(SheetLinks.Quote(name) + ".", new CellRange(bottom, right, bottom, right)))}\" table:end-x=\"{x2:0.###}pt\" table:end-y=\"{y2:0.###}pt\"");
            }
            attributes += string.Create(CultureInfo.InvariantCulture, $" draw:z-index=\"{i}\"{(drawing.Hidden ? " draw:display=\"none\"" : drawing.NotPrinted ? " draw:display=\"screen\"" : "")}");
            if (SheetSlides.Shape(book, drawing, box with { X = x, Y = y }) is not { } shape || writer.Element(shape, attributes) is not { } element)
            {
                // A shape without fill, line and text shows nothing in the source either.
                if (drawing is not SheetShape { Fill: null, Line: null, Picture: null, Gradient: null, Text: null })
                    book.LeaveOut(drawing switch { SheetPicture => SpreadsheetConverter.PicturesPart, SheetChart => SpreadsheetConverter.ChartsPart, _ => SpreadsheetConverter.ShapesPart });
                continue;
            }
            result[(row, column)] = result.GetValueOrDefault((row, column)) + element;
        }
        return result;
    }

    /// <summary>The cells a chart's series come from, or null when the chart has to keep its values; what it loses is counted.</summary>
    private static Dictionary<ChartSeries, ChartCells>? ChartCellsOf(Workbook book, Worksheet sheet, Chart chart, IReadOnlyDictionary<string, string> names)
    {
        var series = chart.Plots.SelectMany(p => p.Series).ToList();
        if (series.Exists(s => s.Trendlines.Count > 0 || s.ErrorBars.Count > 0))
            book.LeaveOut(SheetCharts.DetailsPart);
        var cells = SheetCharts.Cells(book, sheet, chart, names, (target, range) => Address(SheetLinks.Quote(target) + ".", range, absolute: true));
        if (SheetCharts.Follows(chart, cells))
            return cells;
        if (series.Exists(s => s.Cells is not null))
            book.LeaveOut(SheetCharts.CopiedPart);
        return null;
    }
}
