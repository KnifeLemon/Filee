// What an XLSX sheet has for working with its cells: the filter, tables (parts of their own, without a style: their
// looks are in the cells), data validations, and the workbook's defined names.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static partial class XlsxWriter
{
    /// <summary>A sheet's table with the name it is written with.</summary>
    private sealed record Table(SheetDataTable Of, string Name);

    /// <summary>
    /// The tables of a sheet that Excel takes as such: their header cells are texts, all different, which the columns
    /// are named by.
    /// </summary>
    /// <param name="used">The names of the workbook; gets the tables'.</param>
    private static List<Table> Tables(Workbook book, Worksheet sheet, HashSet<string> used)
    {
        if (sheet.DataTables.Count == 0)
            return [];
        var arrays = sheet.Formulas.Values.Where(f => f.Array is not null).Select(f => f.Array!.Value).Where(a => a.Top != a.Bottom || a.Left != a.Right).ToList();
        return SheetFilters.Tables(book, sheet, table => table.HeaderRows == 1 && Headers(sheet, table.Range) is { } headers
                && headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() == headers.Count && !arrays.Exists(a => a.Overlaps(table.Range)))
            .ConvertAll(table => new Table(table, SheetFilters.Name(table, used, ods: false)));
    }

    /// <summary>The texts of a table's first row, or null when one isn't a text a column can be named by.</summary>
    private static List<string>? Headers(Worksheet sheet, CellRange range)
    {
        var headers = new List<string>();
        for (var column = range.Left; column <= range.Right; column++)
        {
            if (sheet.Get(range.Top, column) is not { Value: null, IsNumber: false, IsBoolean: false, IsError: false, Picture: null, Text: { Length: > 0 and <= 255 } text }
                || sheet.Formulas.ContainsKey((range.Top, column)) || text.Any(char.IsControl) || text.Contains("_x", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(text))
                return null;
            headers.Add(text);
        }
        return headers;
    }

    /// <summary>A table's part.</summary>
    /// <param name="id">Its number in the workbook, from 1.</param>
    private static string TablePart(Workbook book, Worksheet sheet, Table table, int id)
    {
        var range = SheetFilters.Body(table.Of);
        var columns = string.Concat(Headers(sheet, range)!.Select((name, i) => $"<tableColumn id=\"{(i + 1).ToString(CultureInfo.InvariantCulture)}\" name=\"{Escape(name)}\"/>"));
        // The filter has the table's columns; one that says otherwise is only its buttons.
        var filter = table.Of.Filter;
        if (filter is not null && filter.Range.Left != range.Left && filter.Columns.Any(c => c.Filters))
        {
            book.LeaveOut(SheetFilters.Part);
            filter = filter with { Columns = [] };
        }
        return string.Create(CultureInfo.InvariantCulture, $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><table xmlns=\"{Main}\" id=\"{id}\" name=\"{Escape(table.Name)}\" displayName=\"{Escape(table.Name)}\" ref=\"{SheetLinks.Cells(range)}\" totalsRowShown=\"0\">")
            + (filter is null ? "" : Filter(filter with { Range = range })) + $"<tableColumns count=\"{(range.Right - range.Left + 1).ToString(CultureInfo.InvariantCulture)}\">{columns}</tableColumns></table>";
    }

    /// <summary>&lt;autoFilter&gt;, of a sheet or a table.</summary>
    private static string Filter(SheetFilter filter)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"<autoFilter ref=\"{SheetLinks.Cells(filter.Range)}\">");
        foreach (var column in filter.Columns.Where(c => (c.Filters || c.NoButton) && c.Column <= filter.Range.Right - filter.Range.Left).DistinctBy(c => c.Column).OrderBy(c => c.Column))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<filterColumn colId=\"{column.Column}\"{(column.NoButton ? " hiddenButton=\"1\"" : "")}>");
            if (column.Top is { } top)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<top10{(top.Bottom ? " top=\"0\"" : "")}{(top.Percent ? " percent=\"1\"" : "")} val=\"{top.Count:R}\"{(top.Limit is { } limit ? $" filterVal=\"{SheetValidations.Text(limit)}\"" : "")}/>");
            }
            else if (column.Tests.Count > 0)
            {
                sb.Append("<customFilters").Append(column.Both && column.Tests.Count > 1 ? " and=\"1\">" : ">");
                foreach (var test in column.Tests)
                    sb.Append("<customFilter").Append(test.Operator == "equal" ? "" : $" operator=\"{test.Operator}\"").Append(" val=\"").Append(Escape(test.Value)).Append("\"/>");
                sb.Append("</customFilters>");
            }
            else if (column.Filters)
            {
                sb.Append("<filters").Append(column.Blank ? " blank=\"1\">" : ">");
                foreach (var value in column.Values)
                    sb.Append("<filter val=\"").Append(Escape(value)).Append("\"/>");
                sb.Append("</filters>");
            }
            sb.Append("</filterColumn>");
        }
        return sb.Append("</autoFilter>").ToString();
    }

    /// <summary>&lt;dataValidations&gt;, or "".</summary>
    private static string Validations(Workbook book, Worksheet sheet, SheetFormulas formulas)
    {
        if (sheet.Validations.Count == 0)
            return "";
        var sb = new StringBuilder();
        var count = 0;
        foreach (var validation in SheetValidations.Written(book, sheet.Validations, formulas, ods: false))
        {
            void Flag(string name, bool on) => sb.Append(on ? $" {name}=\"1\"" : "");
            void Text(string name, string? value, int most)
            {
                // A line's end would become a space in an attribute.
                if (SheetValidations.Cut(value, most) is { } text)
                    sb.Append(CultureInfo.InvariantCulture, $" {name}=\"{Escape(text.Replace("\r\n", "\n", StringComparison.Ordinal)).Replace("\n", "_x000a_", StringComparison.Ordinal).Replace("\r", "_x000a_", StringComparison.Ordinal)}\"");
            }
            count++;
            sb.Append("<dataValidation").Append(validation.Type == "none" ? "" : $" type=\"{validation.Type}\"");
            sb.Append(validation.ErrorStyle == "stop" ? "" : $" errorStyle=\"{validation.ErrorStyle}\"").Append(validation.InputMethod is { } input ? $" imeMode=\"{input}\"" : "");
            sb.Append(SheetValidations.Compares(validation.Type) && validation.Operator != "between" ? $" operator=\"{validation.Operator}\"" : "");
            Flag("allowBlank", validation.AllowBlank);
            Flag("showDropDown", !validation.Dropdown);
            Flag("showInputMessage", validation.ShowPrompt);
            Flag("showErrorMessage", validation.ShowError);
            Text("errorTitle", validation.ErrorTitle, SheetValidations.MaxTitle);
            Text("error", validation.Error, SheetValidations.MaxError);
            Text("promptTitle", validation.PromptTitle, SheetValidations.MaxTitle);
            Text("prompt", validation.Prompt, SheetValidations.MaxPrompt);
            sb.Append(" sqref=\"").AppendJoin(' ', validation.Ranges.Select(SheetLinks.Cells)).Append("\">");
            if (validation.First is { } first)
                sb.Append("<formula1>").Append(Escape(first)).Append("</formula1>");
            if (validation.Second is { } second)
                sb.Append("<formula2>").Append(Escape(second)).Append("</formula2>");
            sb.Append("</dataValidation>");
        }
        return count == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $"<dataValidations count=\"{count}\">{sb}</dataValidations>");
    }

    /// <summary>The workbook's own names, and Excel's name for the range of each filter.</summary>
    private static void DefinedNames(StringBuilder sb, List<SheetNames.Written> names, IEnumerable<(int Sheet, string Name, SheetFilter? Filter)> filters)
    {
        foreach (var name in names)
            sb.Append("<definedName name=\"").Append(Escape(name.Name)).Append('"').Append(name.Sheet is { } at ? string.Create(CultureInfo.InvariantCulture, $" localSheetId=\"{at}\"") : "").Append('>').Append(Escape(name.Formula)).Append("</definedName>");
        foreach (var (at, sheet, filter) in filters)
        {
            if (filter is not null)
                sb.Append(CultureInfo.InvariantCulture, $"<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"{at}\" hidden=\"1\">{Escape(SheetLinks.Quote(sheet) + "!" + SheetLinks.Fixed(filter.Range))}</definedName>");
        }
    }
}
