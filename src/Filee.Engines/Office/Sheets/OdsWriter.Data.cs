// What an ODS table has for working with its cells: the ranges with filter buttons and the named ones (database
// ranges), data validations (the cells name theirs), and defined names.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static partial class OdsWriter
{
    /// <summary>table:named-expressions of the workbook (<paramref name="sheet"/> null) or a table, or "".</summary>
    /// <param name="first">The first sheet's name in the file: the cell expressions count from is on it.</param>
    private static string Names(List<SheetNames.Written> names, int? sheet, string first)
    {
        var sb = new StringBuilder();
        var from = Escape("$" + SheetLinks.Quote(first) + ".$A$1");
        foreach (var name in names.Where(n => n.Sheet == sheet))
        {
            // One place in brackets is a range, anything else an expression.
            var text = name.Formula;
            var range = text.Length > 2 && text[0] == '[' && text.IndexOf(']', StringComparison.Ordinal) == text.Length - 1;
            sb.Append(range ? "<table:named-range" : "<table:named-expression").Append(" table:name=\"").Append(Escape(name.Name)).Append("\" table:base-cell-address=\"").Append(from)
                .Append(range ? "\" table:cell-range-address=\"" : "\" table:expression=\"of:=").Append(Escape(range ? text[1..^1] : text)).Append("\"/>");
        }
        return sb.Length == 0 ? "" : $"<table:named-expressions>{sb}</table:named-expressions>";
    }

    /// <summary>
    /// The filter and the tables of a sheet as database ranges, and the rows a filter hides, which Calc tells from those
    /// hidden by hand.
    /// </summary>
    /// <param name="name">The sheet's name in the file.</param>
    /// <param name="used">The names of the workbook; gets the tables'.</param>
    private static HashSet<int> DatabaseRanges(StringBuilder sb, Workbook book, Worksheet sheet, string name, int index, HashSet<string> used)
    {
        var filtered = new HashSet<int>();
        if (sheet.Filter is null && sheet.DataTables.Count == 0)
            return filtered;
        var prefix = SheetLinks.Quote(name) + ".";
        var tables = SheetFilters.Tables(book, sheet, _ => true);
        foreach (var table in tables)
            Range(SheetFilters.Name(table, used, ods: true), SheetFilters.Body(table), table.HeaderRows > 0, table.Filter);
        if (SheetFilters.Of(book, sheet, tables) is { } filter)
            Range(OdsSheetData.Unnamed + index.ToString(CultureInfo.InvariantCulture), filter.Range, true, filter);
        return filtered;

        void Range(string own, CellRange range, bool header, SheetFilter? filter)
        {
            sb.Append("<table:database-range table:name=\"").Append(Escape(own)).Append("\" table:target-range-address=\"").Append(Escape(prefix + SheetComments.CellName(range.Top, range.Left) + ":" + prefix + SheetComments.CellName(range.Bottom, range.Right))).Append('"')
                .Append(header ? "" : " table:contains-header=\"false\"").Append(filter is null ? "" : " table:display-filter-buttons=\"true\"");
            var conditions = new List<string>();
            foreach (var column in filter?.Columns.Where(c => c.Filters).DistinctBy(c => c.Column).OrderBy(c => c.Column) ?? Enumerable.Empty<FilterColumn>())
            {
                if (OdsSheetData.Conditions(column) is { } condition && filter!.Range.Left == range.Left)
                    conditions.Add(condition);
                else
                    book.LeaveOut(SheetFilters.Part);
            }
            if (conditions.Count == 0)
            {
                sb.Append("/>");
                return;
            }
            // Each column's conditions hold together.
            var all = string.Concat(conditions);
            var several = conditions.Count > 1 || all.Split("<table:filter-condition ").Length > 2 && !all.StartsWith("<table:filter-or>", StringComparison.Ordinal);
            sb.Append("><table:filter>").Append(several ? "<table:filter-and>" : "").Append(all).Append(several ? "</table:filter-and>" : "").Append("</table:filter></table:database-range>");
            filtered.UnionWith(sheet.HiddenRows.Where(r => r > range.Top && r <= range.Bottom));
        }
    }

    /// <summary>The validations of a sheet: their elements go to <paramref name="sb"/>, their names to the cells.</summary>
    /// <param name="number">Counts the validations of the workbook, which they are named by.</param>
    private static Validated? Validations(StringBuilder sb, Workbook book, Worksheet sheet, string name, SheetFormulas formulas, ref int number)
    {
        if (sheet.Validations.Count == 0)
            return null;
        var cells = new List<(CellRange Range, string Name)>();
        foreach (var validation in SheetValidations.Written(book, sheet.Validations, formulas, ods: true))
        {
            var own = "val" + (++number).ToString(CultureInfo.InvariantCulture);
            var condition = SheetValidations.Condition(validation);
            sb.Append(CultureInfo.InvariantCulture, $"<table:content-validation table:name=\"{own}\"").Append(condition.Length == 0 ? "" : " table:condition=\"of:" + Escape(condition) + '"')
                .Append(validation.AllowBlank ? " table:allow-empty-cell=\"true\"" : " table:allow-empty-cell=\"false\"").Append(validation.Dropdown ? "" : " table:display-list=\"none\"")
                .Append(" table:base-cell-address=\"").Append(Escape(SheetLinks.Quote(name) + "." + SheetComments.CellName(validation.From.Row, validation.From.Column))).Append("\">");
            if (validation.Prompt is not null || validation.PromptTitle is not null)
                Message("help-message", validation.ShowPrompt, "", validation.PromptTitle, validation.Prompt);
            Message("error-message", validation.ShowError, $" table:message-type=\"{validation.ErrorStyle}\"", validation.ErrorTitle, validation.Error);
            sb.Append("</table:content-validation>");
            cells.AddRange(validation.Ranges.Select(r => (r, own)));
        }
        return cells.Count == 0 ? null : new Validated(cells);

        void Message(string element, bool shown, string kind, string? title, string? text)
        {
            sb.Append("<table:").Append(element).Append(title is null ? "" : $" table:title=\"{Escape(title)}\"").Append(" table:display=\"").Append(shown ? "true" : "false").Append('"').Append(kind);
            sb.Append(text is null ? "/>" : ">" + string.Concat(text.Split('\n').Select(line => $"<text:p>{Escape(line.TrimEnd('\r'))}</text:p>")) + $"</table:{element}>");
        }
    }

    /// <summary>Which validation the cells of a sheet have, asked row by row from the top.</summary>
    private sealed class Validated
    {
        private readonly List<(CellRange Range, string Name)> _ranges;
        private readonly int[] _edges;
        private readonly List<(CellRange Range, string Name)> _here = [];
        private int _next;
        private int _edge;

        /// <summary>The runs of cells with a validation in the rows asked for last, from the left.</summary>
        private readonly List<(int Left, int Right, string Name)> _runs = [];

        /// <summary>The first row for which <see cref="_runs"/> no longer hold.</summary>
        private int _end;

        public Validated(List<(CellRange Range, string Name)> ranges)
        {
            _ranges = [.. ranges.OrderBy(r => r.Range.Top)];
            _edges = [.. ranges.SelectMany(r => (int[])[r.Range.Top, r.Range.Bottom + 1]).Distinct().Order()];
            Bottom = ranges.Max(r => r.Range.Bottom);
            Right = ranges.Max(r => r.Range.Right);
        }

        public int Bottom { get; }
        public int Right { get; }

        /// <summary>Goes on to a row, not above the last one; gives the first row after it with other validations.</summary>
        public int Row(int row)
        {
            if (row < _end)
                return _end;
            while (_edge < _edges.Length && _edges[_edge] <= row)
                _edge++;
            _end = _edge < _edges.Length ? _edges[_edge] : int.MaxValue;
            _here.RemoveAll(r => r.Range.Bottom < row);
            for (; _next < _ranges.Count && _ranges[_next].Range.Top <= row; _next++)
            {
                if (_ranges[_next].Range.Bottom >= row)
                    _here.Add(_ranges[_next]);
            }
            _runs.Clear();
            var from = 0;
            foreach (var (range, name) in _here.OrderBy(r => r.Range.Left))
            {
                // Validations don't overlap in Excel: the first one stays.
                if (range.Right < from)
                    continue;
                _runs.Add((Math.Max(range.Left, from), range.Right, name));
                from = range.Right + 1;
            }
            return _end;
        }

        /// <summary>The attribute of a cell of the row, and the first column after it with another one.</summary>
        public (string Attribute, int End) At(int column)
        {
            var (low, high) = (0, _runs.Count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_runs[middle].Right < column)
                    low = middle + 1;
                else
                    high = middle;
            }
            if (low == _runs.Count)
                return ("", int.MaxValue);
            var (left, right, name) = _runs[low];
            return column < left ? ("", left) : ($" table:content-validation-name=\"{name}\"", right + 1);
        }
    }

    /// <summary>Empty cells of a row, from its first one to <paramref name="right"/>.</summary>
    private static void EmptyCells(StringBuilder sb, Validated? validated, int right)
    {
        for (var c = 0; c <= right;)
        {
            var (attribute, end) = validated?.At(c) ?? ("", int.MaxValue);
            var count = Math.Min(end, right + 1) - c;
            sb.Append("<table:table-cell").Append(attribute).Append(Repeated("columns", count)).Append("/>");
            c += count;
        }
    }

    /// <summary>The heights of a sheet's rows: their own, or the ones their content needs, as Excel measures them.</summary>
    private sealed class FittedRows(Workbook book, Worksheet sheet, SheetFonts fonts, PixelMetrics defaultFont)
    {
        private readonly double _standard = SheetRowHeights.Standard(sheet, defaultFont);

        /// <summary>The height of one line by its cell's style.</summary>
        private readonly Dictionary<CellStyle, double> _lines = new(ReferenceEqualityComparer.Instance);

        /// <summary>The style asked for last, and its line, or 0 when its text wraps or is turned: neighbours mostly look alike.</summary>
        private CellStyle? _last;
        private double _lastLine;

        /// <param name="merged">Whether the cell of a column is merged with others: such cells don't count.</param>
        /// <param name="width">The width of a column in points.</param>
        public (double Points, bool Own) Of(int row, bool empty, Func<int, bool> merged, Func<int, double> width)
        {
            if (sheet.RowHeights.TryGetValue(row, out var own))
                return (own, true);
            if (sheet.AutoRowHeights.TryGetValue(row, out var stored) && stored > 0)
                return (stored, false);
            var height = _standard;
            if (!empty && sheet.Rows.TryGetValue(row, out var cells))
            {
                foreach (var (column, cell) in cells)
                {
                    if (cell.Text.Length > 0 && Needed(cell, column, width) is var needed && needed > height && !merged(column))
                        height = needed;
                }
            }
            return (SheetRowHeights.Shown(height), false);
        }

        private double Needed(SheetCell cell, int column, Func<int, double> width)
        {
            var style = cell.Style;
            if (cell.Runs is null && !ReferenceEquals(style, _last))
            {
                (_last, _lastLine) = (style, 0);
                if (style.Rotation == 0 && !CellText.Wraps(style) && !_lines.TryGetValue(style, out _lastLine))
                    _lines[style] = _lastLine = SheetRowHeights.CellHeight(book, cell, 0, fonts);
            }
            return cell.Runs is null && _lastLine > 0 ? _lastLine : SheetRowHeights.CellHeight(book, cell, width(column), fonts);
        }
    }
}
