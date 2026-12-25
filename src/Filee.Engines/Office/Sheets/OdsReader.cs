// ODS (OpenDocument spreadsheet, LibreOffice Calc) → Workbook, read directly from content.xml, styles.xml and
// settings.xml without LibreOffice: sheets, repeated rows and columns (the huge empty repeats that end every sheet
// are skipped, not expanded), merged cells, values with the text Calc shows (the cached text:p), number formats as
// Excel codes (OdsNumberStyles), cell styles (font, colour, fill, borders, alignment, wrapping), column widths, row
// heights, hidden rows / columns / sheets and frozen rows, and for printing each sheet's page style (paper, margins,
// scale, page order, centring, grid and headings, headers and footers with their fields), print ranges, repeated
// rows and columns, manual page breaks, rotation, indent and shrink to fit, charts (embedded chart objects in
// frames anchored to a cell or the sheet, read by OdfChartReader once every sheet is read, so their ranges into the
// sheets take the cells' values; they keep their place among the other drawings), pictures and shapes (OdsDrawing),
// and the notes on cells (office:annotation: their text, and the box of a shown one) with the page style's print
// option, for the printer: "annotations" lists them after the sheet, else the shown ones print in their boxes with the
// drawings (as Calc prints a shown note with the drawing layer; not checked against Calc). Conditional
// formats and sparklines: OdsConditionalFormats; filters, tables, validations and names for another spreadsheet:
// OdsSheetData. Other objects are not read.
//
// A small file can stand for a huge sheet (repeats of rows, cells and spaces): the cells the repeats expand to, the
// characters of all cells as repeated, and the merged areas are counted, and a file past a limit is refused.

using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Engines.Documents;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Office.Sheets;

internal sealed class OdsReader
{
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Config = "urn:oasis:names:tc:opendocument:xmlns:config:1.0";
    private static readonly XNamespace Manifest = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";
    private static readonly XNamespace Loext = "urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0";
    private static readonly XNamespace Style = OdsNumberStyles.Style;
    private static readonly XNamespace Fo = OdsNumberStyles.Fo;
    private static readonly XNamespace Number = OdsNumberStyles.Number;
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Svg = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";

    /// <summary>Rows or columns past its anchor a drawing's size is taken to reach at most, for the sizes the sheet keeps.</summary>
    private const int MaxDrawingReach = 100_000;

    /// <summary>Chart frames of one sheet read at most; the rest are left out.</summary>
    private const int MaxCharts = 1000;

    /// <summary>Excel's sheet size; ODS sheets repeat their last empty row and column up to (at least) it.</summary>
    private const int MaxRows = 1_048_576;
    private const int MaxColumns = 16_384;

    /// <summary>
    /// Empty but formatted cells repeated more often than this are the formatted rest of a row or sheet (a coloured
    /// column, a bordered page), not content worth a table cell each.
    /// </summary>
    private const int MaxStyledRepeat = 256;

    /// <summary>Points per character of column width (7 pixels of Calibri 11 at 96 dpi), as in the XLSX writer.</summary>
    internal const double PointsPerCharacter = 5.25;

    /// <summary>Points per level of indent: three spaces of Calibri 11.</summary>
    internal const double PointsPerIndent = 7.5;

    private readonly Dictionary<(string Family, string Name), XElement> _styles = [];
    private readonly Dictionary<string, XElement> _dataStyles = [];
    private readonly Dictionary<string, (CellStyle Style, string? DataStyle)> _cellStyles = [];
    private readonly Dictionary<string, string?> _formats = [];
    private readonly Dictionary<string, DifferentialStyle?> _differentials = [];
    private readonly Dictionary<string, int> _frozenRows = [];

    /// <summary>The windows of the tables, and the one that is open, for another spreadsheet.</summary>
    private readonly Dictionary<string, SheetView> _views = [];
    private string? _activeTable;

    /// <summary>The window of a table the settings don't name.</summary>
    private SheetView _usualView = SheetView.Default;

    /// <summary>A cell style hides its cells on a protected sheet.</summary>
    private bool _hidesContent;

    /// <summary>The columns of the table before each one whose cells aren't locked; null for none.</summary>
    private int[]? _unlocked;

    /// <summary>Some empty cells of the table aren't locked as their columns are, but are repeated too often to be kept.</summary>
    private bool _lostLocks;

    /// <summary>Rows and columns in groups so far, all tables together.</summary>
    private int _outlined;
    private readonly NumberFormatter _formatter = new();
    private readonly Dictionary<string, XElement> _masterPages = [];
    private readonly OdsConditionalFormats _conditional;

    /// <summary>Cells the repeats of all tables expand to at most.</summary>
    private const long MaxCells = 20_000_000;

    /// <summary>Merged areas of all tables (each repeat of a merged cell is one).</summary>
    private const int MaxMerges = 1_000_000;

    /// <summary>Spaces one text:s stands for at most (Calc writes runs of spaces this way, never millions).</summary>
    private const int MaxSpaces = 1024;

    /// <summary>Characters of a header or footer region (Excel keeps 255).</summary>
    private const int MaxHeaderCharacters = 8192;

    /// <summary>Characters of all cells as repeated: as many as one part of the package may hold.</summary>
    private static readonly long MaxCharacters = DocumentLimits.Default.MaxPartBytes;

    private long _cells;
    private long _characters;
    private DocumentPackage? _zip;
    private readonly Charts.ChartBudget _charts = new();

    /// <summary>Chart frames found while reading the sheets, read once all of them are (their ranges look into any).</summary>
    private readonly List<(XElement Frame, int Row, int Column, Worksheet Sheet, int Position)> _chartFrames = [];

    /// <summary>The gradients of the styles (draw:gradient) by draw:name.</summary>
    private readonly Dictionary<string, XElement> _gradients = new(StringComparer.Ordinal);
    private Workbook? _book;
    private long _merges;

    /// <summary>Characters of the cell being read that are counted already (counted as its text grows).</summary>
    private int _counted;
    private readonly Dictionary<string, XElement> _pageLayouts = [];
    private XElement? _defaultCellStyle;
    private XElement? _defaultGraphicStyle;

    /// <summary>The document's language for dates without a data style ("en-US"), once asked for.</summary>
    private string? _language;

    /// <summary>The spreadsheet goes to another one: what only spreadsheets keep is read too.</summary>
    private bool _whole;

    /// <summary>Reads what sheets have for working with their cells; for another spreadsheet.</summary>
    private OdsSheetData? _data;

    /// <summary>The sheets' names, for links to a sheet.</summary>
    private HashSet<string> _sheetNames = [];

    private OdsReader() => _conditional = new OdsConditionalFormats(name => Find("table-cell", name), Differential);

    /// <summary>Reads every visible sheet of <paramref name="path"/>.</summary>
    public static Workbook Read(string path) => Read(path, whole: false);

    /// <summary>Reads <paramref name="path"/> as far as its output needs it.</summary>
    /// <param name="whole">For another spreadsheet: also what only spreadsheets keep (hidden sheets, hyperlinks, formulas).</param>
    internal static Workbook Read(string path, bool whole)
    {
        using var zip = DocumentPackage.Open(path, DocumentLimits.Default,
            () => new InvalidDataException("The file is not an OpenDocument spreadsheet (no ZIP). It may be damaged."));
        if (IsEncrypted(zip))
            throw new InvalidDataException("The spreadsheet is protected with a password (encrypted). Remove the password in LibreOffice and convert it again.");
        var content = Load(zip, "content.xml") ?? throw new InvalidDataException("The file is not an OpenDocument spreadsheet (no content.xml).");
        var spreadsheet = content.Root?.Element(Office + "body")?.Element(Office + "spreadsheet")
                          ?? throw new InvalidDataException("The file is not an OpenDocument spreadsheet (no office:spreadsheet).");

        var book = new Workbook();
        var reader = new OdsReader { _zip = zip, _whole = whole, _book = book };
        reader.ReadStyles(Load(zip, "styles.xml"), content);
        reader.ReadSettings(Load(zip, "settings.xml"));
        if (whole)
        {
            Calculation(spreadsheet.Element(Table + "calculation-settings"), book);
            reader._data = new OdsSheetData(book, spreadsheet);
            SheetLosses.Properties(book, Load(zip, "meta.xml")?.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "meta"));
            if (zip.Entries.Any(e => OdsSheetData.IsMacro(e.FullName)))
                book.LeaveOut(SpreadsheetConverter.MacrosPart);
            reader._sheetNames = [.. spreadsheet.Elements(Table + "table").Where(table => !OdsSheetData.IsCopyOfOther(table)).Select(table => (string?)table.Attribute(Table + "name") ?? "Sheet")];
        }
        if (reader._defaultCellStyle?.Element(Style + "text-properties") is { } font)
        {
            if (((string?)font.Attribute(Style + "font-name") ?? (string?)font.Attribute(Fo + "font-family")) is { Length: > 0 } name)
                book.DefaultFontName = name.Trim('\'', '"');
            if (Points((string?)font.Attribute(Fo + "font-size")) is { } size and > 0 and <= 409)
                book.DefaultFontSize = size;
        }
        // Names of cells, for the formulas of conditional formats.
        foreach (var name in spreadsheet.Elements(Table + "named-expressions").Elements(Table + "named-range"))
        {
            if ((string?)name.Attribute(Table + "name") is { } text && (string?)name.Attribute(Table + "cell-range-address") is { } address
                && OdsFormula.Reference(address) is { } cells)
                book.Names[text] = cells;
        }
        reader._data?.Names(spreadsheet, book.Names, book.HiddenNames);
        var hidden = new List<XElement>();
        foreach (var table in spreadsheet.Elements(Table + "table"))
        {
            if (whole && OdsSheetData.IsCopyOfOther(table))
            {
                book.LeaveOut(SheetLosses.ExternalPart);
                continue;
            }
            var hides = false;
            var tableStyle = reader.Find("table", (string?)table.Attribute(Table + "style-name"));
            if ((string?)tableStyle?.Element(Style + "table-properties")?.Attribute(Table + "display") == "false")
            {
                if (!whole)
                {
                    hidden.Add(table);
                    continue;
                }
                hides = true;
            }
            var sheet = reader.ReadTable(table);
            sheet.Visibility = hides ? SheetVisibility.Hidden : SheetVisibility.Visible;
            sheet.PageSetup = reader.PageSetup((string?)tableStyle?.Attribute(Style + "master-page-name") ?? "Default");
            if (whole && tableStyle?.Element(Style + "table-properties")?.Element(Style + "background-image")?.Attribute(XLink + "href") is not null)
                book.LeaveOut(SpreadsheetConverter.PicturesPart);
            sheet.RightToLeft = whole && (string?)tableStyle?.Element(Style + "table-properties")?.Attribute(Style + "writing-mode") == "rl-tb";
            // table:tab-color; before OpenDocument 1.3 in LibreOffice's own namespace.
            if (whole)
                sheet.TabColor = XlsWriter.HexColor(tableStyle?.Element(Style + "table-properties")?.Attributes().FirstOrDefault(a => a.Name.LocalName == "tab-color")?.Value) is { } tab ? "#" + tab : null;
            sheet.PrintArea.AddRange(PrintRanges((string?)table.Attribute(Table + "print-ranges")));
            book.Sheets.Add(sheet);
            reader._data?.Names(table, sheet.Names, sheet.HiddenNames);
        }
        reader._data?.Filters();
        // Each chart goes where it was among the sheet's drawings (the charts placed before it moved that place on).
        var placed = new Dictionary<Worksheet, int>();
        foreach (var (frame, row, column, sheet, position) in reader._chartFrames)
        {
            var before = placed.GetValueOrDefault(sheet);
            if (reader.PlaceChart(frame, row, column, sheet, Math.Min(position + before, sheet.Drawings.Count)))
                placed[sheet] = before + 1;
            else if (whole)
                book.LeaveOut(frame.Element(Draw + "object") is { } other && reader.IsChart(other) ? SpreadsheetConverter.ChartsPart : SheetDrawingLosses.ObjectsPart);
        }
        // The cells' drawings come row by row; what lies over what is in their numbers.
        foreach (var sheet in whole ? book.Sheets : [])
        {
            if (sheet.Drawings.Exists(d => d.Order != 0))
            {
                var ordered = sheet.Drawings.OrderBy(d => d.Order).ToList();
                sheet.Drawings.Clear();
                sheet.Drawings.AddRange(ordered);
            }
        }
        // Hidden sheets are read only when a conditional format's formula points to them.
        if (hidden.Count > 0 && ConditionalFormatting.SheetsPointedTo(book) is { Count: > 0 } wanted)
            book.FormulaSheets.AddRange(hidden.Where(table => wanted.Contains((string?)table.Attribute(Table + "name") ?? "")).Select(reader.ReadTable));
        return book;
    }

    /// <summary>A part as XML within the document limits; a part that isn't well-formed XML is damage.</summary>
    private static XDocument? Load(DocumentPackage zip, string name)
    {
        if (zip.GetEntry(name) is not { } entry)
            return null;
        try
        {
            // Whitespace is meaningful inside paragraphs (a space between two spans).
            return zip.LoadXml(entry, preserveWhitespace: true);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"The part {name} of the spreadsheet is not well-formed XML ({ex.Message}).", ex);
        }
    }

    /// <summary>Encrypted packages keep a readable manifest that lists how each part is encrypted.</summary>
    private static bool IsEncrypted(DocumentPackage zip) =>
        Load(zip, "META-INF/manifest.xml")?.Descendants(Manifest + "encryption-data").Any() == true;

    // ───────────────────────── Styles ─────────────────────────

    private void ReadStyles(XDocument? styles, XDocument content)
    {
        var containers = new[]
        {
            styles?.Root?.Element(Office + "styles"),
            styles?.Root?.Element(Office + "automatic-styles"),
            content.Root?.Element(Office + "automatic-styles"),
        };
        foreach (var page in styles?.Root?.Element(Office + "master-styles")?.Elements(Style + "master-page") ?? [])
        {
            if ((string?)page.Attribute(Style + "name") is { } pageName)
                _masterPages[pageName] = page;
        }
        foreach (var element in containers.Where(c => c is not null).SelectMany(c => c!.Elements()))
        {
            var name = (string?)element.Attribute(Style + "name");
            if (element.Name == Style + "page-layout" && name is not null)
                _pageLayouts[name] = element;
            if (element.Name == Style + "default-style" && (string?)element.Attribute(Style + "family") == "table-cell")
                _defaultCellStyle = element;
            else if (element.Name == Style + "default-style" && (string?)element.Attribute(Style + "family") == "graphic")
                _defaultGraphicStyle = element;
            else if (element.Name == Style + "style" && name is not null)
                _styles[((string?)element.Attribute(Style + "family") ?? "", name)] = element;
            else if (element.Name.Namespace == Number && name is not null)
                _dataStyles[name] = element;
            else if (element.Name == Draw + "gradient" && (string?)element.Attribute(Draw + "name") is { } gradientName)
                _gradients[gradientName] = element;
            else if (_whole && element.Name == Draw + "fill-image" && (string?)element.Attribute(Draw + "name") is { } imageName)
                _styles[(OdsDrawing.FillImage, imageName)] = element;
            else if (_whole && element.Name == Text + "list-style" && name is not null)
                _styles[(OdsDrawing.ListStyle, name)] = element;
        }
    }

    private XElement? Find(string family, string? name) =>
        name is not null && _styles.TryGetValue((family, name), out var style) ? style : null;

    /// <summary>What a cell style and its parents change of a cell a conditional format gives it to; null when there is none.</summary>
    private DifferentialStyle? Differential(string name)
    {
        if (_differentials.TryGetValue(name, out var known))
            return known;
        var chain = new List<XElement>();
        for (var style = Find("table-cell", name); style is not null && chain.Count < 20; style = Find("table-cell", (string?)style.Attribute(Style + "parent-style-name")))
            chain.Insert(0, style);
        var props = new StyleProperties();
        string? dataStyle = null;
        foreach (var style in chain)
        {
            props.Apply(style);
            dataStyle = (string?)style.Attribute(Style + "data-style-name") ?? dataStyle;
        }
        var format = FormatOf(dataStyle);
        return _differentials[name] = chain.Count == 0 ? null
            : props.ToDifferentialStyle() with { NumberFormat = format is null || NumberFormatter.IsGeneral(format) ? null : format };
    }

    /// <summary>A cell style with its parents and the default style applied, and its data style name.</summary>
    private (CellStyle Style, string? DataStyle) CellStyleOf(string? name)
    {
        name ??= "Default";
        if (_cellStyles.TryGetValue(name, out var cached))
            return cached;

        var chain = new List<XElement>();
        for (var style = Find("table-cell", name); style is not null && chain.Count < 20; style = Find("table-cell", (string?)style.Attribute(Style + "parent-style-name")))
            chain.Insert(0, style);
        if (_defaultCellStyle is not null)
            chain.Insert(0, _defaultCellStyle);

        var props = new StyleProperties();
        string? dataStyle = null;
        foreach (var style in chain)
        {
            props.Apply(style);
            dataStyle = (string?)style.Attribute(Style + "data-style-name") ?? dataStyle;
        }
        _hidesContent |= props.HidesContent;
        return _cellStyles[name] = (props.ToCellStyle(_whole), dataStyle);
    }

    /// <summary>The Excel format code of a data style (cached), null when there is none.</summary>
    private string? FormatOf(string? dataStyle)
    {
        if (dataStyle is null)
            return null;
        if (!_formats.TryGetValue(dataStyle, out var format))
        {
            _formats[dataStyle] = format = _dataStyles.TryGetValue(dataStyle, out var style)
                ? OdsNumberStyles.ToExcel(style, name => _dataStyles.GetValueOrDefault(name))
                : null;
        }
        return format;
    }

    // ───────────────────────── Page styles ─────────────────────────

    /// <summary>
    /// A master page's page layout as Excel's page setup. Calc's top and bottom margins end where the header and
    /// footer start; Excel's go to the cells, with the header margin between: the header's height (fo:min-height,
    /// which holds its spacing to the cells) is added to them, as LibreOffice does when it saves XLSX. An XLSX with
    /// a 1 in top margin and a 0.5 in header margin comes back from Calc as 1.27 cm + a 1.27 cm header.
    /// </summary>
    private SheetPageSetup PageSetup(string masterName)
    {
        if (!_masterPages.TryGetValue(masterName, out var master)
            || (string?)master.Attribute(Style + "page-layout-name") is not { } layoutName || !_pageLayouts.TryGetValue(layoutName, out var layout))
            return SheetPageSetup.Unset;
        var page = layout.Element(Style + "page-layout-properties");
        double Length(XElement? element, string name, double fallback) => Points((string?)element?.Attribute(Fo + name)) is { } points and >= 0 and < 14_400 ? points : fallback;
        var setup = new SheetPageSetup();
        if (Points((string?)page?.Attribute(Fo + "page-width")) is { } width and >= 36 and <= 14_400 && Points((string?)page?.Attribute(Fo + "page-height")) is { } height and >= 36 and <= 14_400)
            setup = setup with { PaperWidth = width, PaperHeight = height };
        var print = ((string?)page?.Attribute(Style + "print") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var centering = (string?)page?.Attribute(Style + "table-centering");
        var scaleTo = (string?)page?.Attribute(Style + "scale-to");
        var pages = int.TryParse((string?)page?.Attribute(Style + "scale-to-pages"), out var n) && n > 0 ? n : 0;
        var across = int.TryParse((string?)(page?.Attribute(Style + "scale-to-X") ?? page?.Attribute(Loext + "scale-to-X")), out var x) && x >= 0 ? x : -1;
        var down = int.TryParse((string?)(page?.Attribute(Style + "scale-to-Y") ?? page?.Attribute(Loext + "scale-to-Y")), out var y) && y >= 0 ? y : -1;
        setup = setup with
        {
            Landscape = (string?)page?.Attribute(Style + "print-orientation") == "landscape",
            LeftMargin = Length(page, "margin-left", setup.LeftMargin),
            RightMargin = Length(page, "margin-right", setup.RightMargin),
            TopMargin = Length(page, "margin-top", setup.TopMargin),
            BottomMargin = Length(page, "margin-bottom", setup.BottomMargin),
            PrintGridLines = print.Contains("grid"),
            PrintHeadings = print.Contains("headers"),
            OverThenDown = (string?)page?.Attribute(Style + "print-page-order") == "ltr",
            CenterHorizontally = centering is "horizontal" or "both",
            CenterVertically = centering is "vertical" or "both",
            Scale = scaleTo is { Length: > 1 } percent && percent.EndsWith('%') && double.TryParse(percent[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) && scale is >= 10 and <= 400 ? (int)Math.Round(scale) : 100,
            FitToPage = pages > 0 || across >= 0 || down >= 0,
            FitWidth = across >= 0 ? across : pages > 0 ? pages : 1,
            FitHeight = down >= 0 ? down : pages > 0 ? pages : 1,
            FirstPageNumber = int.TryParse((string?)page?.Attribute(Style + "first-page-number"), out var first) && first is > 0 and < 32768 ? first : null,
            Comments = print.Contains("annotations") ? SheetCommentsPrint.AtEnd : print.Contains("drawings") ? SheetCommentsPrint.AsDisplayed : SheetCommentsPrint.None,
        };
        // A width and height of 0 both with scale-to-pages: Calc's "fit width / height" with 0 = as many as needed.
        if (setup.FitToPage && pages > 0 && across < 0 && down < 0)
            setup = setup with { FitWidth = 0, FitHeight = pages };

        string? Region(XElement? element)
        {
            if (element is null || (string?)element.Attribute(Style + "display") == "false")
                return null;
            var left = element.Element(Style + "region-left");
            var center = element.Element(Style + "region-center");
            var right = element.Element(Style + "region-right");
            if (left is null && center is null && right is null)
                return HeaderFooterText.Code(null, HeaderCode(element), null);
            return HeaderFooterText.Code(HeaderCode(left), HeaderCode(center), HeaderCode(right));
        }
        var header = Region(master.Element(Style + "header"));
        var footer = Region(master.Element(Style + "footer"));
        var headerStyle = layout.Element(Style + "header-style")?.Element(Style + "header-footer-properties");
        var footerStyle = layout.Element(Style + "footer-style")?.Element(Style + "header-footer-properties");
        if (header is not null)
        {
            var extent = Math.Max(Length(headerStyle, "min-height", 0), Length(headerStyle, "margin-bottom", 0));
            setup = setup with { HeaderMargin = setup.TopMargin, TopMargin = setup.TopMargin + extent };
        }
        if (footer is not null)
        {
            var extent = Math.Max(Length(footerStyle, "min-height", 0), Length(footerStyle, "margin-top", 0));
            setup = setup with { FooterMargin = setup.BottomMargin, BottomMargin = setup.BottomMargin + extent };
        }
        var evenHeader = Region(master.Element(Style + "header-left"));
        var evenFooter = Region(master.Element(Style + "footer-left"));
        var firstHeader = Region(master.Element(Loext + "header-first") ?? master.Element(Style + "header-first"));
        var firstFooter = Region(master.Element(Loext + "footer-first") ?? master.Element(Style + "footer-first"));
        return setup with
        {
            HeaderFooter = new SheetHeaderFooter
            {
                OddHeader = header,
                OddFooter = footer,
                EvenHeader = evenHeader ?? header,
                EvenFooter = evenFooter ?? footer,
                FirstHeader = firstHeader ?? header,
                FirstFooter = firstFooter ?? footer,
                DifferentOddEven = evenHeader is not null || evenFooter is not null,
                DifferentFirst = firstHeader is not null || firstFooter is not null,
                ScaleWithDocument = false,
            },
        };
    }

    /// <summary>
    /// The paragraphs of a header region as Excel codes: text (ampersands doubled) and the fields; for another
    /// spreadsheet with the fonts too.
    /// </summary>
    private string? HeaderCode(XElement? region)
    {
        if (region is null)
            return null;
        var sb = new StringBuilder();
        var written = new HeaderPiece("", HeaderField.None, 0, false, false, false, false, false, 0, null, null, null);
        var plain = written;
        var paragraphs = region.Elements(Text + "p").ToList();
        for (var i = 0; i < paragraphs.Count && sb.Length < MaxHeaderCharacters; i++)
        {
            if (i > 0)
                sb.Append('\n');
            HeaderInline(paragraphs[i], sb, plain, ref written);
        }
        HeaderFooterText.Switch(sb, written, plain, _book!.DefaultFontSize); // the next region starts afresh
        if (sb.Length > MaxHeaderCharacters)
            sb.Length = MaxHeaderCharacters;
        return sb.ToString();
    }

    /// <param name="font">The font of the element's text.</param>
    /// <param name="written">The font the codes so far have switched to.</param>
    private void HeaderInline(XElement element, StringBuilder sb, HeaderPiece font, ref HeaderPiece written)
    {
        if (_whole && Find("text", (string?)element.Attribute(Text + "style-name")) is { } style)
        {
            var props = new StyleProperties();
            props.Apply(style);
            var run = props.ToRun();
            font = font with
            {
                Bold = run.Bold ?? font.Bold,
                Italic = run.Italic ?? font.Italic,
                Underline = run.Underline ?? font.Underline,
                Strike = run.Strike ?? font.Strike,
                Script = run.Script ?? font.Script,
                Font = run.FontName ?? font.Font,
                Size = run.FontSize ?? font.Size,
                Color = run.Color ?? font.Color,
            };
        }
        foreach (var node in element.Nodes())
        {
            if (sb.Length >= MaxHeaderCharacters)
                return;
            if (node is XText { Value.Length: > 0 } text)
            {
                HeaderFooterText.Switch(sb, written, font, _book!.DefaultFontSize);
                written = font;
                sb.Append(text.Value.Replace("&", "&&", StringComparison.Ordinal));
            }
            else if (node is XElement child)
            {
                var code = child.Name.LocalName switch
                {
                    "page-number" => "&P",
                    "page-count" => "&N",
                    "sheet-name" => "&A",
                    "file-name" => (string?)child.Attribute(Text + "display") switch { "full" => "&Z&F", "path" when _whole => "&Z", _ => "&F" },
                    "title" => "&F",
                    "date" => "&D",
                    "time" => "&T",
                    "s" => new string(' ', Math.Min(Repeat(child, Text + "c"), MaxSpaces)),
                    "line-break" => "\n",
                    _ => null,
                };
                if (code is not null && child.Name.Namespace == Text)
                {
                    HeaderFooterText.Switch(sb, written, font, _book!.DefaultFontSize);
                    written = font;
                    sb.Append(code);
                }
                else
                {
                    HeaderInline(child, sb, font, ref written);
                }
            }
        }
    }

    /// <summary>
    /// The ranges of table:print-ranges ("Sheet1.A1:Sheet1.D20 $'My sheet'.$F$1:.$G$5"); the sheet names are left out.
    /// </summary>
    internal static List<CellRange> PrintRanges(string? value)
    {
        var ranges = new List<CellRange>();
        if (string.IsNullOrWhiteSpace(value))
            return ranges;
        foreach (var part in SplitOutsideQuotes(value, ' '))
        {
            var ends = SplitOutsideQuotes(part, ':').Select(e => e[(e.LastIndexOf('.') + 1)..].Replace("$", "", StringComparison.Ordinal)).ToList();
            if (ends.Count is 1 or 2 && CellRange.Parse(string.Join(':', ends)) is { } range && range.Bottom <= SheetPagination.MaxRow && range.Right <= SheetPagination.MaxColumn)
                ranges.Add(range);
        }
        return ranges;
    }

    private static List<string> SplitOutsideQuotes(string value, char separator)
    {
        var parts = new List<string>();
        var quoted = false;
        var start = 0;
        for (var i = 0; i <= value.Length; i++)
        {
            if (i < value.Length && value[i] == '\'')
                quoted = !quoted;
            if (i == value.Length || value[i] == separator && !quoted)
            {
                if (i > start)
                    parts.Add(value[start..i]);
                start = i + 1;
            }
        }
        return parts;
    }

    /// <summary>Formatting properties of one style; unset ones inherit from the parent style.</summary>
    private sealed class StyleProperties
    {
        private bool? _bold, _italic, _underline, _double, _strike, _wrap, _shrink, _stacked, _repeat;
        private int? _script;
        private double? _size, _rotation, _indent;
        private string? _protect;
        private string? _color, _fill, _textAlign, _alignSource, _verticalAlign, _font;
        private CellBorder? _left, _right, _top, _bottom, _diagonalUp, _diagonalDown;

        /// <summary>What the printer doesn't draw, by attribute: whether the style asks for it.</summary>
        private readonly Dictionary<XName, bool> _undrawn = [];

        public void Apply(XElement style)
        {
            if (style.Element(Style + "text-properties") is { } text)
            {
                if ((Attr(text, Fo + "font-weight") ?? Attr(text, Style + "font-weight-asian")) is { } weight)
                    _bold = weight == "bold" || int.TryParse(weight, out var w) && w >= 600;
                if ((Attr(text, Fo + "font-style") ?? Attr(text, Style + "font-style-asian")) is { } italic)
                    _italic = italic is "italic" or "oblique";
                if (Attr(text, Style + "text-underline-style") is { } underline)
                    _underline = underline != "none";
                if (Attr(text, Style + "text-underline-type") is { } lines)
                    _double = lines == "double";
                if (Attr(text, Style + "text-position") is { } position)
                    _script = position.Split(' ')[0] switch
                    {
                        "super" => 1,
                        "sub" => -1,
                        var raised => double.TryParse(raised.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) && double.IsFinite(percent) ? Math.Sign(percent) : 0,
                    };
                foreach (var (name, neutral) in Undrawn)
                {
                    if (Attr(text, name) is { } value)
                        _undrawn[name] = !neutral.Contains(value);
                }
                if (Attr(text, Style + "text-line-through-style") is { } strike)
                    _strike = strike != "none";
                if (Points(Attr(text, Fo + "font-size")) is { } size)
                    _size = size;
                if (Color(Attr(text, Fo + "color")) is { } color)
                    _color = color;
                if ((Attr(text, Style + "font-name") ?? Attr(text, Fo + "font-family")) is { Length: > 0 } font)
                    _font = font.Trim('\'', '"');
            }
            if (style.Element(Style + "table-cell-properties") is { } cell)
            {
                if (Attr(cell, Fo + "background-color") is { } fill)
                    _fill = fill == "transparent" ? null : Color(fill);
                if (Attr(cell, Fo + "border") is { } all)
                    _left = _right = _top = _bottom = Border(all);
                _left = Border(Attr(cell, Fo + "border-left")) ?? _left;
                _right = Border(Attr(cell, Fo + "border-right")) ?? _right;
                _top = Border(Attr(cell, Fo + "border-top")) ?? _top;
                _bottom = Border(Attr(cell, Fo + "border-bottom")) ?? _bottom;
                _verticalAlign = Attr(cell, Style + "vertical-align") ?? _verticalAlign;
                if (Attr(cell, Fo + "wrap-option") is { } wrap)
                    _wrap = wrap == "wrap";
                _alignSource = Attr(cell, Style + "text-align-source") ?? _alignSource;
                if (Attr(cell, Style + "repeat-content") is { } repeat)
                    _repeat = repeat == "true";
                if (Attr(cell, Style + "print-content") is { } printed)
                    _undrawn[Style + "print-content"] = printed == "false";
                if (Attr(cell, Style + "shrink-to-fit") is { } shrink)
                    _shrink = shrink == "true";
                if (double.TryParse(Attr(cell, Style + "rotation-angle")?.TrimEnd('d', 'e', 'g'), NumberStyles.Float, CultureInfo.InvariantCulture, out var angle))
                    _rotation = angle;
                if (Attr(cell, Style + "direction") is { } direction)
                    _stacked = direction == "ttb";
                _protect = Attr(cell, Style + "cell-protect") ?? _protect;
                _diagonalDown = Border(Attr(cell, Style + "diagonal-tl-br")) ?? _diagonalDown;
                _diagonalUp = Border(Attr(cell, Style + "diagonal-bl-tr")) ?? _diagonalUp;
            }
            if (Attr(style.Element(Style + "paragraph-properties"), Fo + "text-align") is { } align)
                _textAlign = align;
            if (Points(Attr(style.Element(Style + "paragraph-properties"), Fo + "margin-left")) is { } margin)
                _indent = margin;
        }

        /// <summary>Text properties the printer doesn't draw, with the values that ask for nothing.</summary>
        private static readonly (XName Name, string[] Neutral)[] Undrawn =
        [
            (Fo + "text-shadow", ["none"]), (Style + "text-outline", ["false"]), (Style + "text-overline-style", ["none"]), (Style + "font-relief", ["none"]),
            (Style + "text-emphasize", ["none"]), (Fo + "letter-spacing", ["normal", "0", "0cm", "0in", "0mm", "0pt"]), (Style + "text-scale", ["100%"]),
        ];

        /// <summary>What is set of the font, for a piece of rich text.</summary>
        public CellRun ToRun() => new("")
        {
            Bold = _bold,
            Italic = _italic,
            Underline = _underline,
            Strike = _strike,
            FontSize = _size,
            FontName = _font,
            Color = _color,
            Script = _script,
        };

        /// <summary>What is set, for a conditional format.</summary>
        public DifferentialStyle ToDifferentialStyle() => new()
        {
            Fill = _fill,
            Color = _color,
            Bold = _bold,
            Italic = _italic,
            Underline = _underline,
            Strike = _strike,
            Left = _left,
            Right = _right,
            Top = _top,
            Bottom = _bottom,
            FontName = _font,
            FontSize = _size,
            Align = _alignSource is null && _textAlign is null ? null : Align,
            SpecialAlign = _repeat is null && _textAlign is null ? null : SpecialAlign,
            DoubleUnderline = _double,
            Script = _script,
            Incomplete = _undrawn.ContainsValue(true),
            VerticalAlign = _verticalAlign is null ? null : VerticalAlign,
            Wrap = _wrap,
            Shrink = _shrink,
            Indent = _indent is null ? null : Indent,
            Rotation = _stacked is null && _rotation is null ? null : _stacked == true ? CellStyle.Stacked : Rotation(_rotation),
            DiagonalUp = _diagonalUp,
            DiagonalDown = _diagonalDown,
        };

        // "value-type" = Calc's automatic alignment (numbers right, text left), like Excel's General.
        private CellAlign Align => _alignSource == "value-type" ? CellAlign.General : _textAlign switch
        {
            "start" or "left" or "justify" => CellAlign.Left,
            "center" => CellAlign.Center,
            "end" or "right" => CellAlign.Right,
            _ => CellAlign.General,
        };

        private CellSpecialAlign SpecialAlign => _repeat == true ? CellSpecialAlign.Fill : _textAlign == "justify" ? CellSpecialAlign.Justify : CellSpecialAlign.None;

        private CellVerticalAlign VerticalAlign => _verticalAlign switch
        {
            "top" => CellVerticalAlign.Top,
            "middle" => CellVerticalAlign.Center,
            _ => CellVerticalAlign.Bottom,
        };

        private int Indent => _indent is > 0 and < 2000 ? (int)Math.Round(_indent.Value / PointsPerIndent) : 0;

        /// <summary>Calc hides the whole cell on a protected sheet, not only its formula: no other format does.</summary>
        public bool HidesContent => _protect == "hidden-and-protected";

        /// <param name="locks">Whether the cell is locked is read too; without a word on it, it is (as in Calc).</param>
        public CellStyle ToCellStyle(bool locks) => new()
        {
            Unlocked = locks && _protect is "none" or "formula-hidden",
            HidesFormula = locks && _protect is not null && (HidesContent || _protect.Contains("formula-hidden", StringComparison.Ordinal)),
            Bold = _bold ?? false,
            Italic = _italic ?? false,
            Underline = _underline ?? false,
            Strike = _strike ?? false,
            FontSize = _size,
            Color = _color,
            Fill = _fill,
            Align = Align,
            VerticalAlign = VerticalAlign,
            Wrap = _wrap ?? false,
            Shrink = _shrink ?? false,
            FontName = _font,
            DoubleUnderline = _underline == true && _double == true,
            Script = _script ?? 0,
            SpecialAlign = SpecialAlign,
            Indent = Indent,
            Rotation = _stacked == true ? CellStyle.Stacked : Rotation(_rotation),
            DiagonalUp = _diagonalUp ?? CellBorder.None,
            DiagonalDown = _diagonalDown ?? CellBorder.None,
            Left = _left ?? CellBorder.None,
            Right = _right ?? CellBorder.None,
            Top = _top ?? CellBorder.None,
            Bottom = _bottom ?? CellBorder.None,
        };

        /// <summary>Calc's angle (0–360, counter-clockwise) as Excel's -90 to 90.</summary>
        private static int Rotation(double? angle)
        {
            if (angle is not { } a || !double.IsFinite(a))
                return 0;
            var degrees = (int)Math.Round(((a % 360) + 360) % 360);
            return degrees switch
            {
                <= 90 => degrees,
                >= 270 => degrees - 360,
                < 180 => degrees - 180,
                _ => degrees - 180,
            };
        }

        private static string? Attr(XElement? element, XName name) => (string?)element?.Attribute(name);

        /// <summary>"0.75pt solid #000000" → the Excel border style of that weight and pattern.</summary>
        private static CellBorder? Border(string? value)
        {
            if (value is null)
                return null;
            var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var pattern = parts.FirstOrDefault(p => p is "solid" or "dotted" or "dashed" or "dot-dash" or "dot-dot-dash" or "double" or "groove" or "ridge" or "inset" or "outset" or "fine-dashed" or "dash-dot" or "dash-dot-dot" or "none" or "hidden");
            if (pattern is null or "none" or "hidden")
                return CellBorder.None;
            var width = parts.Select(Points).FirstOrDefault(p => p is not null) ?? 0.75;
            var color = parts.Select(Color).FirstOrDefault(c => c is not null);
            var style = pattern switch
            {
                "double" => "double",
                "dotted" => "dotted",
                "dashed" or "fine-dashed" => width > 1.1 ? "mediumDashed" : "dashed",
                "dot-dash" or "dash-dot" => width > 1.1 ? "mediumDashDot" : "dashDot",
                "dot-dot-dash" or "dash-dot-dot" => width > 1.1 ? "mediumDashDotDot" : "dashDotDot",
                _ => width < 0.3 ? "hair" : width <= 1.1 ? "thin" : width <= 2.1 ? "medium" : "thick",
            };
            return new CellBorder(style, color);
        }
    }

    /// <summary>"#1f4e79" → "#1F4E79"; null for anything else.</summary>
    private static string? Color(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit) ? value.ToUpperInvariant() : null;

    /// <summary>An ODF length ("2.258cm", "0.889in", "15pt") in points; null for percentages and garbage.</summary>
    internal static double? Points(string? length)
    {
        if (string.IsNullOrEmpty(length))
            return null;
        var unit = length.TrimStart('-', '+', '.', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        if (!double.TryParse(length.AsSpan(0, length.Length - unit.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return null;
        return unit switch
        {
            "pt" => value,
            "in" => value * 72,
            "cm" => value * 72 / 2.54,
            "mm" => value * 72 / 25.4,
            "pc" => value * 12,
            "px" => value * 0.75,
            _ => null,
        };
    }

    // ───────────────────────── Settings ─────────────────────────

    /// <summary>Frozen rows per sheet (the view settings Calc saves in settings.xml).</summary>
    private void ReadSettings(XDocument? settings)
    {
        var tables = settings?.Descendants(Config + "config-item-map-named").FirstOrDefault(m => (string?)m.Attribute(Config + "name") == "Tables");
        static string? Of(XElement? map, string name) => (string?)map?.Elements(Config + "config-item").FirstOrDefault(i => (string?)i.Attribute(Config + "name") == name);
        _activeTable = Of(tables?.Parent, "ActiveTable");
        var (headings, zeros) = (Of(tables?.Parent, "HasColumnRowHeaders") != "false", Of(tables?.Parent, "ShowZeroValues") != "false");
        _usualView = SheetView.Default with { Headings = headings, Zeros = zeros };
        foreach (var entry in tables?.Elements(Config + "config-item-map-entry") ?? [])
        {
            string? Item(string name) => Of(entry, name);
            if ((string?)entry.Attribute(Config + "name") is not { } sheet)
                continue;
            int Number(string name, int most) => int.TryParse(Item(name), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value <= most ? value : 0;
            var rows = Item("VerticalSplitMode") == "2" ? Number("VerticalSplitPosition", MaxRows - 1) : 0;
            if (rows > 0)
                _frozenRows[sheet] = rows;
            if (!_whole)
                continue;
            var columns = Item("HorizontalSplitMode") == "2" ? Number("HorizontalSplitPosition", MaxColumns - 1) : 0;
            // Split without being frozen: how many of the screen's pixels each pane has isn't a size a file can give another program.
            if (Item("VerticalSplitMode") == "1" || Item("HorizontalSplitMode") == "1")
                _book!.LeaveOut(SheetView.Part);
            var top = Number(rows > 0 ? "PositionTop" : "PositionBottom", MaxRows - 1);
            var left = Number("PositionLeft", MaxColumns - 1);
            // The rows and columns before the window's corner are out of reach while the panes are frozen.
            (top, left) = (rows > 0 && top >= rows ? 0 : top, columns > 0 && left >= columns ? 0 : left);
            if (rows > 0)
                _frozenRows[sheet] = rows - top;
            _views[sheet] = new SheetView
            {
                Zoom = SheetView.ZoomOf(Number("ZoomValue", 9_999)),
                GridLines = Item("ShowGrid") != "false",
                Headings = headings,
                Zeros = zeros,
                TopLeft = (top, left),
                FrozenColumns = columns > 0 ? columns - left : 0,
                PaneTopLeft = rows > 0 || columns > 0 ? (rows > 0 ? Number("PositionBottom", MaxRows - 1) : top, columns > 0 ? Number("PositionRight", MaxColumns - 1) : left) : null,
                ActivePane = Item("ActiveSplitRange") switch
                {
                    "0" => SheetPane.TopLeft,
                    "1" => rows > 0 ? SheetPane.TopRight : SheetPane.BottomRight,
                    "2" => rows > 0 ? SheetPane.BottomLeft : SheetPane.TopLeft,
                    "3" => rows > 0 && columns > 0 ? SheetPane.BottomRight : null,
                    _ => null,
                },
                ActiveCell = (Number("CursorPositionY", MaxRows - 1), Number("CursorPositionX", MaxColumns - 1)),
            };
        }
    }

    // ───────────────────────── Sheets ─────────────────────────

    private sealed record Span(int Start, int Count, double? Size, bool Hidden, string? DefaultStyle);

    private sealed record RowCells(int Column, int Count, SheetCell? Cell, int ColumnSpan, int RowSpan)
    {
        /// <summary>The cells' hyperlink (text:a or a HYPERLINK formula) with its title, or null.</summary>
        public (string Target, string? Title)? Link { get; init; }

        /// <summary>The cells' formula as the file has it, or null.</summary>
        public XAttribute? Formula { get; init; }
    }

    private Worksheet ReadTable(XElement table)
    {
        var name = (string?)table.Attribute(Table + "name") ?? "Sheet";
        var sheet = new Worksheet(name) { WidthsInPoints = true };
        var drawings = new OdsDrawing(_zip!, read: true, styleName => Find("graphic", styleName), _defaultGraphicStyle,
            (family, styleName) => Find(family, styleName), gradientName => _gradients.GetValueOrDefault(gradientName), _whole ? _book : null);
        // Frames and shapes anchored to the sheet (table:shapes) sit from its top-left corner.
        foreach (var element in table.Element(Table + "shapes")?.Elements() ?? [])
            Drawing(element, 0, 0, sheet, drawings);
        int? firstHeaderColumn = null, lastHeaderColumn = null;

        var (columnGroups, rowGroups) = _whole ? (new Groups(table, "table-column-group"), new Groups(table, "table-row-group")) : default;
        var columns = new List<Span>();
        var c = 0;
        foreach (var (column, header) in Children(table, "table-column", "table-header-columns", "table-column-group", "table-columns"))
        {
            if (c >= MaxColumns)
                break;
            var count = Math.Min(Repeat(column, "number-columns-repeated"), MaxColumns - c);
            var columnProperties = Find("table-column", (string?)column.Attribute(Table + "style-name"))?.Element(Style + "table-column-properties");
            var width = Points((string?)columnProperties?.Attribute(Style + "column-width"));
            if ((string?)columnProperties?.Attribute(Fo + "break-before") == "page" && c > 0)
                sheet.ColumnBreaks.Add(c);
            if (header)
            {
                firstHeaderColumn ??= c;
                lastHeaderColumn = c + count - 1;
            }
            columnGroups?.Add(column, c, count);
            columns.Add(new Span(c, count, width / PointsPerCharacter, IsCollapsed(column), (string?)column.Attribute(Table + "default-cell-style-name")));
            c += count;
        }

        (_unlocked, _lostLocks) = (null, false);
        if (_whole)
        {
            foreach (var span in columns)
            {
                if (span.DefaultStyle is not null && CellStyleOf(span.DefaultStyle).Style.Unlocked)
                    sheet.UnlockedColumns.UnionWith(Enumerable.Range(span.Start, span.Count));
            }
            if (sheet.UnlockedColumns.Count > 0)
            {
                _unlocked = new int[MaxColumns + 1];
                for (var i = 0; i < MaxColumns; i++)
                    _unlocked[i + 1] = _unlocked[i] + (sheet.UnlockedColumns.Contains(i) ? 1 : 0);
            }
        }

        var rows = new List<Span>();
        var autoHeights = new List<(int Start, int Count, double Height)>();
        var r = 0;
        var headerRows = 0;
        int? firstHeaderRow = null, lastHeaderRow = null;
        foreach (var (row, header) in Children(table, "table-row", "table-header-rows", "table-row-group", "table-rows"))
        {
            if (r >= MaxRows)
                break;
            var count = Math.Min(Repeat(row, "number-rows-repeated"), MaxRows - r);
            var properties = Find("table-row", (string?)row.Attribute(Table + "style-name"))?.Element(Style + "table-row-properties");
            // Calc saves every row's height; only rows not sized to their content have a custom one.
            var optimal = (string?)properties?.Attribute(Style + "use-optimal-row-height") == "true";
            var height = optimal ? null : Points((string?)properties?.Attribute(Style + "row-height"));
            if (optimal && Points((string?)properties?.Attribute(Style + "row-height")) is { } measured and > 0 and <= 409.5)
                autoHeights.Add((r, count, measured));
            if ((string?)properties?.Attribute(Fo + "break-before") == "page" && r > 0)
                sheet.RowBreaks.Add(r);
            rowGroups?.Add(row, r, count);
            rows.Add(new Span(r, count, height, IsCollapsed(row), null));
            if (header && headerRows == r)
                headerRows += count;
            if (header)
            {
                firstHeaderRow ??= r;
                lastHeaderRow = r + count - 1;
            }

            if (_whole && (string?)row.Attribute(Table + "default-cell-style-name") is { } look && (_unlocked is not null || CellStyleOf(look).Style.Unlocked))
            {
                for (var i = 0; i < count && count <= MaxStyledRepeat; i++)
                    sheet.LockRow(r + i, CellStyleOf(look).Style.Unlocked);
                _lostLocks |= count > MaxStyledRepeat;
            }
            var cells = Cells(row, columns, r, count, sheet);
            Drawings(row, r, sheet, drawings);
            Notes(row, r, sheet, drawings);
            var hasText = cells.Any(run => run.Cell is { Text.Length: > 0 } || run.ColumnSpan > 1 || run.RowSpan > 1 || run.Formula is not null);
            var copies = hasText ? count : cells.Any(run => run.Cell is not null) && count <= MaxStyledRepeat ? count : 0;
            _lostLocks |= copies == 0 && cells.Any(run => run.Cell is { HasContent: false });
            // Repeats multiply: a row of text repeated a million times across every column is billions of cells.
            _cells += (long)copies * cells.Sum(run => (long)run.Count);
            if (_cells > MaxCells)
                throw DocumentLimits.TooLarge($"The spreadsheet repeats its cells more than {DocumentLimits.Count(MaxCells)} times.");
            // Every copy of a cell's text is printed (reading it counted one), and every copy of a merged cell is a
            // merged area.
            Characters(cells.Sum(run => ((long)copies * run.Count - 1) * (run.Cell?.Text.Length ?? 0)));
            _merges += (long)copies * cells.Where(run => run.ColumnSpan > 1 || run.RowSpan > 1).Sum(run => (long)run.Count);
            if (_merges > MaxMerges)
                throw DocumentLimits.Exceeded($"The spreadsheet has more than {DocumentLimits.Count(MaxMerges)} merged cells.");
            foreach (var run in copies > 0 && _whole ? cells : [])
            {
                if (run.Link is var (target, title))
                    Link(sheet, new CellRange(r, run.Column, r + copies - 1, run.Column + run.Count - 1), target, title);
                // A repeated formula would point to the same cells every time: it is kept where it stands once.
                if (run.Formula is not null && copies * (long)run.Count > 1)
                    _book!.LeaveOut(SheetFormulas.Part, copies * run.Count);
            }
            for (var copy = 0; copy < copies; copy++)
            {
                foreach (var run in cells)
                {
                    for (var i = 0; i < run.Count; i++)
                    {
                        if (run.Cell is not null)
                            sheet.Set(r + copy, run.Column + i, run.Cell);
                        if (run.ColumnSpan > 1 || run.RowSpan > 1)
                        {
                            sheet.Merges.Add(new CellRange(r + copy, run.Column + i, Math.Min(r + copy + run.RowSpan - 1, MaxRows - 1),
                                Math.Min(run.Column + i + run.ColumnSpan - 1, MaxColumns - 1)));
                        }
                    }
                    if (run.Formula is { } formula && copies == 1 && run.Count == 1)
                        SheetFormulas.Add(_book!, sheet, r, run.Column, Formula(formula, r, run.Column), run.Cell?.Style ?? CellStyle.Default);
                }
            }
            r += count;
        }

        // Widths, heights and hidden flags only matter where the sheet has something; the repeats reach the
        // last row and column of the sheet.
        var used = sheet.UsedRange();
        var right = Math.Max(used?.Right ?? -1, sheet.Merges.Count > 0 ? sheet.Merges.Max(m => m.Right) : -1);
        var bottom = Math.Max(used?.Bottom ?? -1, sheet.Merges.Count > 0 ? sheet.Merges.Max(m => m.Bottom) : -1);
        // Pictures and shapes reach into the cells they cover: at most as far as their size goes over the narrowest
        // column and the lowest row the sheet sets (rows Calc doesn't size are about 12.8 pt).
        var narrowest = columns.Where(span => span.Size is > 0 && !span.Hidden).Select(span => span.Size!.Value * PointsPerCharacter).DefaultIfEmpty(48).Min();
        var lowest = rows.Where(span => span.Size is > 0 && !span.Hidden).Select(span => span.Size!.Value)
            .Concat(autoHeights.Select(span => span.Height)).Where(height => height > 0).DefaultIfEmpty(12.8).Min();
        foreach (var drawing in drawings.Drawings)
        {
            var (farRow, farColumn) = drawing.To is { } to
                ? (to.Row, to.Column)
                : (drawing.Row + (int)Math.Min(MaxDrawingReach, Math.Ceiling((drawing.OffsetY + drawing.Height) / Math.Max(lowest, 0.75))),
                    drawing.Column + (int)Math.Min(MaxDrawingReach, Math.Ceiling((drawing.OffsetX + drawing.Width) / Math.Max(narrowest, 0.75))));
            right = Math.Max(right, Math.Min(farColumn, MaxColumns - 1));
            bottom = Math.Max(bottom, Math.Min(farRow, MaxRows - 1));
        }
        Outline(columnGroups, sheet.ColumnOutline, sheet.HiddenColumns, ref right);
        Outline(rowGroups, sheet.RowOutline, sheet.HiddenRows, ref bottom);
        foreach (var span in columns)
        {
            for (var i = span.Start; i < span.Start + span.Count && i <= right; i++)
            {
                if (span.Size is { } width)
                    sheet.ColumnWidths[i] = Math.Round(width, 4);
                if (span.Hidden)
                    sheet.HiddenColumns.Add(i);
            }
            if (span.Size is { } rest && span.Start <= right + 1 && right + 1 < span.Start + span.Count)
                sheet.DefaultColumnWidth = Math.Round(rest, 4);
        }
        foreach (var span in rows)
        {
            for (var i = span.Start; i < span.Start + span.Count && i <= bottom; i++)
            {
                if (span.Size is { } height)
                    sheet.RowHeights[i] = Math.Round(height, 2);
                if (span.Hidden)
                    sheet.HiddenRows.Add(i);
            }
        }
        foreach (var (start, count, height) in autoHeights)
        {
            for (var i = start; i < start + count && i <= bottom; i++)
                sheet.AutoRowHeights[i] = Math.Round(height, 2);
        }
        sheet.Drawings.AddRange(drawings.Drawings);
        _conditional.Finish(table, sheet);
        _data?.Finish(table, sheet);
        if (sheet.Protection is not null && (_lostLocks || _hidesContent))
            _book!.LeaveOut(SheetProtection.RulesPart);
        sheet.FrozenRows = _frozenRows.TryGetValue(name, out var frozen) ? frozen : _whole ? 0 : headerRows;
        sheet.View = _views.TryGetValue(name, out var view) ? view : _usualView;
        if (_whole && _activeTable == name)
            _book!.ActiveSheet = sheet;
        if (firstHeaderRow is { } firstRow && lastHeaderRow is { } lastRow)
            sheet.TitleRows = (firstRow, lastRow);
        if (firstHeaderColumn is { } firstColumn && lastHeaderColumn is { } lastColumn)
            sheet.TitleColumns = (firstColumn, lastColumn);
        return sheet;
    }

    // ───────────────────────── Charts ─────────────────────────

    /// <summary>The frames and shapes of the cells of row <paramref name="row"/> (a repeated row's first copy).</summary>
    private void Drawings(XElement element, int row, Worksheet sheet, OdsDrawing drawings)
    {
        var column = 0;
        foreach (var cell in element.Elements())
        {
            if (cell.Name != Table + "table-cell" && cell.Name != Table + "covered-table-cell")
                continue;
            foreach (var drawing in cell.Elements())
                Drawing(drawing, row, column, sheet, drawings);
            column += Math.Min(Repeat(cell, "number-columns-repeated"), MaxColumns);
            if (column >= MaxColumns)
                break;
        }
    }

    /// <summary>
    /// A frame or shape of a cell or the sheet: a frame that may hold a chart is read when all sheets are, at its place
    /// among the drawings read so far.
    /// </summary>
    private void Drawing(XElement element, int row, int column, Worksheet sheet, OdsDrawing drawings)
    {
        if (OdsDrawing.IsObjectFrame(element))
            _chartFrames.Add((element, row, column, sheet, drawings.Drawings.Count));
        else if (element.Name.Namespace == Draw)
            drawings.Read(element, row, column);
    }

    /// <summary>The notes of the cells of row <paramref name="row"/> (a repeated row's first copy), with the box of a shown one.</summary>
    private void Notes(XElement element, int row, Worksheet sheet, OdsDrawing drawings)
    {
        var column = 0;
        foreach (var cell in element.Elements())
        {
            if (cell.Name != Table + "table-cell" && cell.Name != Table + "covered-table-cell")
                continue;
            if (cell.Element(Office + "annotation") is { } note && sheet.Comments.Count < SheetComments.MaxComments)
            {
                var text = string.Join('\n', note.Elements(Text + "p").Select(p =>
                {
                    var sb = new StringBuilder();
                    _counted = 0;
                    Inline(p, sb, new CellRun(""));
                    Characters(sb.Length - _counted);
                    return sb.ToString();
                }));
                var shown = (string?)note.Attribute(Office + "display") == "true";
                var author = note.Elements().FirstOrDefault(e => e.Name.LocalName == "creator")?.Value;
                if (text.Length > 0)
                {
                    SheetComments.Add(sheet, row, column, text, null, new(), author is { Length: > 0 } ? author : null);
                    if (shown && sheet.Comments[^1] is { Row: var r, Column: var c } added && r == row && c == column)
                        sheet.Comments[^1] = added with { Shown = true, Box = drawings.Note(note) };
                }
            }
            column += Math.Min(Repeat(cell, "number-columns-repeated"), MaxColumns);
            if (column >= MaxColumns)
                break;
        }
    }

    /// <summary>
    /// A frame holding a chart object OdfChartReader draws, as a chart on the sheet at <paramref name="position"/> among
    /// its drawings; other frames are left out. True when the chart was placed.
    /// </summary>
    private bool PlaceChart(XElement frame, int row, int column, Worksheet sheet, int position)
    {
        if (sheet.Drawings.Count(d => d is SheetChart) >= MaxCharts || frame.Element(Draw + "object") is not { } embedded
            || ChartObject(embedded) is not { } chart)
            return false;
        var width = Points((string?)frame.Attribute(Svg + "width")) ?? 0;
        var height = Points((string?)frame.Attribute(Svg + "height")) ?? 0;
        if (!(width > 0 && height > 0 && width < 100_000 && height < 100_000))
            return false;
        _charts.Charge(chart);
        var x = Math.Clamp(Points((string?)frame.Attribute(Svg + "x")) ?? 0, 0, 100_000);
        var y = Math.Clamp(Points((string?)frame.Attribute(Svg + "y")) ?? 0, 0, 100_000);
        // A frame that moves and sizes with its cells names the cell its far corner is in.
        (int, int, double, double)? to = null;
        if (PrintRanges((string?)frame.Attribute(Table + "end-cell-address")) is [var end] && end.Top >= row && end.Left >= column)
        {
            to = (end.Top, end.Left, Math.Clamp(Points((string?)frame.Attribute(Table + "end-x")) ?? 0, 0, 100_000),
                Math.Clamp(Points((string?)frame.Attribute(Table + "end-y")) ?? 0, 0, 100_000));
        }
        sheet.Drawings.Insert(position, new SheetChart(chart, row, column, x, y, width, height)
        {
            To = to,
            Name = _whole ? (string?)frame.Attribute(Draw + "name") : null,
            Description = _whole ? frame.Element(Svg + "desc")?.Value ?? frame.Element(Svg + "title")?.Value : null,
            Order = _whole ? OdsDrawing.Order(frame) ?? 0 : 0,
        });
        return true;
    }

    /// <summary>The cells of the sheet named <paramref name="name"/> as a chart's ranges see them, or null for a sheet not read.</summary>
    private Func<int, int, (string Text, double? Value)?>? SheetCells(string name)
    {
        if (_book?.Sheets.FirstOrDefault(s => s.Name == name) is not { } sheet)
            return null;
        return (row, column) => sheet.Get(row, column) is { } cell ? (cell.Text, cell.IsError ? null : cell.Value) : null;
    }

    /// <summary>The chart of an embedded object (inline, or its folder's content.xml with styles.xml); null when it isn't one OdfChartReader draws.</summary>
    private Charts.Chart? ChartObject(XElement embedded)
    {
        if (embedded.Element(Office + "document") is { } inline)
            return Charts.OdfChartReader.Read(inline, null, SheetCells).Chart;
        var href = ((string?)embedded.Attribute(XLink + "href"))?.Trim();
        if (_zip is null || href is null)
            return null;
        if (href.StartsWith("./", StringComparison.Ordinal))
            href = href[2..];
        href = href.TrimEnd('/');
        if (href.Length == 0 || href.Contains("..", StringComparison.Ordinal) || href.Contains(':', StringComparison.Ordinal) || href.StartsWith('/'))
            return null;
        try
        {
            var content = Load(_zip, href + "/content.xml")?.Root;
            return Charts.OdfChartReader.IsChart(content) ? Charts.OdfChartReader.Read(content, Load(_zip, href + "/styles.xml")?.Root, SheetCells).Chart : null;
        }
        catch (InvalidDataException)
        {
            return null; // an object that isn't well-formed XML: left out, as other objects are
        }
    }

    /// <summary>Whether an embedded object that wasn't read is a chart.</summary>
    private bool IsChart(XElement embedded)
    {
        if (embedded.Element(Office + "document") is { } inline)
            return Charts.OdfChartReader.IsChart(inline);
        var href = (string?)embedded.Attribute(XLink + "href") ?? "";
        href = (href.StartsWith("./", StringComparison.Ordinal) ? href[2..] : href).TrimEnd('/');
        try
        {
            return _zip is not null && Charts.OdfChartReader.IsChart(Load(_zip, href + "/content.xml")?.Root);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Puts a table's groups onto its sheet, whose sizes then matter up to the last of them.</summary>
    private void Outline(Groups? groups, SheetOutline outline, HashSet<int> hidden, ref int last)
    {
        if (groups is null)
            return;
        var kept = new List<SheetGroup>();
        foreach (var group in groups.All())
        {
            if (_outlined > SheetOutline.MaxEntries - (group.Last - group.First + 1))
            {
                _book!.LeaveOut(SheetView.Part);
                break;
            }
            _outlined += group.Last - group.First + 1;
            kept.Add(group);
            last = Math.Max(last, group.Last);
        }
        if (groups.TooDeep || !outline.Take(kept, hidden))
            _book!.LeaveOut(SheetView.Part);
    }

    /// <summary>The groups of a table's rows or columns, filled as these are read.</summary>
    private sealed class Groups(XElement table, string name)
    {
        private readonly Dictionary<XElement, int> _places = [];
        private readonly List<(int First, int Last, int Level, bool Collapsed)> _groups = [];

        /// <summary>The groups around what was added last, from the inner one: neighbours mostly have the same.</summary>
        private (XElement? Parent, List<int> Places) _around = (null, []);

        /// <summary>There are groups inside more others than a spreadsheet shows.</summary>
        public bool TooDeep { get; private set; }

        public void Add(XElement element, int start, int count)
        {
            if (element.Parent != _around.Parent)
            {
                var groups = element.Ancestors().TakeWhile(e => e != table).Where(e => e.Name == Table + name).Reverse().ToList();
                TooDeep |= groups.Count > SheetOutline.MaxLevel;
                _around = (element.Parent, []);
                foreach (var (group, i) in groups.Take(SheetOutline.MaxLevel).Select((g, i) => (g, i)))
                {
                    if (!_places.TryGetValue(group, out var place))
                    {
                        _places[group] = place = _groups.Count;
                        _groups.Add((start, start, i + 1, (string?)group.Attribute(Table + "display") == "false"));
                    }
                    _around.Places.Add(place);
                }
            }
            foreach (var place in _around.Places)
                _groups[place] = _groups[place] with { Last = start + count - 1 };
        }

        public IEnumerable<SheetGroup> All() => _groups.Select(g => new SheetGroup(g.First, g.Last, g.Level, g.Collapsed));
    }

    /// <summary>Rows (or columns) of a table in order, also inside groups; the flag marks header rows.</summary>
    private static IEnumerable<(XElement Element, bool Header)> Children(XElement parent, string item, string header, params string[] groups)
    {
        foreach (var element in parent.Elements())
        {
            if (element.Name == Table + item)
                yield return (element, false);
            else if (element.Name == Table + header)
            {
                foreach (var (child, _) in Children(element, item, header, groups))
                    yield return (child, true);
            }
            else if (groups.Any(g => element.Name == Table + g))
            {
                foreach (var child in Children(element, item, header, groups))
                    yield return child;
            }
        }
    }

    private static int Repeat(XElement element, string attribute) =>
        int.TryParse((string?)element.Attribute(Table + attribute), out var count) && count > 0 ? count : 1;

    private static bool IsCollapsed(XElement element) => (string?)element.Attribute(Table + "visibility") is "collapse" or "filter";

    /// <summary>The cells of one row element as runs of repeated cells; covered cells (inside a merge) stay empty.</summary>
    private List<RowCells> Cells(XElement row, List<Span> columns, int rowIndex, int rows, Worksheet sheet)
    {
        var runs = new List<RowCells>();
        var rowDefault = (string?)row.Attribute(Table + "default-cell-style-name");
        var c = 0;
        foreach (var element in row.Elements())
        {
            var covered = element.Name == Table + "covered-table-cell";
            if (!covered && element.Name != Table + "table-cell")
                continue;
            if (c >= MaxColumns)
                break;
            var count = Math.Min(Repeat(element, "number-columns-repeated"), MaxColumns - c);
            if (!covered)
            {
                var styleName = (string?)element.Attribute(Table + "style-name") ?? rowDefault ?? ColumnAt(columns, c)?.DefaultStyle;
                _conditional.Cells(styleName, rowIndex, rows, c, count);
                SheetCell? cell = Cell(element, styleName);
                if (cell is { Text.Length: 0, Value: null } && (string?)element.Attribute(Office + "value-type") == "string")
                    _conditional.EmptyTexts(rowIndex, rows, c, count);
                // Empty cells with a style of their own matter if they aren't locked as the rest of their row or column is.
                var locks = _whole && !cell.HasContent && element.Attribute(Table + "style-name") is not null && (sheet.UnlockedRows.TryGetValue(rowIndex, out var rowUnlocked) ? cell.Style.Unlocked != rowUnlocked
                    : cell.Style.Unlocked ? _unlocked is null || _unlocked[c + count] - _unlocked[c] < count : _unlocked is not null && _unlocked[c + count] > _unlocked[c]);
                if (!cell.HasContent && !locks || cell.Text.Length == 0 && count > MaxStyledRepeat)
                {
                    _lostLocks |= locks;
                    cell = null;
                }
                // Spans past the sheet's edge end there.
                var columnSpan = Math.Min(Repeat(element, "number-columns-spanned"), MaxColumns);
                var rowSpan = Math.Min(Repeat(element, "number-rows-spanned"), MaxRows);
                var link = _whole ? LinkOf(element) : null;
                var formula = _whole ? element.Attribute(Table + "formula") : null;
                _data?.Cells((string?)element.Attribute(Table + "content-validation-name"), rowIndex, rows, c, count);
                if (link is not null && formula is not null && !element.Descendants(Text + "a").Any())
                    formula = null; // the formula is the link
                if (cell is not null || columnSpan > 1 || rowSpan > 1 || formula is not null)
                    runs.Add(new RowCells(c, count, cell, columnSpan, rowSpan) { Link = cell is null ? null : link, Formula = formula });
            }
            c += count;
        }
        return runs;
    }

    /// <summary>Where the cell links to: its first text:a, or the address written in its HYPERLINK formula.</summary>
    private static (string Target, string? Title)? LinkOf(XElement cell)
    {
        // Most cells hold one plain paragraph: nothing to look through.
        XElement? link = null;
        for (var node = cell.FirstNode; node is not null && link is null; node = node.NextNode)
        {
            if (node is XElement { HasElements: true } paragraph && paragraph.Name == Text + "p")
                link = paragraph.Descendants(Text + "a").FirstOrDefault();
        }
        if ((string?)link?.Attribute(XLink + "href") is { Length: > 0 } target)
            return (target, (string?)link.Attribute(Office + "title"));
        return (string?)cell.Attribute(Table + "formula") is { } formula && formula.Contains("HYPERLINK", StringComparison.OrdinalIgnoreCase)
            && SheetLinks.OfFormula(OdsFormula.ToA1(formula)?.TrimStart('=')) is { Length: > 0 } written ? (written, null) : null;
    }

    /// <summary>A cell's formula in Excel's notation, or null for one that can't be said in it or is in another language than OpenFormula.</summary>
    private static SheetFormula? Formula(XAttribute formula, int row, int column)
    {
        if (!formula.Value.StartsWith("of:=", StringComparison.Ordinal) && !formula.Value.StartsWith("oooc:=", StringComparison.Ordinal) || OdsFormula.ToA1(formula.Value) is not { Length: > 1 } text)
            return null;
        // An array formula says how many cells it fills.
        var array = formula.Parent!.Attribute(Table + "number-matrix-rows-spanned") is not null || formula.Parent.Attribute(Table + "number-matrix-columns-spanned") is not null
            ? new CellRange(row, column, row + Math.Min(Repeat(formula.Parent, "number-matrix-rows-spanned"), MaxRows) - 1, column + Math.Min(Repeat(formula.Parent, "number-matrix-columns-spanned"), MaxColumns) - 1)
            : (CellRange?)null;
        return new SheetFormula(text[1..], row, column) { Array = array };
    }

    /// <summary>What the workbook's calculation settings mean for its formulas; the ones left out are OpenDocument's, not Excel's.</summary>
    private static void Calculation(XElement? settings, Workbook book)
    {
        string? Setting(string name) => (string?)settings?.Attribute(Table + name);
        book.OpenFormula = true;
        book.KeepsFormulas = Setting("precision-as-shown") != "true" && (string?)settings?.Element(Table + "iteration")?.Attribute(Table + "status") != "enable"
            && ((string?)settings?.Element(Table + "null-date")?.Attribute(Table + "date-value") ?? "1899-12-30") == "1899-12-30";
        book.ExcelTextRules = Setting("case-sensitive") == "false" && Setting("search-criteria-must-apply-to-whole-cell") != "false"
            && Setting("use-wildcards") == "true" && Setting("use-regular-expressions") == "false";
    }

    /// <summary>Puts a link on cells of the sheet; its target as OpenDocument has it ("#Sheet1.A1", "../other.ods") becomes Excel's.</summary>
    private void Link(Worksheet sheet, CellRange range, string target, string? title)
    {
        target = target.Trim();
        if (target.StartsWith('#'))
        {
            // "Sheet1.A1", "'My sheet'.A1:.B2", a sheet or a name of cells.
            var place = Unescaped(target[1..]).TrimStart('$');
            if (place.LastIndexOf(':') is > 0 and var colon && CellRange.Parse(place[(colon + 1)..]) is not null)
                place = place[..(colon + 1)] + "." + place[(colon + 1)..]; // "Sheet1.A1:B2", as links have it
            var excel = _sheetNames.Contains(place) ? SheetLinks.Quote(place) + "!A1" : OdsFormula.Reference(place) ?? place;
            SheetLinks.Add(_book!, sheet, range, null, excel, title);
            return;
        }
        // Relative paths start inside the package; the files next to it are one up, and nothing else is a link's target.
        if (SheetLinks.IsRelative(target))
            target = target.StartsWith("../", StringComparison.Ordinal) ? target[3..] : "?:";
        SheetLinks.Add(_book!, sheet, range, target, null, title);
    }

    private static string Unescaped(string text) => text.Contains('%', StringComparison.Ordinal) ? Uri.UnescapeDataString(text) : text;

    /// <summary>The column span holding column <paramref name="column"/> (the spans ascend side by side), or null.</summary>
    private static Span? ColumnAt(List<Span> columns, int column)
    {
        int low = 0, high = columns.Count;
        while (low < high)
        {
            var mid = (low + high) >>> 1;
            if (columns[mid].Start + columns[mid].Count <= column)
                low = mid + 1;
            else
                high = mid;
        }
        return low < columns.Count && columns[low].Start <= column ? columns[low] : null;
    }

    /// <summary>Counts characters of cell text against the budget.</summary>
    private void Characters(long count)
    {
        _characters += Math.Max(0, count);
        if (_characters > MaxCharacters)
            throw DocumentLimits.TooLarge($"The spreadsheet's cells hold more than {DocumentLimits.Count(MaxCharacters)} characters.");
    }

    private SheetCell Cell(XElement element, string? styleName)
    {
        var (style, dataStyle) = CellStyleOf(styleName);
        var type = (string?)element.Attribute(Office + "value-type");
        double? value = null;
        switch (type)
        {
            case "float" or "percentage" or "currency":
                if (double.TryParse((string?)element.Attribute(Office + "value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    value = number;
                break;
            case "date":
                if (DateTimeOffset.TryParse((string?)element.Attribute(Office + "date-value"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                    value = NumberFormatter.ToSerial(date.DateTime);
                break;
            case "time":
                try
                {
                    value = XmlConvert.ToTimeSpan((string?)element.Attribute(Office + "time-value") ?? "").TotalDays;
                }
                catch (FormatException) { }
                break;
            case "boolean":
                value = (string?)element.Attribute(Office + "boolean-value") is "true" or "1" ? 1 : 0;
                break;
        }

        _runs = _whole && value is null ? [] : null;
        var text = Paragraphs(element);
        var runs = Runs(text);
        if (type == "boolean")
            return new SheetCell(text ?? (value == 1 ? "TRUE" : "FALSE"), style) { Value = value, IsBoolean = true };
        if (value is not { } v)
        {
            return new SheetCell(text ?? (string?)element.Attribute(Office + "string-value") ?? "", style)
            {
                // Calc writes a formula's error as text and says so on the side.
                IsError = (string?)element.Attribute(OdsConditionalFormats.CalcExt + "value-type") == "error" && text?.StartsWith('#') == true,
                Runs = runs,
            };
        }

        var format = FormatOf(dataStyle) ?? type switch
        {
            "date" => DefaultDate(v != Math.Floor(v)),
            "time" => "hh:mm:ss",
            "percentage" => "0%",
            _ => null,
        };
        format = NumberFormatter.IsGeneral(format) ? null : format;
        // text:p is what Calc showed when it saved; files written by other programs may leave it out.
        return new SheetCell(text ?? _formatter.Format(v, format), style, IsNumber: true) { Value = v, NumberFormat = format };
    }

    /// <summary>
    /// The format Calc gives a date without a data style of its own: the standard short date (or, with a time, the
    /// standard date and time) of the document's language (its default cell style's fo:language and fo:country), or of
    /// the user's when the document names none, as Calc takes its own locale setting then. The codes are those of
    /// LibreOffice's locale data (formatindex 18 and 46) for the languages listed; others keep ISO 8601.
    /// </summary>
    private string DefaultDate(bool time)
    {
        _language ??= Language();
        return (_language, time) switch
        {
            ("en-US", false) => "m/d/yy",
            ("en-US", true) => "mm/dd/yy hh:mm AM/PM",
            ("en-GB", false) => "dd/mm/yy",
            ("en-GB", true) => "dd/mm/yy hh:mm",
            ("de-DE", false) => "dd.mm.yy",
            ("de-DE", true) => "dd.mm.yy hh:mm",
            ("fr-FR", false) => "dd/mm/yyyy",
            ("fr-FR", true) => "dd/mm/yy hh:mm",
            (_, false) => "yyyy-mm-dd",
            _ => "yyyy-mm-dd hh:mm:ss",
        };
    }

    /// <summary>"en-US" from the default cell style's fo:language "en" and fo:country "US"; the user's language otherwise.</summary>
    private string Language()
    {
        var font = _defaultCellStyle?.Element(Style + "text-properties");
        var language = (string?)font?.Attribute(Fo + "language");
        var country = (string?)font?.Attribute(Fo + "country");
        if (language is null or "none" || language.Length is < 2 or > 8)
            return CultureInfo.CurrentCulture.Name;
        // A language alone stands for its main country, as LibreOffice's locale data does.
        return country is { Length: 2 } && country != "none"
            ? $"{language.ToLowerInvariant()}-{country.ToUpperInvariant()}"
            : language.ToLowerInvariant() switch { "en" => "en-US", "de" => "de-DE", "fr" => "fr-FR", var other => other };
    }

    /// <summary>The text of a cell: its paragraphs joined by line breaks; null when it has none.</summary>
    /// <summary>Where the text being read changes its look (text:span with a style), or null when that isn't asked for.</summary>
    private List<(int Start, CellRun Font)>? _runs;

    private readonly Dictionary<string, CellRun?> _textStyles = new(StringComparer.Ordinal);

    /// <summary>The look of a text style and its parents, or null when it has none.</summary>
    private CellRun? TextStyle(string name)
    {
        if (_textStyles.TryGetValue(name, out var known))
            return known;
        var chain = new List<XElement>();
        for (var style = Find("text", name); style is not null && chain.Count < 20; style = Find("text", (string?)style.Attribute(Style + "parent-style-name")))
            chain.Insert(0, style);
        var props = new StyleProperties();
        foreach (var style in chain)
            props.Apply(style);
        return _textStyles[name] = chain.Count == 0 ? null : props.ToRun();
    }

    /// <summary>The pieces of the text just read, or null when it has one look.</summary>
    private List<CellRun>? Runs(string? text)
    {
        var changes = _runs;
        _runs = null;
        if (changes is not { Count: > 0 } || text is null)
            return null;
        var runs = new List<CellRun>();
        var (at, look) = (0, new CellRun(""));
        foreach (var (start, font) in changes.Append((text.Length, look)))
        {
            if (start > at)
                runs.Add(look with { Text = text[at..start] });
            (at, look) = (start, font);
        }
        return runs.Count == 0 || runs.TrueForAll(run => run == new CellRun(run.Text)) ? null : runs;
    }

    private string? Paragraphs(XElement cell)
    {
        var paragraphs = cell.Elements().Where(e => e.Name == Text + "p" || e.Name == Text + "h").ToList();
        if (paragraphs.Count == 0)
            return null;
        _counted = 0;
        var sb = new StringBuilder();
        for (var i = 0; i < paragraphs.Count; i++)
        {
            if (i > 0)
            {
                // The end of a line looks like what is before it.
                sb.Append('\n');
                if (_runs is { Count: > 0 } && _runs[^1].Start == sb.Length - 1)
                    _runs[^1] = _runs[^1] with { Start = sb.Length };
            }
            Inline(paragraphs[i], sb, new CellRun(""));
        }
        Characters(sb.Length - _counted);
        return sb.ToString();
    }

    /// <param name="font">The look of the text around, for <see cref="_runs"/>.</param>
    private void Inline(XElement element, StringBuilder sb, CellRun font)
    {
        foreach (var node in element.Nodes())
        {
            if (sb.Length - _counted > 65_536)
            {
                Characters(sb.Length - _counted);
                _counted = sb.Length;
            }
            if (node is XText text)
            {
                // ODF collapses white space in text; extra spaces are text:s elements.
                foreach (var ch in text.Value)
                {
                    var c = ch is '\t' or '\r' or '\n' ? ' ' : ch;
                    if (c != ' ' || sb.Length == 0 || sb[^1] != ' ')
                        sb.Append(c);
                }
            }
            else if (node is XElement child)
            {
                if (child.Name == Text + "s")
                    sb.Append(' ', Math.Min(Repeat(child, Text + "c"), MaxSpaces));
                else if (child.Name == Text + "tab")
                    sb.Append('\t');
                else if (child.Name == Text + "line-break")
                    sb.Append('\n');
                else if (_runs is not null && child.Name == Text + "span" && (string?)child.Attribute(Text + "style-name") is { } name && TextStyle(name) is { } own)
                {
                    own = new CellRun("")
                    {
                        Bold = own.Bold ?? font.Bold,
                        Italic = own.Italic ?? font.Italic,
                        Underline = own.Underline ?? font.Underline,
                        Strike = own.Strike ?? font.Strike,
                        FontSize = own.FontSize ?? font.FontSize,
                        FontName = own.FontName ?? font.FontName,
                        Color = own.Color ?? font.Color,
                        Script = own.Script ?? font.Script,
                    };
                    _runs.Add((sb.Length, own));
                    Inline(child, sb, own);
                    _runs.Add((sb.Length, font));
                }
                else if (child.Name != Office + "annotation" && child.Name != Text + "note")
                    Inline(child, sb, font);
            }
        }
    }

    private static int Repeat(XElement element, XName attribute) =>
        int.TryParse((string?)element.Attribute(attribute), out var count) && count > 0 ? count : 1;
}
