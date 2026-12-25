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

    /// <summary>The window of a sheetView: panes, zoom, what shows and the selection of the active pane.</summary>
    public static SheetView View(XElement? view)
    {
        if (view is null)
            return SheetView.Default;
        bool Shown(string name) => view.Attribute(name)?.Value is not ("0" or "false");
        static (int Row, int Column)? Cell(XAttribute? cell) => CellRange.Parse(cell?.Value) is { } at && SheetFilters.OnSheet(at) ? (at.Top, at.Left) : null;
        var pane = view.Element(S + "pane");
        var frozen = (string?)pane?.Attribute("state") is "frozen" or "frozenSplit";
        var (x, y) = (Number(pane?.Attribute("xSplit")) ?? 0, Number(pane?.Attribute("ySplit")) ?? 0);
        // Without a name the active pane is the upper left one.
        var active = (string?)pane?.Attribute("activePane") ?? "topLeft";
        var selections = view.Elements(S + "selection").Take(8).ToList();
        var selection = selections.Find(s => ((string?)s.Attribute("pane") ?? "topLeft") == active) ?? selections.FirstOrDefault();
        // The zoom of the other views (page breaks, page layout) isn't the one of the cells.
        var normal = (string?)view.Attribute("view") is null or "normal" ? Number(view.Attribute("zoomScale")) : Number(view.Attribute("zoomScaleNormal"));
        return new SheetView
        {
            Zoom = SheetView.ZoomOf(normal ?? 0),
            GridLines = Shown("showGridLines"),
            Headings = Shown("showRowColHeaders"),
            Zeros = Shown("showZeros"),
            TopLeft = Cell(view.Attribute("topLeftCell")) ?? default,
            FrozenColumns = frozen && x is >= 1 and <= SheetPagination.MaxColumn ? (int)x : 0,
            Split = frozen ? default : (x is > 0 and < 100_000 ? x / 20 : 0, y is > 0 and < 100_000 ? y / 20 : 0),
            PaneTopLeft = Cell(pane?.Attribute("topLeftCell")),
            ActivePane = pane is null ? null : active switch { "bottomRight" => SheetPane.BottomRight, "topRight" => SheetPane.TopRight, "bottomLeft" => SheetPane.BottomLeft, _ => SheetPane.TopLeft },
            ActiveCell = Cell(selection?.Attribute("activeCell")) ?? default,
            Selection = SheetView.Ranges((string?)selection?.Attribute("sqref")),
        };
    }

    /// <summary>The outline level of a row or col element, and whether the group it sums up is folded away.</summary>
    public static (int Level, bool Collapsed) Level(XElement element) =>
        (element.Attribute("outlineLevel") is { } level ? (int)Math.Clamp(Number(level) ?? 0, 0, SheetOutline.MaxLevel) : 0, On(element.Attribute("collapsed")));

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
