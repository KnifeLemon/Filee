// What an OpenDocument spreadsheet has for working with its cells, for another spreadsheet: filters and tables (the
// ranges of table:database-ranges), data validations (table:content-validations, named by the cells they are for) and
// defined names. Pivot tables, protection and macros are only counted.

using System.Globalization;
using System.Xml.Linq;

namespace Filee.Engines.Office.Sheets;

internal sealed class OdsSheetData
{
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";

    /// <summary>The name Calc gives the filter of a sheet that isn't a named range.</summary>
    internal const string Unnamed = "__Anonymous_Sheet_DB__";

    private readonly Workbook _book;
    private readonly XElement _spreadsheet;
    private readonly Dictionary<string, XElement> _validations = new(StringComparer.Ordinal);

    /// <summary>The cells of the table being read by the validation they name, in the order first seen.</summary>
    private readonly Dictionary<string, List<CellRange>> _cells = new(StringComparer.Ordinal);

    /// <summary>The last range of a validation over the same columns, which the next row's makes longer.</summary>
    private readonly Dictionary<(string Name, int Left, int Right), int> _open = [];

    private int _ranges;

    /// <param name="spreadsheet">office:spreadsheet.</param>
    public OdsSheetData(Workbook book, XElement spreadsheet)
    {
        (_book, _spreadsheet) = (book, spreadsheet);
        foreach (var validation in spreadsheet.Elements(Table + "content-validations").Elements(Table + "content-validation"))
        {
            if ((string?)validation.Attribute(Table + "name") is { } name)
                _validations.TryAdd(name, validation);
        }
        book.LeaveOut(SheetFilters.PivotsPart, spreadsheet.Elements(Table + "data-pilot-tables").Elements(Table + "data-pilot-table").Count());
        book.LeaveOut(SheetLosses.ExternalPart, spreadsheet.Elements(Table + "dde-links").Elements(Table + "dde-link").Count());
        book.LeaveOut(SheetLosses.HistoryPart, spreadsheet.Elements(Table + "tracked-changes").Count());
        book.LeaveOut(SheetLosses.ConnectionsPart, spreadsheet.Elements(Table + "database-ranges").Elements(Table + "database-range").Elements()
            .Count(e => e.Name == Table + "database-source-sql" || e.Name == Table + "database-source-table" || e.Name == Table + "database-source-query"));
        if ((string?)spreadsheet.Attribute(Table + "structure-protected") == "true")
            book.Protection = new BookProtection(Structure: true, Windows: false, SheetProtection.PasswordOfOds(book, spreadsheet));
    }

    /// <summary>Whether a file of the package is a macro: a module of Calc's own, or a script; the lists of the libraries are there without any too.</summary>
    public static bool IsMacro(string path) => path.StartsWith("Scripts/", StringComparison.Ordinal) && !path.EndsWith('/')
        || path.StartsWith("Basic/", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal) && !path.EndsWith("/script-lc.xml", StringComparison.Ordinal) && !path.EndsWith("/script-lb.xml", StringComparison.Ordinal);

    /// <summary>
    /// Whether a table is Calc's copy of a sheet of another workbook ("'file:///C:/prices.ods'#$Sheet1"), for the formulas
    /// that point there: it isn't a sheet of this one.
    /// </summary>
    public static bool IsCopyOfOther(XElement table) =>
        table.Element(Table + "table-source") is not null && ((string?)table.Attribute(Table + "name") ?? "").Contains("'#$", StringComparison.Ordinal);

    // ───────────────────────── Names ─────────────────────────

    /// <summary>The names of the workbook, or of one table.</summary>
    public void Names(XElement parent, Dictionary<string, string> names, HashSet<string> hidden)
    {
        foreach (var element in parent.Elements(Table + "named-expressions").Elements())
        {
            var range = element.Name == Table + "named-range";
            if (!range && element.Name != Table + "named-expression" || (string?)element.Attribute(Table + "name") is not { Length: > 0 } name)
                continue;
            var formula = range ? (string?)element.Attribute(Table + "cell-range-address") is { } cells ? OdsFormula.Reference(cells) : null
                : (string?)element.Attribute(Table + "expression") is { } expression ? OdsFormula.ToA1(expression)?.TrimStart('=') : null;
            if (formula is { Length: > 0 })
                names[name] = formula;
            // Relative references count from the name's own cell: only the first one means the same elsewhere.
            if (formula is not { Length: > 0 } || (string?)element.Attribute(Table + "base-cell-address") is { } from && !from.EndsWith(".$A$1", StringComparison.Ordinal) && !SheetNames.IsFixed(formula))
            {
                _book.LeaveOut(SheetNames.Part);
                hidden.Add(name);
            }
        }
    }

    // ───────────────────────── Validations ─────────────────────────

    /// <summary>Notes a run of cells of the table being read with the validation they name.</summary>
    public void Cells(string? name, int row, int rows, int column, int columns)
    {
        if (name is null || !_validations.ContainsKey(name))
            return;
        if (!_cells.TryGetValue(name, out var ranges))
            _cells[name] = ranges = [];
        var (bottom, right) = (Math.Min(row + rows - 1, SheetPagination.MaxRow), Math.Min(column + columns - 1, SheetPagination.MaxColumn));
        if (_open.TryGetValue((name, column, right), out var last) && ranges[last].Bottom + 1 == row)
        {
            ranges[last] = ranges[last] with { Bottom = bottom };
            return;
        }
        if (++_ranges > SheetValidations.MaxRanges)
        {
            if (_ranges == SheetValidations.MaxRanges + 1)
                _book.LeaveOut(SpreadsheetConverter.ValidationPart);
            return;
        }
        _open[(name, column, right)] = ranges.Count;
        ranges.Add(new CellRange(row, column, bottom, right));
    }

    /// <summary>Ends a table: its validations go onto the sheet.</summary>
    public void Finish(XElement table, Worksheet sheet)
    {
        foreach (var (name, ranges) in _cells)
        {
            if (ranges.Count > 0)
                SheetValidations.Add(_book, sheet, Validation(_validations[name], ranges));
        }
        _cells.Clear();
        _open.Clear();
        _ranges = 0;
        sheet.Protection = SheetProtection.OfOds(_book, table);
        _book.LeaveOut(SheetLosses.ExternalPart, table.Elements(Table + "table-source").Count() + table.Descendants(Table + "cell-range-source").Count());
        _book.LeaveOut(SheetLosses.ScenariosPart, table.Elements(Table + "scenario").Count());
    }

    private static SheetValidation? Validation(XElement element, List<CellRange> ranges)
    {
        if (SheetValidations.Parse((string?)element.Attribute(Table + "condition")) is not var (type, sign, first, second))
            return null;
        var from = SheetRules.Corner(ranges);
        if ((string?)element.Attribute(Table + "base-cell-address") is { } address && OdsFormula.Reference(address) is { } cell && CellRange.Parse(SheetLinks.SplitSheet(cell).Reference) is { } at)
            from = (at.Top, at.Left);
        var (help, error) = (element.Element(Table + "help-message"), element.Element(Table + "error-message"));
        static string? Title(XElement? message) => SheetValidations.Cut((string?)message?.Attribute(Table + "title"), SheetValidations.MaxTitle);
        static string? Words(XElement? message, int most) => message is null ? null : SheetValidations.Cut(string.Join('\n', message.Elements(Text + "p").Take(most).Select(p => p.Value)), most);
        return new SheetValidation(ranges, type, sign, first, second, from)
        {
            AllowBlank = (string?)element.Attribute(Table + "allow-empty-cell") != "false",
            Dropdown = (string?)element.Attribute(Table + "display-list") != "none",
            ShowPrompt = help is not null && (string?)help.Attribute(Table + "display") == "true",
            PromptTitle = Title(help),
            Prompt = Words(help, SheetValidations.MaxPrompt),
            ShowError = error is null ? element.Element(Table + "error-macro") is null : (string?)error.Attribute(Table + "display") == "true",
            ErrorTitle = Title(error),
            Error = Words(error, SheetValidations.MaxError),
            ErrorStyle = (string?)error?.Attribute(Table + "message-type") is { } style && Array.IndexOf(SheetValidations.ErrorStyles, style) >= 0 ? style : "stop",
        };
    }

    // ───────────────────────── Filters and tables ─────────────────────────

    /// <summary>The ranges with filter buttons or a name of their own, once all sheets are read.</summary>
    public void Filters()
    {
        var sheets = new Dictionary<string, Worksheet>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in _book.Sheets)
            sheets.TryAdd(sheet.Name, sheet);
        foreach (var element in _spreadsheet.Elements(Table + "database-ranges").Elements(Table + "database-range"))
        {
            var name = (string?)element.Attribute(Table + "name");
            var own = name is null || name.StartsWith(Unnamed, StringComparison.Ordinal);
            var buttons = (string?)element.Attribute(Table + "display-filter-buttons") == "true";
            // What a sheet was sorted or filtered by once stays in the file, without buttons.
            if (own && !buttons)
                continue;
            if ((string?)element.Attribute(Table + "target-range-address") is not { } address || OdsFormula.Reference(address) is not { } reference
                || SheetLinks.SplitSheet(reference) is not ({ } sheetName, var cells) || CellRange.Parse(cells) is not { } range || !SheetFilters.OnSheet(range)
                || !sheets.TryGetValue(sheetName, out var sheet) || own && sheet.Filter is not null)
            {
                _book.LeaveOut(own ? SheetFilters.Part : SheetFilters.TablesPart);
                continue;
            }
            var filter = buttons ? new SheetFilter(range, Columns(element.Element(Table + "filter"), range)) : null;
            if (own)
                sheet.Filter = filter;
            else
                sheet.DataTables.Add(new SheetDataTable(name, range, (string?)element.Attribute(Table + "contains-header") == "false" ? 0 : 1, 0) { Filter = filter });
        }
    }

    /// <summary>The criteria of a filter: one column's after the other, all of them needed. Anything else is counted.</summary>
    private List<FilterColumn> Columns(XElement? filter, CellRange range)
    {
        var columns = new List<FilterColumn>();
        if (filter is null)
            return columns;
        var list = filter.Elements().ToList();
        while (list is [var only] && only.Name == Table + "filter-and")
            list = [.. only.Elements()];
        // "This or that" of one column is one criterion; of several, none Excel has.
        var parts = list.Count > SheetFilters.MaxColumns ? [] : list.ConvertAll(e => (Conditions: e.Name == Table + "filter-or" ? e.Elements().ToList() : [e], Either: e.Name == Table + "filter-or"));
        var known = list.Count <= SheetFilters.MaxColumns && parts.TrueForAll(p => p.Conditions.Count is 1 or 2 && p.Conditions.TrueForAll(c => c.Name == Table + "filter-condition"));
        foreach (var group in known ? parts.GroupBy(p => Field(p.Conditions[0])) : [])
        {
            var conditions = group.SelectMany(p => p.Conditions).ToList();
            var both = !group.Any(p => p.Either);
            if (conditions.Count > 2 || !both && group.Count() > 1 || conditions.Exists(c => Field(c) != group.Key) || Column(group.Key, conditions, both) is not { } column)
                known = false;
            else if (SheetFilters.Checked(_book, column, range) is { } fine)
                columns.Add(fine);
        }
        if (known)
            return columns;
        _book.LeaveOut(SheetFilters.Part);
        return [];

        static int Field(XElement condition) => int.TryParse((string?)condition.Attribute(Table + "field-number"), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1;
    }

    private static FilterColumn? Column(int at, List<XElement> conditions, bool both)
    {
        var column = new FilterColumn(at) { Both = both && conditions.Count > 1 };
        var tests = new List<FilterTest>();
        foreach (var condition in conditions)
        {
            var value = (string?)condition.Attribute(Table + "value") ?? "";
            var number = (string?)condition.Attribute(Table + "data-type") == "number";
            var sign = (string?)condition.Attribute(Table + "operator") ?? "=";
            var items = condition.Elements(Table + "filter-set-item").Take(SheetFilters.MaxValues + 1).Select(i => (string?)i.Attribute(Table + "value") ?? "").ToList();
            if (conditions.Count == 1 && sign == "=" && (items.Count > 0 || !number))
            {
                items = items.Count > 0 ? items : [value];
                return column with { Values = [.. items.Where(i => i.Length > 0)], Blank = items.Contains("") };
            }
            if (conditions.Count == 1 && sign == "empty")
                return column with { Blank = true };
            if (conditions.Count == 1 && sign is "top values" or "bottom values" or "top percent" or "bottom percent")
            {
                return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var count)
                    ? column with { Top = new FilterTop(count, sign[0] == 'b', sign.EndsWith("percent", StringComparison.Ordinal), null) } : null;
            }
            var name = sign switch { "=" => "equal", "!=" => "notEqual", "<" => "lessThan", ">" => "greaterThan", "<=" => "lessThanOrEqual", ">=" => "greaterThanOrEqual", "!empty" => "notEqual", _ => null };
            // Excel takes * and ? in a text for any characters: "~" says they are meant.
            if (name is null || items.Count > 0 || !number && sign != "!empty" && value.IndexOfAny(['*', '?', '~']) >= 0)
                return null;
            tests.Add(new FilterTest(name, sign == "!empty" ? " " : value));
        }
        return column with { Tests = tests };
    }

    /// <summary>A column's criteria as table:filter-condition elements ("either" of two in a table:filter-or); null for ones OpenDocument can't say.</summary>
    public static string? Conditions(FilterColumn column)
    {
        string Condition(string sign, string value, bool number = false, string items = "") => string.Create(CultureInfo.InvariantCulture, $"<table:filter-condition table:field-number=\"{column.Column}\"{(number ? " table:data-type=\"number\"" : "")} table:value=\"{XlsxWriter.Escape(value)}\" table:operator=\"{sign}\"")
            + (items.Length > 0 ? ">" + items + "</table:filter-condition>" : "/>");
        if (column.Top is { } top)
            return Condition((top.Bottom ? "bottom " : "top ") + (top.Percent ? "percent" : "values"), SheetValidations.Text(top.Count));
        if (column.Values.Count > 0)
        {
            return column.Blank ? null : Condition("=", column.Values[0], items: column.Values.Count == 1 ? ""
                : string.Concat(column.Values.Select(v => $"<table:filter-set-item table:value=\"{XlsxWriter.Escape(v)}\"/>")));
        }
        if (column.Blank)
            return Condition("empty", "");
        var tests = new List<string>();
        foreach (var test in column.Tests)
        {
            var number = SheetFilters.IsNumber(test.Value);
            if (test is { Operator: "notEqual", Value: " " or "" })
                tests.Add(Condition("!empty", ""));
            else if (test.Value.Length == 0 || !number && test.Value.IndexOfAny(['*', '?', '~']) >= 0)
                return null; // any characters: nothing OpenDocument has without its settings
            else
                tests.Add(Condition(test.Operator switch { "equal" => "=", "notEqual" => "!=", "lessThan" => "&lt;", "greaterThan" => "&gt;", "lessThanOrEqual" => "&lt;=", _ => "&gt;=" }, test.Value, number));
        }
        return tests.Count == 2 && !column.Both ? $"<table:filter-or>{tests[0]}{tests[1]}</table:filter-or>" : string.Concat(tests);
    }
}
