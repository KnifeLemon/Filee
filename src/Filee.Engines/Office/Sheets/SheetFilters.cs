// The filters and tables of sheets for spreadsheet → spreadsheet conversions. A filter is a range with buttons on its
// first row and what each column lets through: chosen texts, one or two comparisons, or the first ones by size. Kinds
// of criteria that aren't read (colours, icons, groups of dates, "this month") are counted; the rows they hide stay
// hidden. A table is a range with a name and, mostly, a filter; its look is in its cells already.

using System.Globalization;

namespace Filee.Engines.Office.Sheets;

/// <summary>A comparison of a column's cells.</summary>
/// <param name="Operator">As SpreadsheetML names it: "equal", "lessThan", "lessThanOrEqual", "notEqual", "greaterThanOrEqual", "greaterThan".</param>
/// <param name="Value">A number or a text, in which * and ? stand for any characters.</param>
internal sealed record FilterTest(string Operator, string Value);

/// <summary>The largest or smallest values of a column.</summary>
/// <param name="Limit">The value the last of them has, when the file says.</param>
internal sealed record FilterTop(double Count, bool Bottom, bool Percent, double? Limit);

/// <summary>What one column of a filter lets through.</summary>
/// <param name="Column">Counted from the filter's first column.</param>
internal sealed record FilterColumn(int Column)
{
    /// <summary>The texts chosen from the list, as the cells show them.</summary>
    public IReadOnlyList<string> Values { get; init; } = [];

    /// <summary>Empty cells are chosen from the list too.</summary>
    public bool Blank { get; init; }

    /// <summary>One or two comparisons.</summary>
    public IReadOnlyList<FilterTest> Tests { get; init; } = [];

    /// <summary>Both comparisons must hold; otherwise one of them.</summary>
    public bool Both { get; init; }

    public FilterTop? Top { get; init; }

    /// <summary>The column has no button.</summary>
    public bool NoButton { get; init; }

    /// <summary>Whether the column hides rows.</summary>
    public bool Filters => Values.Count > 0 || Blank || Tests.Count > 0 || Top is not null;
}

/// <param name="Range">With the row of the buttons.</param>
internal sealed record SheetFilter(CellRange Range, IReadOnlyList<FilterColumn> Columns);

/// <summary>A table: a range of a sheet with a name.</summary>
/// <param name="Range">With the rows of headers and totals.</param>
internal sealed record SheetDataTable(string? Name, CellRange Range, int HeaderRows, int TotalRows)
{
    public SheetFilter? Filter { get; init; }

    /// <summary>The source had a style for it, whose looks its cells have now.</summary>
    public bool Styled { get; init; }
}

internal static class SheetFilters
{
    /// <summary>What <see cref="Workbook.LeaveOut"/> counts filters, and criteria of columns, under.</summary>
    public const string Part = "filters";

    /// <summary>What <see cref="Workbook.LeaveOut"/> counts tables under whose cells stay but that are no table any more.</summary>
    public const string TablesPart = "tables";

    /// <summary>What <see cref="Workbook.LeaveOut"/> counts pivot tables under: their cells stay.</summary>
    public const string PivotsPart = "pivots";

    /// <summary>Texts chosen in one column at most (Excel's limit).</summary>
    public const int MaxValues = 10_000;

    /// <summary>Columns with criteria in one filter at most.</summary>
    public const int MaxColumns = 1_024;

    /// <summary>Tables of one sheet at most: each is compared with the others.</summary>
    private const int MaxTables = 2_000;

    public static readonly string[] Operators = ["lessThan", "equal", "lessThanOrEqual", "greaterThan", "notEqual", "greaterThanOrEqual"];

    /// <summary>A column's criteria, or null (and counted) for ones that make no sense or are too many.</summary>
    public static FilterColumn? Checked(Workbook book, FilterColumn column, CellRange range)
    {
        if (column.Column >= 0 && column.Column <= range.Right - range.Left && column.Values.Count <= MaxValues && column.Tests.Count <= 2
            && column.Values.All(v => v.Length is > 0 and <= 255) && column.Tests.All(t => t.Value.Length <= 255 && Array.IndexOf(Operators, t.Operator) >= 0)
            && column.Top is null or { Count: >= 1 and <= 500 })
            return column;
        book.LeaveOut(Part);
        return null;
    }

    /// <summary>A table's range without its totals, which stay under it as cells: filters and sorting leave them alone then.</summary>
    public static CellRange Body(SheetDataTable table) => table.Range with { Bottom = table.Range.Bottom - table.TotalRows };

    public static bool IsNumber(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value);

    /// <summary>The sheet's filter when it can be written: it lies on the sheet, has rows and meets none of the tables.</summary>
    public static SheetFilter? Of(Workbook book, Worksheet sheet, IEnumerable<SheetDataTable> tables)
    {
        if (sheet.Filter is not { } filter)
            return null;
        if (OnSheet(filter.Range) && !tables.Any(t => t.Range.Overlaps(filter.Range)))
            return filter;
        book.LeaveOut(Part);
        return null;
    }

    public static bool OnSheet(CellRange range) => range.Top >= 0 && range.Left >= 0 && range.Bottom >= range.Top && range.Right >= range.Left
        && range.Bottom <= SheetPagination.MaxRow && range.Right <= SheetPagination.MaxColumn;

    /// <summary>
    /// The tables of a sheet that can be tables again: on the sheet, with a row of data, apart from each other and from
    /// merged cells. The others are counted.
    /// </summary>
    /// <param name="fits">What the output asks of them besides.</param>
    public static List<SheetDataTable> Tables(Workbook book, Worksheet sheet, Func<SheetDataTable, bool> fits)
    {
        var tables = new List<SheetDataTable>();
        foreach (var table in sheet.DataTables)
        {
            var body = Body(table);
            if (tables.Count < MaxTables && OnSheet(table.Range) && body.Bottom - body.Top >= table.HeaderRows && !tables.Exists(t => t.Range.Overlaps(table.Range))
                && !sheet.Merges.Exists(m => m.Overlaps(table.Range)) && fits(table))
                tables.Add(table);
            else
                book.LeaveOut(TablesPart);
        }
        return tables;
    }

    /// <summary>A table's name when it may have it, or the first free "Table1".</summary>
    /// <param name="used">The names and tables of the workbook so far; gets this one.</param>
    public static string Name(SheetDataTable table, HashSet<string> used, bool ods)
    {
        if (table.Name is { } own && SheetNames.IsValid(own, ods) && used.Add(own))
            return own;
        for (var i = 1; ; i++)
        {
            var name = "Table" + i.ToString(CultureInfo.InvariantCulture);
            if (used.Add(name))
                return name;
        }
    }
}
