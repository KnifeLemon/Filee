// The cells a chart's series come from, for spreadsheet → spreadsheet conversions: a chart that refers to cells of the
// workbook keeps following them in the output. ChartReader, OdfChartReader and BiffChartReader keep the references as
// formulas ('My sheet'!$B$2:$B$9); here each is looked up in the workbook that is written. What can't be looked up
// (another workbook's cells, several areas) stays the chart's own copy of the values, and is counted.

using Filee.Engines.Charts;

namespace Filee.Engines.Office.Sheets;

internal static class SheetCharts
{
    /// <summary>What <see cref="Workbook.LeaveOut"/> counts charts under that are written as pictures of themselves.</summary>
    public const string PicturedPart = "charts_pictured";

    /// <summary>What it counts charts under whose values are a copy instead of the workbook's cells.</summary>
    public const string CopiedPart = "charts_copied";

    /// <summary>What it counts charts under that lost trendlines or error bars.</summary>
    public const string DetailsPart = "chart_details";

    /// <summary>The series' references as they are written, each null where a part has none that holds.</summary>
    /// <param name="names">The sheets' names in the file by the workbook's.</param>
    /// <param name="write">A sheet's name in the file and cells as the format writes them.</param>
    public static Dictionary<ChartSeries, ChartCells> Cells(Workbook book, Worksheet sheet, Chart chart, IReadOnlyDictionary<string, string> names, Func<string, CellRange, string> write)
    {
        var result = new Dictionary<ChartSeries, ChartCells>(ReferenceEqualityComparer.Instance);
        string? Of(string? reference) => reference is not null && !reference.Contains(',', StringComparison.Ordinal)
            && SheetLinks.Place(book, sheet, reference, names) is var (target, range) ? write(target, range) : null;
        foreach (var series in chart.Plots.SelectMany(p => p.Series))
            result[series] = new ChartCells(Of(series.Cells?.Name), Of(series.Cells?.Categories), Of(series.Cells?.Values), Of(series.Cells?.X), Of(series.Cells?.Sizes));
        return result;
    }

    /// <summary>Whether a reference the source had is missing.</summary>
    public static bool Lost(IReadOnlyDictionary<ChartSeries, ChartCells> cells) => cells.Any(c => c.Key.Cells is { } own
        && (own.Name is not null && c.Value.Name is null || own.Categories is not null && c.Value.Categories is null || own.Values is not null && c.Value.Values is null
            || own.X is not null && c.Value.X is null || own.Sizes is not null && c.Value.Sizes is null));

    /// <summary>Whether everything the series show comes from cells, as a chart of OpenDocument has either all of it there or none.</summary>
    public static bool Follows(Chart chart, IReadOnlyDictionary<ChartSeries, ChartCells> cells) => chart.Plots.All(p => p.Series.All(s =>
        cells.TryGetValue(s, out var own) && own.Values is not null && (own.Name is not null || s.Name is null)
        && (own.Categories is not null || p.Kind is ChartKind.Scatter or ChartKind.Bubble || s.Categories is not { Count: > 0 })
        && (own.X is not null || s.XValues is null && p.Kind != ChartKind.Bubble) && (own.Sizes is not null || p.Kind != ChartKind.Bubble)));
}
