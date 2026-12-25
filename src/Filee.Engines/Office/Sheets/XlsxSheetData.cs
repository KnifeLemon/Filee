// What an XLSX worksheet has for working with its cells, for another spreadsheet: the filter (autoFilter, also a
// table's), and data validations, in the sheet itself and in Excel 2010's extension list (x14: the ones whose formulas
// point to other sheets).

using System.Globalization;
using System.Xml.Linq;

namespace Filee.Engines.Office.Sheets;

internal static class XlsxSheetData
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace X14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";
    private static readonly XNamespace Xm = "http://schemas.microsoft.com/office/excel/2006/main";

    private static bool On(XAttribute? flag) => flag?.Value is "1" or "true";

    private static double? Number(XAttribute? number) =>
        double.TryParse(number?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    /// <summary>An autoFilter element with the criteria that are known; the others are counted.</summary>
    public static SheetFilter? Filter(Workbook book, XElement? filter)
    {
        if (filter is null)
            return null;
        if (CellRange.Parse((string?)filter.Attribute("ref")) is not { } range || !SheetFilters.OnSheet(range))
        {
            book.LeaveOut(SheetFilters.Part);
            return null;
        }
        var columns = new List<FilterColumn>();
        foreach (var element in filter.Elements(S + "filterColumn").Take(SheetFilters.MaxColumns))
        {
            var column = new FilterColumn((int)Math.Clamp(Number(element.Attribute("colId")) ?? -1, -1, SheetPagination.MaxColumn)) { NoButton = On(element.Attribute("hiddenButton")) || element.Attribute("showButton")?.Value is "0" or "false" };
            var known = true;
            switch (element.Elements().FirstOrDefault(e => e.Name != S + "extLst"))
            {
                case { } list when list.Name == S + "filters":
                    known = list.Element(S + "dateGroupItem") is null;
                    column = column with { Blank = On(list.Attribute("blank")), Values = [.. list.Elements(S + "filter").Take(SheetFilters.MaxValues + 1).Select(f => (string?)f.Attribute("val") ?? "")] };
                    break;
                case { } tests when tests.Name == S + "customFilters":
                    column = column with
                    {
                        Both = On(tests.Attribute("and")),
                        Tests = [.. tests.Elements(S + "customFilter").Take(3).Select(t => new FilterTest((string?)t.Attribute("operator") ?? "equal", (string?)t.Attribute("val") ?? ""))],
                    };
                    break;
                case { } top when top.Name == S + "top10":
                    column = column with { Top = new FilterTop(Number(top.Attribute("val")) ?? 0, top.Attribute("top")?.Value is "0" or "false", On(top.Attribute("percent")), Number(top.Attribute("filterVal"))) };
                    break;
                case not null: // colours, icons, days counted from today
                    known = false;
                    break;
            }
            if (!known)
            {
                book.LeaveOut(SheetFilters.Part);
                column = new FilterColumn(column.Column) { NoButton = column.NoButton };
            }
            if (SheetFilters.Checked(book, column, range) is { } fine)
                columns.Add(fine);
        }
        return new SheetFilter(range, columns);
    }

    /// <summary>The data validations of a worksheet.</summary>
    public static void Validations(Workbook book, Worksheet sheet, XElement worksheet)
    {
        foreach (var element in worksheet.Elements(S + "dataValidations").Elements(S + "dataValidation"))
            SheetValidations.Add(book, sheet, Validation(element, (string?)element.Attribute("sqref"), element.Element(S + "formula1")?.Value, element.Element(S + "formula2")?.Value));
        foreach (var element in worksheet.Elements(S + "extLst").Elements(S + "ext").Elements(X14 + "dataValidations").Elements(X14 + "dataValidation"))
        {
            SheetValidations.Add(book, sheet, Validation(element, element.Element(Xm + "sqref")?.Value,
                element.Element(X14 + "formula1")?.Element(Xm + "f")?.Value, element.Element(X14 + "formula2")?.Element(Xm + "f")?.Value));
        }
    }

    private static SheetValidation? Validation(XElement element, string? cells, string? first, string? second)
    {
        string? Text(string name) => (string?)element.Attribute(name);
        var ranges = (cells ?? "").Split((char[]?)null, SheetValidations.MaxRanges + 1, StringSplitOptions.RemoveEmptyEntries).Select(CellRange.Parse).OfType<CellRange>().ToList();
        return ranges.Count == 0 ? null : new SheetValidation(ranges, Text("type") ?? "none", Text("operator") ?? "between", first, second, SheetRules.Corner(ranges))
        {
            AllowBlank = On(element.Attribute("allowBlank")),
            Dropdown = !On(element.Attribute("showDropDown")), // it says the opposite of its name
            ShowPrompt = On(element.Attribute("showInputMessage")),
            PromptTitle = Unescape(Text("promptTitle")),
            Prompt = Unescape(Text("prompt")),
            ShowError = On(element.Attribute("showErrorMessage")),
            ErrorTitle = Unescape(Text("errorTitle")),
            Error = Unescape(Text("error")),
            ErrorStyle = Text("errorStyle") is { } style && Array.IndexOf(SheetValidations.ErrorStyles, style) >= 0 ? style : "stop",
            InputMethod = Text("imeMode") is { } mode && Array.IndexOf(SheetValidations.InputMethods, mode) > 0 ? mode : null,
        };
    }

    /// <summary>Line ends in these attributes are written "_x000a_".</summary>
    private static string? Unescape(string? text) => text?.Replace("_x000d_", "", StringComparison.OrdinalIgnoreCase).Replace("_x000a_", "\n", StringComparison.OrdinalIgnoreCase);
}
