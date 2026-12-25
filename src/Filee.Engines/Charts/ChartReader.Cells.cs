// References of a chart part without a cache. Excel, Word and PowerPoint save the values a chart shows beside each
// reference; programs that write workbooks often leave them out, and Excel then fills the chart from the cells when it
// opens the file. Here the workbook's reader does: it reads the chart again with its cells once all sheets are read
// (XlsxDrawing.FillCharts). The cells count against MaxPoints as cached points do, blank ones too.

using System.Xml.Linq;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Charts;

/// <summary>The cells a reference of a chart names; null when the workbook doesn't have them.</summary>
/// <param name="formula">The reference ("'My sheet'!$B$2:$B$9").</param>
/// <param name="visibleOnly">Hidden rows and columns are left out (c:plotVisOnly).</param>
/// <param name="most">Cells the chart may still take; a larger area is refused.</param>
internal delegate ChartCellArea? ChartCellLookup(string formula, bool visibleOnly, int most);

/// <summary>An area of cells row by row, blank ones null.</summary>
internal sealed record ChartCellArea(int Rows, int Columns, IReadOnlyList<SheetCell?> Cells)
{
    public SheetCell? At(int row, int column) => Cells[row * Columns + column];
}

internal sealed partial class ChartReader
{
    private ChartCellLookup? _cells;
    private bool _visibleOnly;
    private readonly HashSet<string> _uncached = new(StringComparer.Ordinal);

    /// <summary>
    /// The cells of a reference that has no cached point, when the workbook's cells are known; null for one with a
    /// cache. Without the cells it is noted, so that the chart is read again with them.
    /// </summary>
    private ChartCellArea? Uncached(XElement? reference)
    {
        if ((string?)reference?.Element(C + "f") is not { Length: > 0 and <= 1024 } formula || reference!.Descendants(C + "pt").Any())
            return null;
        if (_cells is null)
        {
            _uncached.Add(formula);
            return null;
        }
        if (_cells(formula, _visibleOnly, MaxPoints - _points) is not { } area)
            return null;
        _points += area.Cells.Count;
        return area;
    }

    private static string? Shown(SheetCell? cell) => cell is { Text.Length: > 0 } ? Cut(cell.Text) : null;

    private static string? FirstText(ChartCellArea area) => area.Cells.Select(Shown).FirstOrDefault(text => text is not null);

    /// <summary>The numbers of an area; text counts as 0 as in Excel, errors and empty cells are blanks.</summary>
    private static IReadOnlyList<double?> Numbers(ChartCellArea area, out string? format, bool along)
    {
        format = area.Cells.FirstOrDefault(cell => cell?.Value is not null)?.NumberFormat is { } code && !NumberFormatter.IsGeneral(code) ? code : null;
        if (along && area.Cells.Any(IsText))
            return [.. Enumerable.Range(1, area.Cells.Count).Select(place => (double?)place)];
        return [.. area.Cells.Select(cell => cell is null or { IsError: true } ? null
            : cell.Value is { } value ? double.IsFinite(value) ? Math.Clamp(value, -MaxValue, MaxValue) : null
            : IsText(cell) ? 0d : (double?)null)];
    }

    private static bool IsText(SheetCell? cell) => cell is { Value: null, IsError: false, Text.Length: > 0 };

    /// <summary>
    /// The category labels of an area: a line of cells, or several levels side by side (the innermost next to the
    /// values: the last column, or the last row of an area wider than it is high).
    /// </summary>
    private static (IReadOnlyList<string?>? Inner, IReadOnlyList<IReadOnlyList<string?>>? Outer) Labels(ChartCellArea area)
    {
        if (area.Rows == 1 || area.Columns == 1)
            return ([.. area.Cells.Select(Shown)], null);
        var down = area.Rows >= area.Columns;
        var (levels, count) = down ? (area.Columns, area.Rows) : (area.Rows, area.Columns);
        List<IReadOnlyList<string?>> all = [.. Enumerable.Range(0, Math.Min(levels, MaxLevels)).Select(level => (IReadOnlyList<string?>)
            [.. Enumerable.Range(0, count).Select(i => Shown(down ? area.At(i, levels - 1 - level) : area.At(levels - 1 - level, i)))])];
        return (all[0], all[1..]);
    }
}
