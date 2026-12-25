// XLSX (SpreadsheetML) → Workbook, read directly (no Excel, no LibreOffice): cell values formatted the way Excel
// shows them (number formats through ExcelNumberFormat, MIT), rich text, fonts, fills (solid, patterns, gradients),
// borders (diagonals too), alignment (wrap, shrink, rotation, indent, justify, fill, centre across), merged cells,
// column widths, row heights (custom and the autofit Excel saved), hidden rows / columns / sheets, frozen header
// rows, and what printing needs: the page setup, margins, print options, headers and footers (with their
// pictures), print areas, print titles, manual page breaks, conditional formats and sparklines
// (XlsxConditionalFormats), and the pictures, shapes and charts of each sheet's drawing (XlsxDrawing, which names what it leaves out: 3D charts, SmartArt, ...),
// and chart sheets (Workbook.ChartSheets: their page setup and chart, for the printer); tables with the look of their
// table style (SheetTables: built-in styles and the workbook's own tableStyles), the cell styles they name and their
// own formats (the table's and its columns' dxf ids), PivotTables with the look of their PivotTable style
// (SheetPivots), and the notes on cells (comments parts, shown or not and their boxes from the legacy VML
// drawing, and threaded comments with their replies: SheetComments) with pageSetup cellComments, and the pictures that
// are cells' values (CellPictures).
// For another spreadsheet also filters, tables as such, data validations and defined names (XlsxSheetData).
// The package is read within DocumentLimits; the charts' points within ChartBudget.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Office.Ooxml;

namespace Filee.Engines.Office.Sheets;

internal sealed class XlsxReader
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace O = "urn:schemas-microsoft-com:office:office";

    /// <summary>Days between the 1900 and 1904 date systems (1 January 1904 is serial 1462 in the 1900 system).</summary>
    private const double Date1904Offset = 1462;

    /// <summary>Column entries (&lt;col min max&gt; expanded) one workbook may set, against files that repeat whole-sheet ranges.</summary>
    private const int MaxColumnEntries = 4_000_000;

    /// <summary>Bytes of one picture read at most.</summary>
    private const long MaxPictureBytes = 64L * 1024 * 1024;

    private readonly OpcPackage _package;
    private readonly List<(string Text, IReadOnlyList<CellRun>? Runs)> _sharedStrings = [];
    private readonly List<(CellStyle Style, string Format)> _cellFormats = [];
    private readonly List<DifferentialStyle> _dxfs = [];

    /// <summary>The borders between cells (vertical, horizontal) of each differential format, which table styles use.</summary>
    private readonly List<(CellBorder? Vertical, CellBorder? Horizontal)> _dxfInner = [];

    /// <summary>The authors of threaded comments by person id, read when a sheet first has threaded comments.</summary>
    private Dictionary<string, string>? _persons;

    /// <summary>The workbook's own table styles by name (styles.xml tableStyles).</summary>
    private readonly Dictionary<string, TableStyle> _tableStyles = new(StringComparer.Ordinal);

    /// <summary>The workbook's own PivotTable styles by name (styles.xml tableStyles not marked pivot="0").</summary>
    private readonly Dictionary<string, TableStyle> _pivotStyles = new(StringComparer.Ordinal);

    /// <summary>What each named cell style gives a table's area (cellStyles → cellStyleXfs), by name.</summary>
    private readonly Dictionary<string, TableStylePart> _cellStyles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The look of a cell that sets nothing (the Normal style's font).</summary>
    private CellStyle _normal = CellStyle.Default;

    /// <summary>What the tables may still cost in this workbook.</summary>
    private readonly TableBudget _tableBudget = new();

    private int _tables;
    private int _pivots;
    private OoxmlColors _colors = OoxmlColors.FromTheme(null);
    private XDocument? _theme;
    private NumberFormatter _formatter = new();
    private bool _date1904;
    private int _columnEntries;
    private readonly ChartBudget _charts = new();
    private readonly CellPictures _cellPictures;

    /// <summary>The workbook goes to another spreadsheet: what only spreadsheets keep is read too.</summary>
    private readonly bool _whole;
    private readonly Workbook _book = new();

    private XlsxReader(OpcPackage package, bool whole)
    {
        _package = package;
        _whole = whole;
        _cellPictures = new CellPictures(package, package.MainPartPath ?? "xl/workbook.xml");
    }

    /// <summary>Reads every visible sheet of <paramref name="path"/>.</summary>
    public static Workbook Read(string path) => Read(path, DocumentLimits.Default);

    /// <summary>Reads every visible sheet of <paramref name="path"/> within <paramref name="limits"/>.</summary>
    /// <param name="whole">For another spreadsheet: also what only spreadsheets keep (hidden sheets, hyperlinks, formulas).</param>
    internal static Workbook Read(string path, DocumentLimits limits, bool whole = false)
    {
        using var package = new OpcPackage(path, limits);
        return new XlsxReader(package, whole).ReadWorkbook();
    }

    private Workbook ReadWorkbook()
    {
        var workbookPath = _package.MainPartPath ?? "xl/workbook.xml";
        var workbook = _package.Part(workbookPath)?.Root ?? throw new InvalidDataException("The file is not an Excel workbook (no xl/workbook.xml).");
        _date1904 = (string?)workbook.Element(S + "workbookPr")?.Attribute("date1904") is "1" or "true";
        _formatter = new NumberFormatter(_date1904);
        var calculation = workbook.Element(S + "calcPr");
        _book.KeepsFormulas = !_date1904 && (string?)calculation?.Attribute("iterate") is not ("1" or "true") && (string?)calculation?.Attribute("fullPrecision") is not ("0" or "false");

        _theme = _package.TargetOfType(workbookPath, "/theme") is { } theme ? _package.Part(theme) : null;
        _colors = OoxmlColors.FromTheme(_theme);
        if (_package.TargetOfType(workbookPath, "/sharedStrings") is { } shared)
            ReadSharedStrings(_package.Part(shared));
        var result = _book;
        if (_package.TargetOfType(workbookPath, "/styles") is { } styles)
            ReadStyles(_package.Part(styles), result);

        // Print titles and print areas are defined names per sheet, by the sheet's position (hidden sheets count).
        var titles = new Dictionary<int, string>();
        var areas = new Dictionary<int, string>();
        var ownNames = new Dictionary<int, List<(string Name, string Formula, bool Hidden)>>();
        foreach (var name in workbook.Element(S + "definedNames")?.Elements(S + "definedName") ?? [])
        {
            var text = (string?)name.Attribute("name");
            if (!int.TryParse((string?)name.Attribute("localSheetId"), out var id))
            {
                if (text is null)
                    continue;
                result.Names[text] = name.Value;
                if (On(name.Attribute("hidden")))
                    result.HiddenNames.Add(text);
                continue;
            }
            switch (text)
            {
                case "_xlnm.Print_Titles":
                    titles[id] = name.Value;
                    break;
                case "_xlnm.Print_Area":
                    areas[id] = name.Value;
                    break;
                case not null:
                    if (!ownNames.TryGetValue(id, out var own))
                        ownNames[id] = own = [];
                    own.Add((text, name.Value, On(name.Attribute("hidden"))));
                    break;
            }
        }

        if (_whole)
        {
            if (_package.Relationships(workbookPath).Values.Any(r => r.Type.EndsWith("/vbaProject", StringComparison.Ordinal) || r.Type.EndsWith("Macrosheet", StringComparison.OrdinalIgnoreCase)))
                result.LeaveOut(SpreadsheetConverter.MacrosPart);
            SheetLosses.Of(result, _package.Relationships(workbookPath).Values);
            SheetLosses.Properties(result, _package);
            if (workbook.Element(S + "customWorkbookViews") is not null)
                result.LeaveOut(SheetLosses.ScenariosPart);
            result.Protection = BookProtection.OfXml(result, workbook.Element(S + "workbookProtection"));
            if (workbook.Element(S + "fileSharing") is { } sharing && (On(sharing.Attribute("readOnlyRecommended")) || sharing.Attribute("reservationPassword") is not null || sharing.Attribute("hashValue") is not null))
                result.LeaveOut(SpreadsheetConverter.ProtectionPart); // opens to read only, or asks for a password to write
        }

        var active = Index(workbook.Element(S + "bookViews")?.Element(S + "workbookView") ?? workbook, "activeTab");
        var index = -1;
        var hidden = new List<XElement>();
        foreach (var sheet in workbook.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            index++;
            var state = (string?)sheet.Attribute("state") switch
            {
                "hidden" => SheetVisibility.Hidden,
                "veryHidden" => SheetVisibility.VeryHidden,
                _ => SheetVisibility.Visible,
            };
            if (state != SheetVisibility.Visible && !_whole)
            {
                hidden.Add(sheet);
                continue;
            }
            var target = _package.Target(workbookPath, (string?)sheet.Attribute(R + "id"));
            if (target is null || _package.Part(target)?.Root is not { } xml)
            {
                if (_whole)
                    result.LeaveOut(SheetLosses.SheetsPart);
                continue;
            }
            if (xml.Name == S + "chartsheet")
            {
                if (ChartSheet((string?)sheet.Attribute("name") ?? "Chart", xml, target) is { } chartSheet)
                    result.ChartSheets.Add((result.Sheets.Count, chartSheet));
                else if (_whole)
                    result.LeaveOut(SpreadsheetConverter.ChartsPart);
                continue;
            }
            if (xml.Name != S + "worksheet")
            {
                // Dialog sheets and macro sheets have no cells the printer prints; macros are counted above.
                if (_whole && xml.Name.LocalName != "macrosheet")
                    result.LeaveOut(SheetLosses.SheetsPart);
                continue;
            }
            var read = ReadSheet((string?)sheet.Attribute("name") ?? "Sheet", xml, target);
            read.Visibility = state;
            if (index == active)
                result.ActiveSheet = read;
            if (titles.TryGetValue(index, out var title))
            {
                read.TitleRows = PrintTitleRows(title);
                read.TitleColumns = PrintTitleColumns(title);
            }
            if (areas.TryGetValue(index, out var area))
                read.PrintArea.AddRange(References(area));
            foreach (var (name, formula, unseen) in ownNames.GetValueOrDefault(index) ?? [])
            {
                read.Names[name] = formula;
                if (unseen)
                    read.HiddenNames.Add(name);
            }
            result.Sheets.Add(read);
        }
        XlsxDrawing.LinkTexts(result);
        result.CellPicturesLeftOut = _cellPictures.LeftOut;
        // Hidden sheets are read only when a conditional format's formula points to them, or a chart without values.
        if (hidden.Count > 0 && ConditionalFormatting.SheetsPointedTo(result) is { Count: > 0 } wanted)
        {
            foreach (var sheet in hidden)
            {
                if ((string?)sheet.Attribute("name") is { } name && wanted.Contains(name)
                    && _package.Target(workbookPath, (string?)sheet.Attribute(R + "id")) is { } target
                    && _package.Part(target)?.Root is { } xml && xml.Name == S + "worksheet")
                    result.FormulaSheets.Add(ReadSheet(name, xml, target));
            }
        }
        XlsxDrawing.FillCharts(result, _charts);
        return result;
    }

    /// <summary>
    /// The 0-based rows of a print titles reference: <c>'Bill of quantities'!$3:$4</c>, also next to repeated columns
    /// (<c>Sheet1!$A:$B,Sheet1!$1:$2</c>); null when it repeats columns only.
    /// </summary>
    internal static (int First, int Last)? PrintTitleRows(string reference)
    {
        foreach (var part in Parts(reference))
        {
            var match = PrintTitleRowsPattern.Match(part);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var first) && int.TryParse(match.Groups[2].Value, out var last)
                && first >= 1 && last >= first)
                return (first - 1, last - 1);
        }
        return null;
    }

    /// <summary>The 0-based columns of a print titles reference (<c>Sheet1!$A:$B</c>); null when it repeats rows only.</summary>
    internal static (int First, int Last)? PrintTitleColumns(string reference)
    {
        foreach (var part in Parts(reference))
        {
            var match = ColumnsPattern.Match(part);
            if (match.Success)
            {
                var first = ColumnIndex(match.Groups[1].Value);
                var last = ColumnIndex(match.Groups[2].Value);
                if (first >= 0 && last >= first)
                    return (first, last);
            }
        }
        return null;
    }

    /// <summary>
    /// The ranges of a print area: <c>Sheet1!$A$1:$D$20,Sheet1!$F$1:$G$5</c>, whole columns (<c>$A:$C</c>) and
    /// whole rows (<c>$1:$5</c>).
    /// </summary>
    internal static List<CellRange> References(string reference)
    {
        var ranges = new List<CellRange>();
        foreach (var part in Parts(reference))
        {
            if (ColumnsPattern.Match(part) is { Success: true } columns)
            {
                var (first, last) = (ColumnIndex(columns.Groups[1].Value), ColumnIndex(columns.Groups[2].Value));
                if (first >= 0 && last >= first)
                    ranges.Add(new CellRange(0, first, SheetPagination.MaxRow, Math.Min(last, SheetPagination.MaxColumn)));
            }
            else if (PrintTitleRowsPattern.Match(part) is { Success: true } rows
                     && int.TryParse(rows.Groups[1].Value, out var top) && int.TryParse(rows.Groups[2].Value, out var bottom) && top >= 1 && bottom >= top)
            {
                ranges.Add(new CellRange(top - 1, 0, Math.Min(bottom - 1, SheetPagination.MaxRow), SheetPagination.MaxColumn));
            }
            else if (CellRange.Parse(part) is { } range && range.Bottom <= SheetPagination.MaxRow && range.Right <= SheetPagination.MaxColumn)
            {
                ranges.Add(range);
            }
        }
        return ranges;
    }

    /// <summary>The references of a defined name's value without their sheet names.</summary>
    private static IEnumerable<string> Parts(string reference)
    {
        // A sheet name in quotes may hold commas: split outside quotes only.
        var start = 0;
        var quoted = false;
        for (var i = 0; i <= reference.Length; i++)
        {
            if (i < reference.Length && reference[i] == '\'')
                quoted = !quoted;
            if (i == reference.Length || reference[i] == ',' && !quoted)
            {
                var part = reference[start..i];
                yield return part[(part.LastIndexOf('!') + 1)..].Trim();
                start = i + 1;
            }
        }
    }

    private static int ColumnIndex(string letters)
    {
        var column = 0;
        foreach (var ch in letters.Replace("$", "", StringComparison.Ordinal))
        {
            if (!char.IsAsciiLetter(ch) || column > SheetPagination.MaxColumn)
                return -1;
            column = column * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return column - 1;
    }

    private static readonly Regex PrintTitleRowsPattern = new(@"^\$?(\d+):\$?(\d+)$", RegexOptions.CultureInvariant);
    private static readonly Regex ColumnsPattern = new(@"^\$?([A-Za-z]{1,3}):\$?([A-Za-z]{1,3})$", RegexOptions.CultureInvariant);

    private void ReadSharedStrings(XDocument? xml)
    {
        foreach (var item in xml?.Root?.Elements(S + "si") ?? [])
            _sharedStrings.Add(RichText(item));
    }

    /// <summary>Text of a shared or inline string: plain &lt;t&gt; or rich text runs (with their fonts); phonetic hints skipped.</summary>
    private (string Text, IReadOnlyList<CellRun>? Runs) RichText(XElement item)
    {
        if (_whole && item.Element(S + "rPh") is not null)
            _book.LeaveOut(SheetLosses.PhoneticPart);
        if (item.Element(S + "t") is { } plain)
            return (plain.Value, null);
        var sb = new StringBuilder();
        var runs = new List<CellRun>();
        var styled = false;
        foreach (var run in item.Elements(S + "r"))
        {
            var text = run.Element(S + "t")?.Value ?? "";
            sb.Append(text);
            if (run.Element(S + "rPr") is not { } font)
            {
                runs.Add(new CellRun(text));
                continue;
            }
            styled = true;
            runs.Add(new CellRun(text)
            {
                Bold = font.Element(S + "b") is { } b ? On(b) : null,
                Italic = font.Element(S + "i") is { } i ? On(i) : null,
                Underline = font.Element(S + "u") is { } u ? (string?)u.Attribute("val") != "none" : null,
                Strike = font.Element(S + "strike") is { } st ? On(st) : null,
                FontSize = FontSize(font.Element(S + "sz")?.Attribute("val")),
                Color = _colors.Spreadsheet(font.Element(S + "color")),
                FontName = (string?)font.Element(S + "rFont")?.Attribute("val"),
                Script = (string?)font.Element(S + "vertAlign")?.Attribute("val") switch { "superscript" => 1, "subscript" => -1, "baseline" => 0, _ => null },
            });
        }
        return (sb.ToString(), styled ? runs : null);
    }

    // ───────────────────────── Styles ─────────────────────────

    private sealed record FontInfo(bool Bold, bool Italic, bool Underline, bool DoubleUnderline, bool Strike, double? Size, string? Color, string? Name, int Script);

    private void ReadStyles(XDocument? xml, Workbook book)
    {
        var root = xml?.Root;
        if (root is null)
            return;
        var formats = root.Element(S + "numFmts")?.Elements(S + "numFmt")
            .Where(f => int.TryParse((string?)f.Attribute("numFmtId"), out _))
            .GroupBy(f => int.Parse((string)f.Attribute("numFmtId")!, CultureInfo.InvariantCulture))
            .ToDictionary(g => g.Key, g => (string?)g.First().Attribute("formatCode") ?? "General")
            ?? [];

        var fonts = (root.Element(S + "fonts")?.Elements(S + "font") ?? []).Select(Font).ToList();

        // Chinese, Japanese and Korean Excel add a font with their character set (the phonetic or East Asian font):
        // the workbook's locale for formats whose meaning depends on it.
        _formatter.WorkbookCulture = (root.Element(S + "fonts")?.Elements(S + "font") ?? [])
            .Select(f => int.TryParse((string?)f.Element(S + "charset")?.Attribute("val"), out var charset) ? NumberFormatter.CultureOfCharset(charset) : null)
            .FirstOrDefault(c => c is not null);
        // Values are kept in the 1900 date system.
        book.Formatter = _date1904 ? new NumberFormatter { WorkbookCulture = _formatter.WorkbookCulture } : _formatter;

        var fills = (root.Element(S + "fills")?.Elements(S + "fill") ?? []).Select(Fill).ToList();
        var borders = (root.Element(S + "borders")?.Elements(S + "border") ?? []).Select(Borders).ToList();

        // The Normal style's font: Excel measures column widths in its digits.
        var normal = root.Element(S + "cellStyleXfs")?.Elements(S + "xf").FirstOrDefault();
        var normalFont = normal is not null && Index(normal, "fontId") < fonts.Count ? fonts[Index(normal, "fontId")] : fonts.FirstOrDefault();
        if (normalFont?.Name is { Length: > 0 } fontName)
            book.DefaultFontName = fontName;
        if (normalFont?.Size is > 0 and <= 409 && normalFont.Size is { } fontSize)
            book.DefaultFontSize = fontSize;
        if (normalFont is not null)
            _normal = new CellStyle { Bold = normalFont.Bold, Italic = normalFont.Italic, Underline = normalFont.Underline, Strike = normalFont.Strike, Color = normalFont.Color };

        foreach (var xf in root.Element(S + "cellXfs")?.Elements(S + "xf") ?? [])
        {
            var font = Index(xf, "fontId") is var fi && fi < fonts.Count ? fonts[fi] : null;
            var fill = Index(xf, "fillId") is var fl && fl < fills.Count ? fills[fl] : default;
            var border = Index(xf, "borderId") is var bi && bi < borders.Count ? borders[bi] : NoBorders;
            var alignment = xf.Element(S + "alignment");
            var horizontal = (string?)alignment?.Attribute("horizontal");
            var vertical = (string?)alignment?.Attribute("vertical");
            var rotation = (int)(Number(alignment?.Attribute("textRotation")) ?? 0);
            var style = new CellStyle
            {
                Bold = font?.Bold ?? false,
                Italic = font?.Italic ?? false,
                Underline = font?.Underline ?? false,
                DoubleUnderline = font?.DoubleUnderline ?? false,
                Strike = font?.Strike ?? false,
                FontSize = font?.Size,
                FontName = font?.Name,
                Script = font?.Script ?? 0,
                Color = font?.Color,
                Fill = fill.Color,
                FillPattern = fill.Pattern,
                PatternBackground = fill.Background,
                Gradient = fill.Gradient,
                Align = horizontal switch
                {
                    "left" => CellAlign.Left,
                    "center" or "centerContinuous" => CellAlign.Center,
                    "right" => CellAlign.Right,
                    _ => CellAlign.General,
                },
                SpecialAlign = horizontal switch
                {
                    "fill" => CellSpecialAlign.Fill,
                    "justify" => CellSpecialAlign.Justify,
                    "distributed" => CellSpecialAlign.Distributed,
                    "centerContinuous" => CellSpecialAlign.CenterAcross,
                    _ => CellSpecialAlign.None,
                },
                VerticalAlign = vertical switch
                {
                    "top" or "justify" or "distributed" => CellVerticalAlign.Top,
                    "center" => CellVerticalAlign.Center,
                    _ => CellVerticalAlign.Bottom,
                },
                VerticalJustify = vertical is "justify" or "distributed",
                Wrap = On(alignment?.Attribute("wrapText")),
                Shrink = On(alignment?.Attribute("shrinkToFit")),
                Unlocked = _whole && xf.Element(S + "protection")?.Attribute("locked")?.Value is "0" or "false",
                HidesFormula = _whole && On(xf.Element(S + "protection")?.Attribute("hidden")),
                Indent = Math.Clamp((int)(Number(alignment?.Attribute("indent")) ?? 0), 0, 250),
                Rotation = Rotation(rotation),
                Left = border.Left,
                Right = border.Right,
                Top = border.Top,
                Bottom = border.Bottom,
                DiagonalUp = border.Up,
                DiagonalDown = border.Down,
            };
            var formatId = Index(xf, "numFmtId");
            _cellFormats.Add((style, formats.GetValueOrDefault(formatId) ?? _formatter.BuiltIn(formatId) ?? "General"));
        }

        // The cell styles by name, for tables that name one for an area: the font, fill and borders their
        // cellStyleXfs entry includes (apply* not "0").
        var styleXfs = root.Element(S + "cellStyleXfs")?.Elements(S + "xf").Take(SheetTables.MaxCellStyles).ToList() ?? [];
        foreach (var named in root.Element(S + "cellStyles")?.Elements(S + "cellStyle").Take(SheetTables.MaxCellStyles) ?? [])
        {
            if ((string?)named.Attribute("name") is not { Length: > 0 } styleName || Index(named, "xfId") is var xfId && xfId >= styleXfs.Count)
                continue;
            var xf = styleXfs[xfId];
            bool Applies(string name) => (string?)xf.Attribute(name) is not ("0" or "false");
            var font = Applies("applyFont") && Index(xf, "fontId") is var fi && fi < fonts.Count ? fonts[fi] : null;
            var fill = Applies("applyFill") && Index(xf, "fillId") is var fl && fl < fills.Count ? fills[fl] : default;
            var border = Applies("applyBorder") && Index(xf, "borderId") is var bi && bi < borders.Count ? borders[bi] : NoBorders;
            var look = new CellStyle
            {
                Bold = font?.Bold ?? false,
                Italic = font?.Italic ?? false,
                Underline = font?.Underline ?? false,
                Strike = font?.Strike ?? false,
                Color = font?.Color,
                Fill = fill.Color,
                FillPattern = fill.Pattern,
                Gradient = fill.Gradient,
                Left = border.Left,
                Right = border.Right,
                Top = border.Top,
                Bottom = border.Bottom,
            };
            if (SheetTables.CellStylePart(look, _normal) is { } part)
                _cellStyles.TryAdd(styleName, part);
        }

        foreach (var dxf in root.Element(S + "dxfs")?.Elements(S + "dxf") ?? [])
        {
            _dxfs.Add(Differential(dxf));
            CellBorder? Inner(string side) => dxf.Element(S + "border")?.Element(S + side) is { } line && (string?)line.Attribute("style") is { } lineStyle and not "none"
                ? new CellBorder(lineStyle, _colors.Spreadsheet(line.Element(S + "color")))
                : null;
            _dxfInner.Add((Inner("vertical"), Inner("horizontal")));
        }

        // The workbook's own table and PivotTable styles (a style is both unless it says otherwise): their parts point
        // into the differential formats.
        foreach (var tableStyle in root.Element(S + "tableStyles")?.Elements(S + "tableStyle") ?? [])
        {
            if ((string?)tableStyle.Attribute("name") is not { Length: > 0 } styleName || _tableStyles.Count + _pivotStyles.Count >= SheetTables.MaxTables)
                continue;
            var parts = new Dictionary<string, TableStylePart>(StringComparer.Ordinal);
            foreach (var element in tableStyle.Elements(S + "tableStyleElement").Take(64))
            {
                var type = (string?)element.Attribute("type");
                if (!SheetTables.IsTablePart(type) && !SheetPivots.IsPivotPart(type) || element.Attribute("dxfId") is null
                    || Index(element, "dxfId") is var id && id >= _dxfs.Count)
                    continue;
                parts[type!] = new TableStylePart(_dxfs[id], _dxfInner[id].Vertical, _dxfInner[id].Horizontal,
                    (int)Math.Clamp(Number(element.Attribute("size")) ?? 1, 1, 9));
            }
            if ((string?)tableStyle.Attribute("table") is not ("0" or "false"))
                _tableStyles[styleName] = new TableStyle(parts);
            if ((string?)tableStyle.Attribute("pivot") is not ("0" or "false"))
                _pivotStyles[styleName] = new TableStyle(parts);
        }
    }

    /// <summary>A dxf: what a conditional format, a table style part or a table changes.</summary>
    private DifferentialStyle Differential(XElement dxf)
    {
        var font = dxf.Element(S + "font");
        var pattern = dxf.Element(S + "fill")?.Element(S + "patternFill");
        var gradient = dxf.Element(S + "fill") is { } fill && fill.Element(S + "gradientFill") is not null ? Fill(fill) : default;
        var number = dxf.Element(S + "numFmt");
        var sides = dxf.Element(S + "border") is { } border ? Borders(border) : NoBorders;
        return new DifferentialStyle
        {
            // A differential fill's colour is its bgColor (fgColor only for patterns).
            Fill = pattern is null ? gradient.Color : _colors.Spreadsheet(pattern.Element(S + "bgColor")) ?? _colors.Spreadsheet(pattern.Element(S + "fgColor")),
            Gradient = gradient.Gradient,
            NumberFormat = number is null ? null : (string?)number.Attribute("formatCode") ?? _formatter.BuiltIn(Index(number, "numFmtId")),
            Color = _colors.Spreadsheet(font?.Element(S + "color")),
            Bold = font?.Element(S + "b") is { } bold ? On(bold) : null,
            Italic = font?.Element(S + "i") is { } italic ? On(italic) : null,
            Underline = font?.Element(S + "u") is { } u ? (string?)u.Attribute("val") != "none" : null,
            Strike = font?.Element(S + "strike") is { } strike ? On(strike) : null,
            Left = sides.Left.IsVisible ? sides.Left : null,
            Right = sides.Right.IsVisible ? sides.Right : null,
            Top = sides.Top.IsVisible ? sides.Top : null,
            Bottom = sides.Bottom.IsVisible ? sides.Bottom : null,
        };
    }

    /// <summary>A table style by name: the workbook's own, else a built-in one in the workbook's theme colours.</summary>
    private TableStyle? TableStyleOf(string? name) =>
        name is null ? null : _tableStyles.TryGetValue(name, out var own) ? own : SheetTables.BuiltIn(name, ThemeColor);

    /// <summary>A PivotTable style by name: the workbook's own, else a built-in one in the workbook's theme colours.</summary>
    private TableStyle? PivotStyleOf(string? name) =>
        name is null ? null : _pivotStyles.TryGetValue(name, out var own) ? own : SheetPivots.BuiltIn(name, ThemeColor);

    private string? ThemeColor(int theme, double tint) => _colors.Spreadsheet(new XElement("color", new XAttribute("theme", theme),
        new XAttribute("tint", tint.ToString("R", CultureInfo.InvariantCulture))));

    /// <summary>Excel's textRotation: 1–90 counter-clockwise, 91–180 clockwise (90 − value), 255 stacked.</summary>
    internal static int Rotation(int value) => value switch
    {
        255 => CellStyle.Stacked,
        > 0 and <= 90 => value,
        > 90 and <= 180 => 90 - value,
        _ => 0,
    };

    private static readonly (CellBorder Left, CellBorder Right, CellBorder Top, CellBorder Bottom, CellBorder Up, CellBorder Down) NoBorders =
        (CellBorder.None, CellBorder.None, CellBorder.None, CellBorder.None, CellBorder.None, CellBorder.None);

    private FontInfo Font(XElement f)
    {
        var underline = f.Element(S + "u") is { } u ? (string?)u.Attribute("val") ?? "single" : "none";
        return new FontInfo(
            On(f.Element(S + "b")),
            On(f.Element(S + "i")),
            underline != "none",
            underline is "double" or "doubleAccounting",
            On(f.Element(S + "strike")),
            FontSize(f.Element(S + "sz")?.Attribute("val")),
            _colors.Spreadsheet(f.Element(S + "color")),
            (string?)f.Element(S + "name")?.Attribute("val"),
            (string?)f.Element(S + "vertAlign")?.Attribute("val") switch { "superscript" => 1, "subscript" => -1, _ => 0 });
    }

    private (string? Color, string? Pattern, string? Background, CellGradient? Gradient) Fill(XElement f)
    {
        if (f.Element(S + "gradientFill") is { } gradient)
        {
            var stops = gradient.Elements(S + "stop")
                .Select(s => (Position: Number(s.Attribute("position")) ?? 0, Color: _colors.Spreadsheet(s.Element(S + "color"))))
                .Where(s => s.Color is not null).Select(s => (s.Position, s.Color!)).Take(16).ToList();
            if (stops.Count == 0)
                return default;
            return (stops[0].Item2, null, null, stops.Count > 1 ? new CellGradient(Number(gradient.Attribute("degree")) ?? 0, stops)
            {
                Inner = (string?)gradient.Attribute("type") == "path"
                    ? (Number(gradient.Attribute("left")) ?? 0, Number(gradient.Attribute("right")) ?? 0, Number(gradient.Attribute("top")) ?? 0, Number(gradient.Attribute("bottom")) ?? 0) : null,
            } : null);
        }
        var pattern = f.Element(S + "patternFill");
        var type = (string?)pattern?.Attribute("patternType");
        if (type is null or "none" or "gray125")
            return default;
        var foreground = _colors.Spreadsheet(pattern!.Element(S + "fgColor"));
        var background = _colors.Spreadsheet(pattern.Element(S + "bgColor"));
        return type == "solid"
            ? (foreground ?? background, null, null, null)
            : (foreground ?? "#000000", type, background, null);
    }

    private (CellBorder Left, CellBorder Right, CellBorder Top, CellBorder Bottom, CellBorder Up, CellBorder Down) Borders(XElement b)
    {
        CellBorder Side(XElement? side) => side is null || (string?)side.Attribute("style") is not { } style
            ? CellBorder.None
            : new CellBorder(style, _colors.Spreadsheet(side.Element(S + "color")));
        var diagonal = Side(b.Element(S + "diagonal"));
        return (Side(b.Element(S + "left") ?? b.Element(S + "start")),
            Side(b.Element(S + "right") ?? b.Element(S + "end")),
            Side(b.Element(S + "top")),
            Side(b.Element(S + "bottom")),
            On(b.Attribute("diagonalUp")) ? diagonal : CellBorder.None,
            On(b.Attribute("diagonalDown")) ? diagonal : CellBorder.None);
    }

    internal static int Index(XElement element, string attribute) =>
        int.TryParse((string?)element.Attribute(attribute), out var value) && value >= 0 ? value : 0;

    /// <summary>A font size in points, within Excel's 1 to 409.</summary>
    private static double? FontSize(XAttribute? attribute) => Number(attribute) is { } size ? Math.Clamp(size, 1, 409) : null;

    internal static double? Number(XAttribute? attribute) =>
        double.TryParse((string?)attribute, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    /// <summary>A boolean element or attribute: present without val, or val="1"/"true".</summary>
    internal static bool On(XObject? node) => node switch
    {
        XElement element => (string?)element.Attribute("val") is null or "1" or "true",
        XAttribute attribute => attribute.Value is "1" or "true",
        _ => false,
    };

    // ───────────────────────── Sheets ─────────────────────────

    private Worksheet ReadSheet(string name, XElement xml, string partPath)
    {
        var sheet = new Worksheet(name);
        var format = xml.Element(S + "sheetFormatPr");
        if (Number(format?.Attribute("defaultColWidth")) is { } defaultWidth and >= 0 and <= 255)
        {
            sheet.DefaultColumnWidth = defaultWidth;
            sheet.HasDefaultColumnWidth = true;
        }
        if (Number(format?.Attribute("baseColWidth")) is { } baseWidth and >= 0 and <= 255)
            sheet.BaseColumnWidth = (int)baseWidth;
        if (Number(format?.Attribute("defaultRowHeight")) is { } defaultHeight and > 0 and <= 409.5)
            sheet.DefaultRowHeight = defaultHeight;

        var view = xml.Element(S + "sheetViews")?.Elements(S + "sheetView").FirstOrDefault();
        sheet.RightToLeft = On(view?.Attribute("rightToLeft"));
        var pane = view?.Element(S + "pane");
        if ((string?)pane?.Attribute("state") is "frozen" or "frozenSplit" && Number(pane.Attribute("ySplit")) is { } frozen and >= 0 and <= SheetPagination.MaxRow)
            sheet.FrozenRows = (int)frozen;
        if (_whole)
        {
            sheet.View = XlsxSheetData.View(view);
            if (On(format?.Attribute("zeroHeight")))
                _book.LeaveOut(SheetView.Part); // every row the file doesn't list is hidden
            var properties = xml.Element(S + "sheetPr");
            sheet.TabColor = _colors.Spreadsheet(properties?.Element(S + "tabColor"));
            sheet.RowOutline.SummaryBefore = properties?.Element(S + "outlinePr")?.Attribute("summaryBelow")?.Value is "0" or "false";
            sheet.ColumnOutline.SummaryBefore = properties?.Element(S + "outlinePr")?.Attribute("summaryRight")?.Value is "0" or "false";
        }

        foreach (var col in xml.Element(S + "cols")?.Elements(S + "col") ?? [])
        {
            var min = Index(col, "min");
            var max = Math.Min(Index(col, "max"), SheetPagination.MaxColumn + 1);
            var width = Number(col.Attribute("width"));
            var hidden = On(col.Attribute("hidden")) || width == 0;
            // Most files end with one entry for the rest of the sheet; its width only matters as the default.
            if (min >= 1 && max >= min)
            {
                if ((_columnEntries += max - min + 1) > MaxColumnEntries)
                    throw DocumentLimits.Exceeded("The workbook sets more than 4,000,000 column widths.");
            }
            var (level, folded) = _whole ? XlsxSheetData.Level(col) : default;
            var unlocked = Index(col, "style") is var look && look < _cellFormats.Count && _cellFormats[look].Style.Unlocked;
            for (var c = min; c <= max && c > 0; c++)
            {
                sheet.ColumnOutline.Set(c - 1, level, folded && c == (sheet.ColumnOutline.SummaryBefore ? max : min));
                if (width is { } w)
                    sheet.ColumnWidths[c - 1] = w;
                if (hidden)
                    sheet.HiddenColumns.Add(c - 1);
                if (unlocked)
                    sheet.UnlockedColumns.Add(c - 1);
            }
        }

        var nextRow = 0;
        if (_whole)
        {
            XlsxSheetData.Validations(_book, sheet, xml);
            sheet.Filter = XlsxSheetData.Filter(_book, xml.Element(S + "autoFilter"));
            SheetLosses.Of(_book, _package.Relationships(partPath).Values);
            if (xml.Element(S + "scenarios") is not null || xml.Element(S + "customSheetViews") is not null)
                _book.LeaveOut(SheetLosses.ScenariosPart);
            if (xml.Element(S + "picture") is not null)
                _book.LeaveOut(SpreadsheetConverter.PicturesPart); // behind the cells, in the window only
            sheet.Protection = SheetProtection.OfXml(_book, xml.Element(S + "sheetProtection"));
            if (sheet.Protection is not null)
                _book.LeaveOut(SheetProtection.RulesPart, xml.Elements(S + "protectedRanges").Elements(S + "protectedRange").Count());
            // Each is there twice, for programs that know its properties and for others.
            int Objects(string list, string item) => xml.Elements().Where(e => e.Name == S + list || e.Name.LocalName == "AlternateContent").Descendants(S + item)
                .Select(e => (string?)e.Attribute("shapeId")).Distinct().Count();
            _book.LeaveOut(SpreadsheetConverter.ControlsPart, Objects("controls", "control"));
            _book.LeaveOut(SheetDrawingLosses.ObjectsPart, Objects("oleObjects", "oleObject"));
        }
        Dictionary<string, SheetFormula>? shared = null;
        foreach (var row in xml.Element(S + "sheetData")?.Elements(S + "row") ?? [])
        {
            var r = int.TryParse((string?)row.Attribute("r"), out var number) ? number - 1 : nextRow;
            if (r < 0 || r > SheetPagination.MaxRow)
                continue;
            nextRow = r + 1;
            if (On(row.Attribute("hidden")))
                sheet.HiddenRows.Add(r);
            if (_whole && XlsxSheetData.Level(row) is var (rowLevel, rowFolded))
                sheet.RowOutline.Set(r, rowLevel, rowFolded);
            if (_whole && On(row.Attribute("customFormat")) && Index(row, "s") is var rowLook && rowLook < _cellFormats.Count)
                sheet.LockRow(r, _cellFormats[rowLook].Style.Unlocked);
            if (Number(row.Attribute("ht")) is { } height and >= 0 and <= 409.5)
            {
                if (On(row.Attribute("customHeight")))
                    sheet.RowHeights[r] = height;
                else
                    sheet.AutoRowHeights[r] = height;
            }

            var nextColumn = 0;
            foreach (var cell in row.Elements(S + "c"))
            {
                var c = CellRange.TryParseCell((string?)cell.Attribute("r") ?? "", out _, out var column) ? column : nextColumn;
                if (c < 0 || c > SheetPagination.MaxColumn)
                    continue;
                nextColumn = c + 1;
                var (style, numberFormat) = Index(cell, "s") is var s && s < _cellFormats.Count ? _cellFormats[s] : (CellStyle.Default, "General");
                var value = _cellPictures.Apply(cell, Value(cell, style, numberFormat));
                // A height Excel stored without marking it as set: nothing would measure it again for a picture.
                if (value.Picture is not null && sheet.AutoRowHeights.TryGetValue(r, out var stored))
                    sheet.RowHeights[r] = stored;
                if (value.HasContent || _whole && style.Unlocked != sheet.IsUnlocked(r, c))
                    sheet.Set(r, c, value);
                if (_whole && value.Picture is null && cell.Element(S + "f") is { } f)
                    SheetFormulas.Add(_book, sheet, r, c, Formula(f, r, c, shared ??= []), value.Style);
                // Text of no characters: what a formula gives for "nothing".
                if (value is { Text.Length: 0, Picture: null } && (string?)cell.Attribute("t") is "str" or "s" or "inlineStr")
                    sheet.EmptyTexts.Add((r, c));
            }
        }

        foreach (var merge in xml.Element(S + "mergeCells")?.Elements(S + "mergeCell") ?? [])
        {
            if (CellRange.Parse((string?)merge.Attribute("ref")) is { } range && (range.Bottom > range.Top || range.Right > range.Left)
                && range.Bottom <= SheetPagination.MaxRow && range.Right <= SheetPagination.MaxColumn)
                sheet.Merges.Add(range);
        }

        // <brk id="20"/>: the break is above 0-based row 20 (left of column 20), which starts the next page.
        foreach (var brk in xml.Element(S + "rowBreaks")?.Elements(S + "brk") ?? [])
        {
            if (int.TryParse((string?)brk.Attribute("id"), out var breakRow) && breakRow > 0 && breakRow <= SheetPagination.MaxRow && (string?)brk.Attribute("man") != "0")
                sheet.RowBreaks.Add(breakRow);
        }
        foreach (var brk in xml.Element(S + "colBreaks")?.Elements(S + "brk") ?? [])
        {
            if (int.TryParse((string?)brk.Attribute("id"), out var breakColumn) && breakColumn > 0 && breakColumn <= SheetPagination.MaxColumn && (string?)brk.Attribute("man") != "0")
                sheet.ColumnBreaks.Add(breakColumn);
        }

        if (_whole)
            Links(xml, partPath, sheet);
        sheet.PageSetup = PageSetup(xml, partPath);
        Tables(xml, partPath, sheet);
        Pivots(partPath, sheet);
        Comments(xml, partPath, sheet);
        new XlsxConditionalFormats(_colors, _dxfs, Differential).Read(xml, sheet);
        if (_package.Target(partPath, (string?)xml.Element(S + "drawing")?.Attribute(R + "id")) is { } drawing)
            sheet.Drawings.AddRange(XlsxDrawing.Read(_package, drawing, _theme?.Root, read: true, _charts, _whole ? _book : null).Drawings);
        return sheet;
    }

    /// <summary>A cell's formula: its own, the one of a shared group (in the words of the group's first cell) or an array's; null for a data table.</summary>
    /// <param name="shared">The sheet's shared formulas read so far by their index.</param>
    private static SheetFormula? Formula(XElement f, int row, int column, Dictionary<string, SheetFormula> shared)
    {
        var own = f.Value.Length > 0 ? new SheetFormula(f.Value, row, column) : null;
        switch ((string?)f.Attribute("t"))
        {
            case null or "normal":
                return own;
            case "shared" when (string?)f.Attribute("si") is { } index:
                if (own is not null)
                    shared[index] = own;
                return own ?? shared.GetValueOrDefault(index);
            case "array" when CellRange.Parse((string?)f.Attribute("ref")) is { } range:
                return own is null ? null : own with { Array = range };
            default:
                return null;
        }
    }

    /// <summary>The sheet's hyperlinks: an address through a relationship, or a place in the workbook (or both: a place in the other document).</summary>
    private void Links(XElement xml, string partPath, Worksheet sheet)
    {
        foreach (var link in xml.Element(S + "hyperlinks")?.Elements(S + "hyperlink") ?? [])
        {
            if (CellRange.Parse((string?)link.Attribute("ref")) is not { } range)
                continue;
            string? address = null;
            if ((string?)link.Attribute(R + "id") is { } id)
                address = _package.Relationships(partPath).TryGetValue(id, out var relationship) && relationship.External ? relationship.Target : "?:"; // nowhere
            SheetLinks.Add(_book, sheet, range, address, (string?)link.Attribute("location"), (string?)link.Attribute("tooltip"));
        }
    }

    /// <summary>The sheet's tables (tableParts → table parts) with the look of their styles put on their cells.</summary>
    private void Tables(XElement xml, string partPath, Worksheet sheet)
    {
        var tables = new List<SheetTable>();
        foreach (var tablePart in xml.Element(S + "tableParts")?.Elements(S + "tablePart") ?? [])
        {
            if (++_tables > SheetTables.MaxTables || _package.Target(partPath, (string?)tablePart.Attribute(R + "id")) is not { } target
                || _package.Part(target)?.Root is not { } table || table.Name != S + "table" || CellRange.Parse((string?)table.Attribute("ref")) is not { } range)
            {
                if (_whole)
                    _book.LeaveOut(SheetFilters.TablesPart);
                continue;
            }
            var info = table.Element(S + "tableStyleInfo");
            if (_whole)
            {
                sheet.DataTables.Add(new SheetDataTable((string?)table.Attribute("displayName"), range,
                    (int)Math.Clamp(Number(table.Attribute("headerRowCount")) ?? 1, 0, 1), (int)Math.Clamp(Number(table.Attribute("totalsRowCount")) ?? 0, 0, 1))
                {
                    Filter = XlsxSheetData.Filter(_book, table.Element(S + "autoFilter")),
                    Styled = (string?)info?.Attribute("name") is { Length: > 0 },
                });
            }
            bool Flag(string name) => info?.Attribute(name) is { } flag && On(flag);
            tables.Add(new SheetTable(range, (string?)info?.Attribute("name"))
            {
                HeaderRows = (int)Math.Clamp(Number(table.Attribute("headerRowCount")) ?? 1, 0, 1),
                TotalRows = (int)Math.Clamp(Number(table.Attribute("totalsRowCount")) ?? 0, 0, 1),
                FirstColumn = Flag("showFirstColumn"),
                LastColumn = Flag("showLastColumn"),
                RowStripes = Flag("showRowStripes"),
                ColumnStripes = Flag("showColumnStripes"),
                Formats = TableFormats(table),
            });
        }
        SheetTables.Apply(sheet, tables, TableStyleOf, _normal, _tableBudget);
    }

    /// <summary>
    /// The sheet's PivotTables (its pivotTable relationships → pivotTableDefinition parts) with the look of their
    /// styles put on their cells: location, row and column items, row / column / page fields, pivotTableStyleInfo.
    /// </summary>
    private void Pivots(string partPath, Worksheet sheet)
    {
        var pivots = new List<SheetPivot>();
        foreach (var relationship in _package.Relationships(partPath).Values)
        {
            if (relationship.External || !relationship.Type.EndsWith("/pivotTable", StringComparison.Ordinal))
                continue;
            if (_whole)
                _book.LeaveOut(SheetFilters.PivotsPart);
            if (++_pivots > SheetPivots.MaxPivots
                || _package.Part(relationship.Target)?.Root is not { } pivot || pivot.Name != S + "pivotTableDefinition"
                || pivot.Element(S + "location") is not { } location || CellRange.Parse((string?)location.Attribute("ref")) is not { } range)
                continue;
            var info = pivot.Element(S + "pivotTableStyleInfo");
            bool Flag(string name) => info?.Attribute(name) is { } flag && On(flag);
            int Count(string name) => (int)Math.Clamp(Number(location.Attribute(name)) ?? 0, 0, SheetPagination.MaxRow + 1);
            List<PivotItem> Items(string name, int most) => [.. (pivot.Element(S + name)?.Elements(S + "i") ?? []).Take(most)
                .Select(i => new PivotItem(SheetPivots.Kind((string?)i.Attribute("t")),
                    (int)Math.Clamp((Number(i.Attribute("r")) ?? 0) + i.Elements(S + "x").Take(1000).Count() - 1, 0, 1000)))];
            var pages = pivot.Element(S + "pageFields")?.Elements(S + "pageField").Take(SheetPivots.MaxPageFields).Count() ?? 0;
            pivots.Add(new SheetPivot(range, (string?)info?.Attribute("name"))
            {
                FirstHeaderRow = Count("firstHeaderRow"),
                FirstDataRow = Count("firstDataRow"),
                FirstDataColumn = Count("firstDataCol"),
                Rows = Items("rowItems", range.Bottom - range.Top + 1),
                Columns = Items("colItems", range.Right - range.Left + 1),
                RowFields = pivot.Element(S + "rowFields")?.Elements(S + "field").Take(1000).Count() ?? 0,
                ColumnFields = pivot.Element(S + "colFields")?.Elements(S + "field").Take(1000).Count() ?? 0,
                PageFields = SheetPivots.PageCells(range, pages, Count("rowPageCount"), Count("colPageCount"), On(pivot.Attribute("pageOverThenDown"))),
                RowHeaders = Flag("showRowHeaders"),
                ColumnHeaders = Flag("showColHeaders"),
                RowStripes = Flag("showRowStripes"),
                ColumnStripes = Flag("showColStripes"),
                LastColumn = Flag("showLastColumn"),
            });
        }
        SheetPivots.Apply(sheet, pivots, PivotStyleOf, _normal, _tableBudget);
    }

    /// <summary>
    /// A table's own formats: the cell styles it names for its header, data and total rows (headerRowCellStyle,
    /// dataCellStyle, totalsRowCellStyle), its header / data / total row formats and their border formats, then each
    /// column's (tableColumn's cell styles, then headerRowDxfId / dataDxfId / totalsRowDxfId); ids past the
    /// workbook's dxfs and names it has no cell style of are skipped.
    /// </summary>
    private List<TableFormat> TableFormats(XElement table)
    {
        var formats = new List<TableFormat>();
        void Add(XElement element, string attribute, TableArea area, bool outline, int? column)
        {
            if (element.Attribute(attribute) is not null && Index(element, attribute) is var id && id < _dxfs.Count)
                formats.Add(new TableFormat(area, new TableStylePart(_dxfs[id], _dxfInner[id].Vertical, _dxfInner[id].Horizontal), outline, column));
        }
        // A cell style named for an area goes under that area's own formats.
        void Named(XElement element, string attribute, TableArea area, int? column)
        {
            if ((string?)element.Attribute(attribute) is { Length: > 0 } name && _cellStyles.TryGetValue(name, out var part))
                formats.Add(new TableFormat(area, part, false, column));
        }
        Named(table, "headerRowCellStyle", TableArea.Header, null);
        Named(table, "dataCellStyle", TableArea.Data, null);
        Named(table, "totalsRowCellStyle", TableArea.Totals, null);
        Add(table, "headerRowDxfId", TableArea.Header, false, null);
        Add(table, "dataDxfId", TableArea.Data, false, null);
        Add(table, "totalsRowDxfId", TableArea.Totals, false, null);
        Add(table, "headerRowBorderDxfId", TableArea.Header, true, null);
        Add(table, "tableBorderDxfId", TableArea.Data, true, null);
        Add(table, "totalsRowBorderDxfId", TableArea.Totals, true, null);
        var column = 0;
        foreach (var tableColumn in table.Element(S + "tableColumns")?.Elements(S + "tableColumn").Take(SheetPagination.MaxColumn + 1) ?? [])
        {
            Named(tableColumn, "headerRowCellStyle", TableArea.Header, column);
            Named(tableColumn, "dataCellStyle", TableArea.Data, column);
            Named(tableColumn, "totalsRowCellStyle", TableArea.Totals, column);
            Add(tableColumn, "headerRowDxfId", TableArea.Header, false, column);
            Add(tableColumn, "dataDxfId", TableArea.Data, false, column);
            Add(tableColumn, "totalsRowDxfId", TableArea.Totals, false, column);
            column++;
        }
        return formats;
    }

    /// <summary>The sheet's notes: its comments part's, then its threaded comments (which replace their legacy copies).</summary>
    private void Comments(XElement xml, string partPath, Worksheet sheet)
    {
        LegacyComments(xml, partPath, sheet);
        SheetComments.Threaded(_package, partPath, sheet, () => _persons ??= SheetComments.Persons(_package, _package.MainPartPath ?? "xl/workbook.xml"));
    }

    /// <summary>The notes of the sheet's comments part, shown or not and their boxes from its legacy VML drawing.</summary>
    private void LegacyComments(XElement xml, string partPath, Worksheet sheet)
    {
        if (_package.TargetOfType(partPath, "/comments") is not { } part || _package.Part(part)?.Root is not { } comments)
            return;
        var vml = SheetComments.Vml(_package, _package.Target(partPath, (string?)xml.Element(S + "legacyDrawing")?.Attribute(R + "id")));
        List<string> authors = _whole ? [.. (comments.Element(S + "authors")?.Elements(S + "author") ?? []).Take(SheetComments.MaxComments).Select(a => a.Value)] : [];
        foreach (var comment in comments.Element(S + "commentList")?.Elements(S + "comment") ?? [])
        {
            if (sheet.Comments.Count >= SheetComments.MaxComments)
                break;
            if (!CellRange.TryParseCell((string?)comment.Attribute("ref") ?? "", out var row, out var column) || comment.Element(S + "text") is not { } text)
                continue;
            var (plain, runs) = RichText(text);
            SheetComments.Add(sheet, row, column, plain, runs, vml, SheetComments.Author(authors, Index(comment, "authorId")));
        }
    }

    /// <summary>
    /// A chart sheet: its page setup, the chart of its drawing with its anchor, and the pictures and shapes over it;
    /// null when it has no chart ChartReader draws.
    /// </summary>
    private Worksheet? ChartSheet(string name, XElement xml, string partPath)
    {
        if (_package.Target(partPath, (string?)xml.Element(S + "drawing")?.Attribute(R + "id")) is not { } drawing)
            return null;
        var view = xml.Element(S + "sheetViews")?.Elements(S + "sheetView").FirstOrDefault();
        return ChartSheetOf(_package, drawing, name, PageSetup(xml, partPath), On(view?.Attribute("zoomToFit")), _theme?.Root, _charts);
    }

    /// <summary>The printed chart sheet of drawing part <paramref name="drawing"/> (XLSX and XLSB); null without a chart ChartReader draws.</summary>
    internal static Worksheet? ChartSheetOf(OpcPackage package, string drawing, string name, SheetPageSetup setup, bool fillsPage, XElement? theme, ChartBudget charts)
    {
        var (chart, over, _) = XlsxDrawing.ChartSheet(package, drawing, theme, charts);
        if (chart is null)
            return null;
        var sheet = new Worksheet(name)
        {
            PageSetup = setup,
            Chart = chart.Chart,
            UncachedChart = chart.Uncached,
            ChartAnchor = chart.To is null ? (chart.OffsetX, chart.OffsetY, chart.Width, chart.Height) : null,
            ChartFillsPage = fillsPage,
        };
        // Only drawings placed by position and size share the chart's space (a chart sheet has no cells).
        sheet.Drawings.AddRange(over.Where(d => d.To is null));
        return sheet;
    }

    // ───────────────────────── Page setup ─────────────────────────

    private SheetPageSetup PageSetup(XElement xml, string partPath)
    {
        var page = xml.Element(S + "pageSetup");
        var setup = page is null ? SheetPageSetup.ForRegion() : new SheetPageSetup { PaperWidth = Sheets.Paper.Letter.Width, PaperHeight = Sheets.Paper.Letter.Height };
        if (page is not null)
        {
            if (Number(page.Attribute("paperSize")) is { } code && Sheets.Paper.FromCode((int)code) is { } paper)
                setup = setup with { PaperWidth = paper.Width, PaperHeight = paper.Height };
            if (Sheets.Paper.Length((string?)page.Attribute("paperWidth")) is { } paperWidth && Sheets.Paper.Length((string?)page.Attribute("paperHeight")) is { } paperHeight)
                setup = setup with { PaperWidth = paperWidth, PaperHeight = paperHeight };
            setup = setup with
            {
                Landscape = (string?)page.Attribute("orientation") == "landscape",
                Scale = Number(page.Attribute("scale")) is { } scale and >= 10 and <= 400 ? (int)scale : 100,
                FitWidth = Number(page.Attribute("fitToWidth")) is { } across and >= 0 and <= 32767 ? (int)across : 1,
                FitHeight = Number(page.Attribute("fitToHeight")) is { } down and >= 0 and <= 32767 ? (int)down : 1,
                OverThenDown = (string?)page.Attribute("pageOrder") == "overThenDown",
                FirstPageNumber = On(page.Attribute("useFirstPageNumber")) && Number(page.Attribute("firstPageNumber")) is { } first and >= -32768 and <= 32767 ? (int)first : null,
                Comments = (string?)page.Attribute("cellComments") switch
                {
                    "atEnd" => SheetCommentsPrint.AtEnd,
                    "asDisplayed" => SheetCommentsPrint.AsDisplayed,
                    _ => SheetCommentsPrint.None,
                },
            };
        }
        setup = setup with { FitToPage = On(xml.Element(S + "sheetPr")?.Element(S + "pageSetUpPr")?.Attribute("fitToPage")) };
        if (xml.Element(S + "pageMargins") is { } margins)
        {
            double Margin(string name, double fallback) => Number(margins.Attribute(name)) is { } inches and >= 0 and <= 50 ? inches * 72 : fallback;
            setup = setup with
            {
                LeftMargin = Margin("left", setup.LeftMargin),
                RightMargin = Margin("right", setup.RightMargin),
                TopMargin = Margin("top", setup.TopMargin),
                BottomMargin = Margin("bottom", setup.BottomMargin),
                HeaderMargin = Margin("header", setup.HeaderMargin),
                FooterMargin = Margin("footer", setup.FooterMargin),
            };
        }
        if (xml.Element(S + "printOptions") is { } options)
        {
            setup = setup with
            {
                PrintGridLines = On(options.Attribute("gridLines")),
                PrintHeadings = On(options.Attribute("headings")),
                CenterHorizontally = On(options.Attribute("horizontalCentered")),
                CenterVertically = On(options.Attribute("verticalCentered")),
            };
        }
        if (xml.Element(S + "headerFooter") is { } hf)
        {
            string? Text(string element) => hf.Element(S + element)?.Value;
            setup = setup with
            {
                HeaderFooter = new SheetHeaderFooter
                {
                    OddHeader = Text("oddHeader"),
                    OddFooter = Text("oddFooter"),
                    EvenHeader = Text("evenHeader"),
                    EvenFooter = Text("evenFooter"),
                    FirstHeader = Text("firstHeader"),
                    FirstFooter = Text("firstFooter"),
                    DifferentOddEven = On(hf.Attribute("differentOddEven")),
                    DifferentFirst = On(hf.Attribute("differentFirst")),
                    ScaleWithDocument = hf.Attribute("scaleWithDoc") is not { } scaleWith || On(scaleWith),
                    AlignWithMargins = hf.Attribute("alignWithMargins") is not { } align || On(align),
                    Pictures = _package.Target(partPath, (string?)xml.Element(S + "legacyDrawingHF")?.Attribute(R + "id")) is { } vml ? HeaderPictures(_package, vml) : [],
                },
            };
        }
        return setup;
    }

    /// <summary>The pictures of headers and footers: VML shapes named LH, CH, RH, LF, CF, RF (+ FIRST / EVEN).</summary>
    internal static Dictionary<string, (byte[], double, double)> HeaderPictures(OpcPackage package, string vmlPath)
    {
        var pictures = new Dictionary<string, (byte[], double, double)>(StringComparer.OrdinalIgnoreCase);
        XDocument? vml;
        try
        {
            vml = package.Part(vmlPath);
        }
        catch (InvalidDataException)
        {
            return pictures; // VML that isn't well-formed XML: the header keeps its text
        }
        foreach (var shape in vml?.Root?.Descendants(V + "shape") ?? [])
        {
            var id = (string?)shape.Attribute("id");
            var relation = (string?)shape.Element(V + "imagedata")?.Attribute(O + "relid") ?? (string?)shape.Element(V + "imagedata")?.Attribute(R + "id");
            if (id is null || package.Target(vmlPath, relation) is not { } image || package.Bytes(image, MaxPictureBytes) is not { } data)
                continue;
            var style = ((string?)shape.Attribute("style") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split(':', 2)).Where(p => p.Length == 2).GroupBy(p => p[0].Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.OrdinalIgnoreCase);
            pictures[id] = (data, Css(style.GetValueOrDefault("width")) ?? 0, Css(style.GetValueOrDefault("height")) ?? 0);
        }
        return pictures;
    }

    /// <summary>A VML style length ("100pt", "1.5in", "40px") in points.</summary>
    private static double? Css(string? length)
    {
        if (length is null)
            return null;
        var points = OdsReader.Points(length);
        return points is > 0 and < 10_000 ? points : null;
    }

    // ───────────────────────── Cells ─────────────────────────

    /// <summary>
    /// The displayed text of a cell, and for numbers (dates included) and booleans the value behind it. Dates in a
    /// 1904-based workbook are moved to the 1900 date system, so the value means the same in every workbook.
    /// </summary>
    private SheetCell Value(XElement cell, CellStyle style, string format)
    {
        var type = (string?)cell.Attribute("t") ?? "n";
        var raw = cell.Element(S + "v")?.Value;
        switch (type)
        {
            case "s":
                if (int.TryParse(raw, out var index) && index >= 0 && index < _sharedStrings.Count)
                    return new SheetCell(_sharedStrings[index].Text, style) { Runs = _sharedStrings[index].Runs };
                return new SheetCell("", style);
            case "inlineStr":
                if (cell.Element(S + "is") is { } inline)
                {
                    var (text, runs) = RichText(inline);
                    return new SheetCell(text, style) { Runs = runs };
                }
                return new SheetCell(raw ?? "", style);
            case "str":
                return new SheetCell(raw ?? "", style);
            case "e":
                return new SheetCell(raw ?? "", style) { IsError = true };
            case "b":
                var on = raw is "1" or "true";
                return new SheetCell(on ? "TRUE" : "FALSE", style) { Value = on ? 1 : 0, IsBoolean = true };
            case "d":
                return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    ? Number(NumberFormatter.ToSerial(date) - (_date1904 ? Date1904Offset : 0), style, format)
                    : new SheetCell(raw ?? "", style);
            default:
                return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
                    ? Number(number, style, format)
                    : new SheetCell(raw ?? "", style);
        }
    }

    /// <param name="value">The stored number, in the workbook's own date system.</param>
    private SheetCell Number(double value, CellStyle style, string format) => new(_formatter.Format(value, format), style, IsNumber: true)
    {
        Value = _date1904 && _formatter.IsDate(format) ? value + Date1904Offset : value,
        NumberFormat = NumberFormatter.IsGeneral(format) ? null : format,
    };
}
