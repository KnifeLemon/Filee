// XLSB (Excel binary workbook) → Workbook, read directly from Microsoft's published format ([MS-XLSB]): the same ZIP
// package and relationships as XLSX, with the workbook, shared strings, styles and worksheets stored as BIFF12
// records (a 1–2 byte type and a 1–4 byte size, 7 bits per byte) instead of XML. It fills the same sheet model as the
// XLSX reader, so every sheet output (XLSX, ODS, CSV, PDF, HWPX, HTML, ...) works from it.
//
// Read: sheets (hidden ones skipped), the 1904 date system, print areas and print titles (defined names), shared
// strings with rich text runs, number formats, fonts, fills (solid, patterns, gradients), borders, cell formats with
// their alignment, cell values (numbers, RK numbers, text, booleans, errors; formulas as the value Excel last
// calculated), column widths and hidden columns, row heights and hidden rows, merged
// cells, frozen rows, right-to-left sheets, manual page breaks, the page setup, margins, print options, headers and
// footers (with their pictures), each sheet's drawing (pictures, shapes and charts; drawings are DrawingML XML in XLSB
// too) and chart sheets (their page setup and the chart of their drawing, with what is placed over it).
// Conditional formats and sparklines are read as the XLSX reader reads them (XlsbReader.ConditionalFormats.cs,
// with their differential formats from styles.bin's BrtDXF and BrtDXF14). Tables are read as the XLSX
// reader reads them (BrtBeginListParts / BrtListPart → the table part's BrtBeginList with its formats and the cell
// styles it names, BrtBeginListCol and BrtTableStyleClient; the workbook's own styles from BrtBeginTableStyle /
// BrtTableStyleElement, cell styles by name from BrtStyle), PivotTables from their parts (ReadPivot), and the notes on
// cells (the comments part's BrtCommentAuthor, BrtBeginComment and BrtCommentText; shown or not from the
// BrtLegacyDrawing VML; threaded comments from the same XML parts as in XLSX) with BrtPageSetup's fNotes / fEndNotes. For another
// spreadsheet also filters, data validations, formulas and defined names (XlsbReader.Data.cs).
//
// The input is untrusted: the package is read within DocumentLimits (part and total sizes counted while unpacking,
// inflate ratio), records count against MaxXmlElements like XML elements do, a record the reader takes apart may hold
// at most MaxRecordBytes, every field is read within its record, and rows, columns and expanded column ranges are
// bounded as in the XLSX reader.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Filee.Engines.Documents;
using Filee.Engines.Office.Ooxml;

namespace Filee.Engines.Office.Sheets;

internal sealed partial class XlsbReader
{
    public const string Format = "xlsb";

    /// <summary>Bytes of one record the reader takes apart (the largest real ones, strings and names, stay below 200 KB).</summary>
    internal const int MaxRecordBytes = 1024 * 1024;

    /// <summary>Column entries (BrtColInfo ranges expanded) one workbook may set, as in the XLSX reader.</summary>
    private const int MaxColumnEntries = 4_000_000;

    /// <summary>Days between the 1900 and 1904 date systems.</summary>
    private const double Date1904Offset = 1462;

    // Record types ([MS-XLSB] 2.3).
    private const int RowHdr = 0;
    private const int CellBlank = 1;
    private const int CellRk = 2;
    private const int CellError = 3;
    private const int CellBool = 4;
    private const int CellReal = 5;
    private const int CellSt = 6;
    private const int CellIsst = 7;
    private const int FmlaString = 8;
    private const int FmlaNum = 9;
    private const int FmlaBool = 10;
    private const int FmlaError = 11;
    private const int SstItem = 19;
    private const int Name = 39;
    private const int SupBookSrc = 355;
    private const int SupSelf = 357;
    private const int SupSame = 358;
    private const int ExternSheet = 362;
    private const int SupAddin = 667;
    private const int OleObject = 639;
    private const int ActiveX = 644;
    private const int Font = 43;
    private const int Fmt = 44;
    private const int Fill = 45;
    private const int Border = 46;
    private const int Xf = 47;
    private const int StyleRecord = 48;
    private const int ValueMeta = 50;
    private const int Mdb = 51;
    private const int BeginFmd = 52;
    private const int ColInfo = 60;
    private const int CellRString = 62;
    private const int BeginWsView = 137;
    private const int EndWsView = 138;
    private const int WsProp = 147;
    private const int Pane = 151;
    private const int Sel = 152;
    private const int BookView = 158;
    private const int WbProp = 153;
    private const int BundleSh = 156;
    private const int MergeCell = 176;
    private const int BeginDXFs = 505;
    private const int EndDXFs = 506;
    private const int DXF = 507;
    private const int Mdtinfo = 335;
    private const int BeginEsmdb = 337;
    private const int BeginEsfmd = 339;
    private const int BeginRichValueBlock = 5002;
    private const int BeginList = 343;
    private const int BeginListCol = 347;
    private const int TableStyleRecord = 512;
    private const int BeginTableStyle = 510;
    private const int EndTableStyle = 511;
    private const int TableStyleClient = 513;
    private const int BeginSXLI = 297;
    private const int BeginSXLIRws = 299;
    private const int EndSXLIRws = 300;
    private const int BeginSXLICols = 301;
    private const int EndSXLICols = 302;
    private const int BeginISXVDRws = 309;
    private const int BeginISXVDCols = 311;
    private const int BeginSXLocation = 314;
    private const int BeginSXPIs = 291;
    private const int LegacyDrawing = 551;
    private const int CommentAuthor = 632;
    private const int BeginComment = 635;
    private const int CommentText = 637;
    private const int BeginListParts = 660;
    private const int ListPart = 661;
    private const int EndListParts = 662;
    private const int BeginRwBrk = 392;
    private const int EndRwBrk = 393;
    private const int BeginColBrk = 394;
    private const int EndColBrk = 395;
    private const int Brk = 396;
    private const int HLink = 494;
    private const int CalcProp = 157;
    private const int ShrFmla = 427;
    private const int Margins = 476;
    private const int PrintOptions = 477;
    private const int PageSetup = 478;
    private const int BeginHeaderFooter = 479;
    private const int WsFmtInfo = 485;
    private const int Drawing = 550;
    private const int LegacyDrawingHF = 552;
    private const int BeginCellXfs = 617;
    private const int EndCellXfs = 618;
    private const int BeginCellStyleXfs = 626;
    private const int CsPageSetup = 652;
    private const int BeginUserCsView = 655;
    private const int EndUserCsView = 656;
    private const int EndCellStyleXfs = 627;

    /// <summary>Fill patterns by BrtFill fls (1 = solid, 0x28 = gradient), as SpreadsheetML names them.</summary>
    private static readonly string?[] Patterns =
    [
        null, "solid", "mediumGray", "darkGray", "lightGray", "darkHorizontal", "darkVertical", "darkDown", "darkUp", "darkGrid",
        "darkTrellis", "lightHorizontal", "lightVertical", "lightDown", "lightUp", "lightGrid", "lightTrellis", "gray125", "gray0625",
    ];

    /// <summary>Border styles by Blxf dg.</summary>
    private static readonly string[] BorderStyles =
    [
        "none", "thin", "medium", "dashed", "dotted", "thick", "double", "hair", "mediumDashed", "dashDot", "mediumDashDot",
        "dashDotDot", "mediumDashDotDot", "slantDashDot",
    ];

    private readonly OpcPackage _package;
    private readonly DocumentLimits _limits;
    private CellPictures? _cellPictures;
    private readonly List<(string Text, IReadOnlyList<CellRun>? Runs)> _sharedStrings = [];
    private readonly List<(CellStyle Style, string Format)> _cellFormats = [];
    private readonly List<FontInfo> _fonts = [];
    private readonly List<DifferentialStyle> _dxfs = [];

    /// <summary>The borders between cells (vertical, horizontal) of each BrtDXF, which table styles use.</summary>
    private readonly List<(CellBorder? Vertical, CellBorder? Horizontal)> _dxfInner = [];

    /// <summary>The authors of threaded comments by person id, read when a sheet first has threaded comments.</summary>
    private Dictionary<string, string>? _persons;

    /// <summary>The workbook's own table styles by name (BrtBeginTableStyle).</summary>
    private readonly Dictionary<string, TableStyle> _tableStyles = new(StringComparer.Ordinal);

    /// <summary>The workbook's own PivotTable styles by name (BrtBeginTableStyle with fIsPivot).</summary>
    private readonly Dictionary<string, TableStyle> _pivotStyles = new(StringComparer.Ordinal);

    /// <summary>What each named cell style gives a table's area (BrtStyle → its cell style BrtXF), by name.</summary>
    private readonly Dictionary<string, TableStylePart> _cellStyles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The look of a cell that sets nothing (the Normal style's font).</summary>
    private CellStyle _normal = CellStyle.Default;

    /// <summary>What the tables may still cost in this workbook.</summary>
    private readonly TableBudget _tableBudget = new();

    private int _tables;
    private int _pivots;
    private OoxmlColors _colors = OoxmlColors.FromTheme(null);
    private XDocument? _theme;
    private readonly Charts.ChartBudget _charts = new();
    private NumberFormatter _formatter = new();
    private bool _date1904;
    private int _records;
    private int _columnEntries;

    /// <summary>The workbook goes to another spreadsheet: what only spreadsheets keep is read too.</summary>
    private readonly bool _whole;
    private readonly Workbook _book = new();

    private XlsbReader(OpcPackage package, DocumentLimits limits, bool whole = false)
    {
        _whole = whole;
        _package = package;
        _limits = limits;
    }

    /// <summary>Reads every visible sheet of <paramref name="path"/>.</summary>
    public static Workbook Read(string path) => Read(path, DocumentLimits.Default);

    /// <param name="whole">For another spreadsheet: also what only spreadsheets keep (hidden sheets, hyperlinks, formulas).</param>
    internal static Workbook Read(string path, DocumentLimits limits, bool whole = false)
    {
        // An encrypted workbook is a compound file holding the encrypted package; an Excel 97–2003 workbook may also
        // carry an .xlsb name.
        if (CompoundFile.HasSignature(path))
        {
            using (var cfb = CompoundFile.Open(path, limits))
            {
                if (cfb.Exists("EncryptedPackage") || cfb.Exists("EncryptionInfo"))
                    throw new InvalidDataException("The workbook is protected with a password (encrypted). Remove the password in Excel and convert it again.");
            }
            return XlsReader.Read(path, whole);
        }
        if (!IsZip(path))
            throw NotXlsb();
        using var package = new OpcPackage(path, limits);
        var workbookPath = package.MainPartPath ?? "xl/workbook.bin";
        // An XLSX saved with an .xlsb name: its workbook part is XML.
        if (workbookPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            return XlsxReader.Read(path, limits, whole);
        return new XlsbReader(package, limits, whole).ReadWorkbook(workbookPath);
    }

    /// <summary>A file that is neither a ZIP package nor holds a workbook part, in 2.x's words.</summary>
    private static InvalidDataException NotXlsb() => new("The file is not an Excel binary workbook (XLSB).");

    /// <summary>Whether the file starts as a ZIP package does ("PK").</summary>
    private static bool IsZip(string path)
    {
        Span<byte> head = stackalloc byte[2];
        using var file = File.OpenRead(path);
        return file.ReadAtLeast(head, 2, throwOnEndOfStream: false) == 2 && head[0] == (byte)'P' && head[1] == (byte)'K';
    }

    // ───────────────────────── Workbook ─────────────────────────

    /// <summary>A sheet of the workbook part: its visibility (0 visible, 1 hidden, 2 very hidden), relationship and name.</summary>
    internal readonly record struct SheetEntry(uint State, string? RelationshipId, string Name);

    private sealed class WorkbookPart
    {
        public List<SheetEntry> Sheets { get; } = [];
        public bool Date1904 { get; set; }

        /// <summary>Print titles and print areas by the sheet's position (hidden sheets count).</summary>
        public Dictionary<int, List<CellRange>> Titles { get; } = [];
        public Dictionary<int, List<CellRange>> Areas { get; } = [];

        /// <summary>The supporting links in order: whether each is this workbook itself.</summary>
        public List<bool> Links { get; } = [];

        /// <summary>The sheets formulas refer to by index (Xti): the link, its first and its last sheet.</summary>
        public List<(uint Link, int First, int Last)> References { get; } = [];

        /// <summary>Every defined name in order, with the sheet it belongs to (null for the workbook) and its formula.</summary>
        public List<(string Name, int? Sheet, byte[] Rgce, uint Flags)> Names { get; } = [];

        /// <summary>The place of the sheet the workbook opens with (BrtBookView itabCur).</summary>
        public uint? Active { get; set; }

        public BookProtection? Protection { get; set; }

        /// <summary>The salted check of its password, which comes before it, and whether that was damaged.</summary>
        public PasswordCheck? Password { get; set; }
        public bool BadPassword { get; set; }

        /// <summary>The file asks to be opened to read only, or for a password to write it.</summary>
        public bool Shared { get; set; }

        /// <summary>Users of the workbook have views of their own.</summary>
        public bool UserViews { get; set; }
    }

    /// <summary>The sheets the workbook part lists, in order (for SheetCapabilities, which reads no cells).</summary>
    internal static List<SheetEntry> ListSheets(OpcPackage package, string workbookPath, DocumentLimits limits) =>
        new XlsbReader(package, limits).ReadWorkbookPart(workbookPath).Sheets;

    private WorkbookPart ReadWorkbookPart(string workbookPath)
    {
        var result = new WorkbookPart();
        using var stream = _package.OpenPart(workbookPath)
            ?? throw NotXlsb();
        var records = new Records(stream, workbookPath, this);
        while (records.Next())
        {
            switch (records.Type)
            {
                case WbProp:
                    var properties = records.Fields();
                    result.Date1904 = (properties.U32() & 1) != 0;
                    break;
                case CalcProp:
                    var calculation = records.Fields();
                    calculation.Skip(24);
                    _book.KeepsFormulas = (calculation.U16() & 0x0C) == 0x08; // full precision, no iteration
                    break;
                case BundleSh:
                    // Sheet ids run from 1 to 0xFFFF: more sheets than that is no workbook Excel wrote.
                    if (result.Sheets.Count >= 0xFFFF)
                        throw DocumentLimits.TooLarge("The workbook lists more than 65,535 sheets.");
                    var sheet = records.Fields();
                    var state = sheet.U32();
                    sheet.U32(); // iTabID
                    var relationship = sheet.String(nullable: true);
                    result.Sheets.Add(new SheetEntry(state, relationship, sheet.String() ?? ""));
                    break;
                case BookView when result.Active is null:
                    var window = records.Fields();
                    window.Skip(24); // its place and size, the tabs' share, the first tab
                    result.Active = window.U32();
                    break;
                case Name:
                    DefinedName(records.Fields(), result);
                    break;
                case BookLocks:
                    var locks = records.Fields();
                    var verifier = locks.U16();
                    locks.Skip(2); // the one for the change history
                    if ((locks.U16() & 0x03) is > 0 and var locked)
                        result.Protection = new BookProtection((locked & 1) != 0, (locked & 2) != 0, result.Password ?? PasswordCheck.OfVerifier(verifier));
                    break;
                case BookLocksIso:
                    var strong = records.Fields();
                    var spins = strong.U32();
                    strong.Skip(4 + 2); // those of the change history's password; the flags follow again
                    result.Password = ReadPassword(ref strong, spins, out var damaged);
                    result.BadPassword = damaged;
                    break;
                case UserBookView:
                    result.UserViews = true;
                    break;
                case FileSharing or FileSharingIso:
                    result.Shared = true;
                    break;
                case SupBookSrc or SupSelf or SupSame or SupAddin:
                    result.Links.Add(records.Type == SupSelf);
                    break;
                case ExternSheet:
                    var links = records.Fields();
                    links.U32(); // cXti
                    while (links.Left >= 12)
                        result.References.Add((links.U32(), links.I32(), links.I32()));
                    break;
            }
        }
        return result;
    }

    /// <summary>A BrtName: print titles and print areas, which are built-in names scoped to a sheet, and the workbook's own names.</summary>
    private static void DefinedName(Fields name, WorkbookPart result)
    {
        var flags = name.U32();
        name.U8(); // chKey
        var sheet = name.U32();
        var text = name.String() ?? "";
        // Kept in order, all of them: formulas say which one by its number.
        var stored = name;
        var size = stored.Left >= 4 ? stored.U32() : 0;
        result.Names.Add((text, sheet <= int.MaxValue ? (int)sheet : null, size <= stored.Left ? stored.Bytes((int)size).ToArray() : [], flags));
        // A built-in name is "_xlnm.Print_Area", or "Print_Area" with fBuiltin set.
        if (sheet > int.MaxValue || (flags & 0x20) == 0 && !text.StartsWith("_xlnm.", StringComparison.OrdinalIgnoreCase))
            return;
        var target = (text.StartsWith("_xlnm.", StringComparison.OrdinalIgnoreCase) ? text[6..] : text) switch
        {
            var n when n.Equals("Print_Titles", StringComparison.OrdinalIgnoreCase) => result.Titles,
            var n when n.Equals("Print_Area", StringComparison.OrdinalIgnoreCase) => result.Areas,
            _ => null,
        };
        if (target is null)
            return;
        var length = name.U32();
        if (length > name.Left)
            return;
        target[(int)sheet] = Areas(name.Bytes((int)length));
    }

    /// <summary>
    /// The ranges of a defined name's parsed formula: 3-D references and areas, joined by unions (PtgUnion inside a
    /// PtgMemFunc); anything else ends the list.
    /// </summary>
    private static List<CellRange> Areas(ReadOnlySpan<byte> rgce)
    {
        var ranges = new List<CellRange>();
        var at = 0;
        while (at < rgce.Length)
        {
            var ptg = rgce[at++];
            switch (ptg)
            {
                case 0x3B or 0x5B or 0x7B when at + 14 <= rgce.Length: // PtgArea3d: ixti, RgceAreaRel
                    Add(BinaryPrimitives.ReadUInt32LittleEndian(rgce[(at + 2)..]), BinaryPrimitives.ReadUInt32LittleEndian(rgce[(at + 6)..]),
                        BinaryPrimitives.ReadUInt16LittleEndian(rgce[(at + 10)..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(rgce[(at + 12)..]) & 0x3FFF);
                    at += 14;
                    break;
                case 0x3A or 0x5A or 0x7A when at + 8 <= rgce.Length: // PtgRef3d: ixti, RgceLocRel
                    var row = BinaryPrimitives.ReadUInt32LittleEndian(rgce[(at + 2)..]);
                    var column = BinaryPrimitives.ReadUInt16LittleEndian(rgce[(at + 6)..]) & 0x3FFF;
                    Add(row, row, column, column);
                    at += 8;
                    break;
                case 0x29 or 0x49 or 0x69 when at + 2 <= rgce.Length: // PtgMemFunc: the expression follows
                    at += 2;
                    break;
                case 0x10: // PtgUnion
                    break;
                default:
                    return ranges;
            }
        }
        return ranges;

        void Add(uint top, uint bottom, int left, int right)
        {
            if (top <= bottom && bottom <= SheetPagination.MaxRow && left <= right && right <= SheetPagination.MaxColumn)
                ranges.Add(new CellRange((int)top, left, (int)bottom, right));
        }
    }

    /// <summary>
    /// Every worksheet of an Excel binary workbook, hidden ones too, with its position in the workbook part and its
    /// part (the print studio lists them; <see cref="Workbook.Sheets"/> holds them in the same order). Chart sheets are
    /// left out.
    /// </summary>
    internal static (Workbook Book, List<(int Index, string Part, bool Hidden)> Sheets) ReadAll(string path)
    {
        using var package = new OpcPackage(path, DocumentLimits.Default);
        var workbookPath = package.MainPartPath ?? "xl/workbook.bin";
        var reader = new XlsbReader(package, DocumentLimits.Default) { _all = [] };
        var book = reader.ReadWorkbook(workbookPath);
        return (book, reader._all);
    }

    /// <summary>The worksheets read, hidden ones too, while <see cref="ReadAll"/> reads; null otherwise.</summary>
    private List<(int Index, string Part, bool Hidden)>? _all;

    private Workbook ReadWorkbook(string workbookPath)
    {
        var part = ReadWorkbookPart(workbookPath);
        _part = part;
        _cellPictures = new CellPictures(_package, workbookPath, ValueMetadata);
        _date1904 = part.Date1904;
        _book.KeepsFormulas &= !_date1904;
        _formatter = new NumberFormatter(_date1904);
        _theme = _package.TargetOfType(workbookPath, "/theme") is { } theme ? _package.Part(theme) : null;
        _colors = OoxmlColors.FromTheme(_theme);

        var result = _book;
        if (!_date1904)
            result.Formatter = _formatter; // values are kept in the 1900 date system
        if (_whole)
        {
            if (_package.Relationships(workbookPath).Values.Any(r => r.Type.EndsWith("/vbaProject", StringComparison.Ordinal) || r.Type.EndsWith("Macrosheet", StringComparison.OrdinalIgnoreCase)))
                result.LeaveOut(SpreadsheetConverter.MacrosPart);
            SheetLosses.Of(result, _package.Relationships(workbookPath).Values);
            SheetLosses.Properties(result, _package);
            if (part.UserViews)
                result.LeaveOut(SheetLosses.ScenariosPart);
            result.Protection = part.Protection;
            if (part.Protection is not null && part.BadPassword)
                result.LeaveOut(SheetProtection.PasswordPart);
            if (part.Shared)
                result.LeaveOut(SpreadsheetConverter.ProtectionPart); // opens to read only, or asks for a password to write
        }
        foreach (var name in part.Names.Where(n => n.Sheet is null))
            Named(name, result.Names, result.HiddenNames);
        // Styles first: rich text runs of the shared strings point into the fonts.
        if (_package.TargetOfType(workbookPath, "/styles") is { } styles)
            ReadStyles(styles, result);
        if (_package.TargetOfType(workbookPath, "/sharedStrings") is { } shared)
            ReadSharedStrings(shared);

        var relationships = _package.Relationships(workbookPath);
        var hidden = new List<SheetEntry>();
        var ownNames = part.Names.Where(n => n.Sheet is not null).ToLookup(n => n.Sheet!.Value);
        for (var index = 0; index < part.Sheets.Count; index++)
        {
            var entry = part.Sheets[index];
            var leave = entry.State != 0 && _all is null && !_whole;
            if (leave)
                hidden.Add(entry);
            if (leave || entry.RelationshipId is null || !relationships.TryGetValue(entry.RelationshipId, out var relationship)
                || relationship.External)
            {
                if (_whole)
                    result.LeaveOut(SheetLosses.SheetsPart);
                continue; // hidden sheets
            }
            if (relationship.Type.EndsWith("/chartsheet", StringComparison.Ordinal))
            {
                if (_all is not null)
                    continue;
                if (ReadChartSheet(entry.Name.Length > 0 ? entry.Name : "Chart", relationship.Target) is { } chartSheet)
                    result.ChartSheets.Add((result.Sheets.Count, chartSheet));
                else if (_whole)
                    result.LeaveOut(SpreadsheetConverter.ChartsPart);
                continue;
            }
            if (!relationship.Type.EndsWith("/worksheet", StringComparison.Ordinal))
            {
                // Dialog and macro sheets; macros are counted above.
                if (_whole && !relationship.Type.EndsWith("Macrosheet", StringComparison.OrdinalIgnoreCase))
                    result.LeaveOut(SheetLosses.SheetsPart);
                continue;
            }
            if (_whole && !_package.Exists(relationship.Target))
                result.LeaveOut(SheetLosses.SheetsPart); // an empty sheet stands for it
            var sheet = ReadSheet(entry.Name.Length > 0 ? entry.Name : "Sheet", relationship.Target);
            ShareFormulas(sheet);
            if (index == part.Active)
                result.ActiveSheet = sheet;
            sheet.Visibility = entry.State switch { 0 => SheetVisibility.Visible, 2 => SheetVisibility.VeryHidden, _ => SheetVisibility.Hidden };
            if (part.Titles.TryGetValue(index, out var titles))
            {
                // Whole rows repeat at the top, whole columns at the left.
                foreach (var range in titles)
                {
                    if (range.Left == 0 && range.Right == SheetPagination.MaxColumn)
                        sheet.TitleRows ??= (range.Top, range.Bottom);
                    else if (range.Top == 0 && range.Bottom == SheetPagination.MaxRow)
                        sheet.TitleColumns ??= (range.Left, range.Right);
                }
            }
            if (part.Areas.TryGetValue(index, out var areas))
                sheet.PrintArea.AddRange(areas);
            foreach (var name in ownNames[index])
                Named(name, sheet.Names, sheet.HiddenNames);
            result.Sheets.Add(sheet);
            _all?.Add((index, relationship.Target, entry.State != 0));
        }
        XlsxDrawing.LinkTexts(result);
        result.CellPicturesLeftOut = _cellPictures.LeftOut;
        // Hidden sheets are read only when a conditional format's formula points to them, or a chart without values.
        if (hidden.Count > 0 && ConditionalFormatting.SheetsPointedTo(result) is { Count: > 0 } wanted)
        {
            foreach (var entry in hidden.Where(entry => wanted.Contains(entry.Name)))
            {
                if (entry.RelationshipId is { } id && relationships.TryGetValue(id, out var relationship) && !relationship.External
                    && relationship.Type.EndsWith("/worksheet", StringComparison.Ordinal))
                    result.FormulaSheets.Add(ReadSheet(entry.Name, relationship.Target));
            }
        }
        XlsxDrawing.FillCharts(result, _charts);
        return result;
    }

    // ───────────────────────── Metadata ─────────────────────────

    /// <summary>
    /// The rich value (of the richData parts) each value metadata block names, -1 for the blocks that name none: a block
    /// (BrtMdb) has the type and the number of a record in the type's future metadata, where XLRICHVALUE records hold it.
    /// </summary>
    private List<int> ValueMetadata(string partPath)
    {
        using var stream = _package.OpenPart(partPath);
        if (stream is null)
            return [];
        var types = new List<string?>();
        var blocks = new List<List<(int Type, uint Record)>>();
        var values = new List<int>();
        var (rich, ofValues) = (false, false);
        var records = new Records(stream, partPath, this);
        while (records.Next())
        {
            switch (records.Type)
            {
                case Mdtinfo:
                    var type = records.Fields();
                    type.Skip(8); // flags and the version of Excel
                    types.Add(type.String());
                    break;
                case BeginEsfmd:
                    var store = records.Fields();
                    store.U32();
                    rich = store.String() == RichValues;
                    break;
                case BeginFmd when rich:
                    values.Add(-1);
                    break;
                case BeginRichValueBlock when rich && values.Count > 0:
                    var value = records.Fields();
                    value.U32(); // FRTBlank
                    values[^1] = value.U32() is <= int.MaxValue and var index ? (int)index : -1;
                    break;
                case BeginEsmdb:
                    var collection = records.Fields();
                    collection.U32();
                    ofValues = collection.U32() == 0;
                    break;
                case Mdb when ofValues:
                    var block = records.Fields();
                    var entries = new List<(int, uint)>();
                    for (var count = block.U32(); count > 0 && block.Left >= 8; count--)
                        entries.Add((block.I32(), block.U32()));
                    blocks.Add(entries);
                    break;
            }
        }
        var richType = types.IndexOf(RichValues) + 1;
        return blocks.ConvertAll(entries => entries.Where(e => e.Type == richType && e.Record < values.Count).Select(e => values[(int)e.Record]).FirstOrDefault(-1));
    }

    /// <summary>The metadata type of rich values.</summary>
    private const string RichValues = "XLRICHVALUE";

    // ───────────────────────── Shared strings ─────────────────────────

    private void ReadSharedStrings(string partPath)
    {
        using var stream = _package.OpenPart(partPath);
        if (stream is null)
            return;
        var records = new Records(stream, partPath, this);
        while (records.Next())
        {
            if (records.Type == SstItem)
            {
                var item = records.Fields();
                _sharedStrings.Add(RichText(ref item));
            }
        }
    }

    /// <summary>A RichStr: the text and, when it has runs, the pieces in their fonts (phonetic text skipped).</summary>
    private (string Text, IReadOnlyList<CellRun>? Runs) RichText(ref Fields fields)
    {
        var flags = fields.U8();
        var text = fields.String() ?? "";
        if (_whole && (flags & 2) != 0)
            _book.LeaveOut(SheetLosses.PhoneticPart);
        if ((flags & 1) == 0)
            return (text, null);
        var count = fields.U32();
        if (count == 0 || count > 0x7FFF || count > fields.Left / 4)
            return (text, null);
        var starts = new List<(int Start, int Font)>();
        for (var i = 0; i < count; i++)
        {
            var start = fields.U16();
            var font = fields.U16();
            if (start < text.Length && (starts.Count == 0 || start > starts[^1].Start))
                starts.Add((start, font));
        }
        if (starts.Count == 0)
            return (text, null);
        var runs = new List<CellRun>();
        if (starts[0].Start > 0)
            runs.Add(new CellRun(text[..starts[0].Start]));
        for (var i = 0; i < starts.Count; i++)
        {
            var end = i + 1 < starts.Count ? starts[i + 1].Start : text.Length;
            var piece = text[starts[i].Start..end];
            if (starts[i].Font >= _fonts.Count)
            {
                runs.Add(new CellRun(piece));
                continue;
            }
            var font = _fonts[starts[i].Font];
            runs.Add(new CellRun(piece)
            {
                Bold = font.Bold,
                Italic = font.Italic,
                Underline = font.Underline,
                Strike = font.Strike,
                FontSize = font.Size,
                Color = font.Color,
                FontName = font.Name,
                Script = font.Script,
            });
        }
        return (text, runs);
    }

    // ───────────────────────── Styles ─────────────────────────

    private sealed record FontInfo(bool Bold, bool Italic, bool Underline, bool DoubleUnderline, bool Strike, double? Size, string? Color, string? Name, int Script);

    private void ReadStyles(string partPath, Workbook book)
    {
        using var stream = _package.OpenPart(partPath);
        if (stream is null)
            return;
        var formats = new Dictionary<int, string>();
        var fills = new List<(string? Color, string? Pattern, string? Background, CellGradient? Gradient)>();
        var borders = new List<(CellBorder Left, CellBorder Right, CellBorder Top, CellBorder Bottom, CellBorder Up, CellBorder Down)>();
        var styleFonts = new List<int>();
        // Cell style XFs (font, fill, border, xfGrbitAtr) and the named cell styles pointing at them.
        var styleXfs = new List<(int Font, int Fill, int Border, int Ignored)>();
        var namedStyles = new List<(string Name, uint Xf)>();
        var cellXfs = new List<(int Format, int Font, int Fill, int Border, int Rotation, int Indent, int Alignment)>();
        var inCellXfs = false;
        var inStyleXfs = false;
        var inDxfs = false;
        // The table style being read and its parts (dxf ids into the BrtDXFs).
        string? tableStyle = null;
        var tableUse = 0;
        List<(string Type, int Size, uint Dxf)>? tableParts = null;
        var ownStyles = new List<(string Name, int Use, List<(string Type, int Size, uint Dxf)> Parts)>();
        var records = new Records(stream, partPath, this);
        while (records.Next())
        {
            switch (records.Type)
            {
                case Fmt:
                    var format = records.Fields();
                    var id = format.U16();
                    var code = format.String();
                    formats.TryAdd(id, code ?? "General");
                    break;
                case Font:
                    _fonts.Add(ReadFont(records.Fields()));
                    break;
                case Fill:
                    fills.Add(ReadFill(records.Fields()));
                    break;
                case Border:
                    borders.Add(ReadBorder(records.Fields()));
                    break;
                case BeginCellXfs:
                    inCellXfs = true;
                    break;
                case EndCellXfs:
                    inCellXfs = false;
                    break;
                case BeginCellStyleXfs:
                    inStyleXfs = true;
                    break;
                case EndCellStyleXfs:
                    inStyleXfs = false;
                    break;
                case Dxf14:
                    // An FRTBlank, then the same as a BrtDXF.
                    var later = records.Fields();
                    later.U32();
                    _dxfs14.Add(ReadDifferential(later, out _));
                    break;
                case BeginDXFs:
                    inDxfs = true;
                    break;
                case EndDXFs:
                    inDxfs = false;
                    break;
                case DXF when inDxfs:
                    _dxfs.Add(ReadDifferential(records.Fields(), out var inner));
                    _dxfInner.Add(inner);
                    break;
                case BeginTableStyle:
                    var begin = records.Fields();
                    // fIsPivot (0x02) and fIsTable (0x04): what the style is for.
                    tableUse = begin.U16() & 0x06;
                    begin.U32(); // ctse
                    tableStyle = tableUse != 0 ? begin.String(nullable: true) : null;
                    tableParts = [];
                    break;
                case TableStyleRecord when tableParts is not null && tableParts.Count < 64:
                    var element = records.Fields();
                    var tse = element.U32();
                    var size = element.U32();
                    var dxfId = element.U32();
                    if (SheetPivots.PartOf(tse) is { } part)
                        tableParts.Add((part, (int)Math.Clamp(size, 1, 9), dxfId));
                    break;
                case StyleRecord when namedStyles.Count < SheetTables.MaxCellStyles:
                    var named = records.Fields();
                    var styleXf = named.U32();
                    named.Skip(4); // grbitObj1, iStyBuiltIn, iLevel
                    if (named.String(nullable: true) is { Length: > 0 } styleName)
                        namedStyles.Add((styleName, styleXf));
                    break;
                case EndTableStyle:
                    if (tableStyle is { Length: > 0 } && tableParts is not null && ownStyles.Count < SheetTables.MaxTables)
                        ownStyles.Add((tableStyle, tableUse, tableParts));
                    (tableStyle, tableParts) = (null, null);
                    break;
                case Xf when inCellXfs || inStyleXfs:
                    var xf = records.Fields();
                    xf.U16(); // ixfeParent
                    var numberFormat = xf.U16();
                    var font = xf.U16();
                    var fill = xf.U16();
                    var border = xf.U16();
                    var rotation = xf.U8();
                    var indent = xf.U8();
                    var alignment = xf.U16();
                    if (inStyleXfs)
                    {
                        styleFonts.Add(font);
                        if (styleXfs.Count < SheetTables.MaxCellStyles)
                            styleXfs.Add((font, fill, border, xf.Left >= 2 ? xf.U16() & 0x3F : 0));
                    }
                    else
                        cellXfs.Add((numberFormat, font, fill, border, rotation, indent, alignment));
                    break;
            }
        }

        // The Normal style's font (the first cell style): Excel measures column widths in its digits.
        var normal = styleFonts.Count > 0 && styleFonts[0] < _fonts.Count ? _fonts[styleFonts[0]] : _fonts.FirstOrDefault();
        if (normal?.Name is { Length: > 0 } fontName)
            book.DefaultFontName = fontName;
        if (normal?.Size is > 0 and <= 409 && normal.Size is { } fontSize)
            book.DefaultFontSize = fontSize;
        if (normal is not null)
            _normal = new CellStyle { Bold = normal.Bold, Italic = normal.Italic, Underline = normal.Underline, Strike = normal.Strike, Color = normal.Color };
        // The cell styles by name, for tables that name one for an area: the font, fill and borders their cell style XF
        // includes (xfGrbitAtr: bit 1 font, 3 border, 4 fill set when left out).
        foreach (var (styleName, xfIndex) in namedStyles)
        {
            if (xfIndex >= styleXfs.Count)
                continue;
            var (fontId, fillId, borderId, ignored) = styleXfs[(int)xfIndex];
            var font = (ignored & 0x02) == 0 && fontId < _fonts.Count ? _fonts[fontId] : null;
            var fill = (ignored & 0x10) == 0 && fillId < fills.Count ? fills[fillId] : default;
            var border = (ignored & 0x08) == 0 && borderId < borders.Count ? borders[borderId] : NoBorders;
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

        // The table and PivotTable styles' parts point into the BrtDXFs, which may come before or after them.
        foreach (var (name, use, parts) in ownStyles)
        {
            var style = new TableStyle(parts.Where(p => p.Dxf < _dxfs.Count)
                .GroupBy(p => p.Type).ToDictionary(g => g.Key, g =>
                {
                    var (_, size, dxf) = g.First();
                    return new TableStylePart(_dxfs[(int)dxf], _dxfInner[(int)dxf].Vertical, _dxfInner[(int)dxf].Horizontal, size);
                }, StringComparer.Ordinal));
            if ((use & 0x04) != 0)
                _tableStyles[name] = style;
            if ((use & 0x02) != 0)
                _pivotStyles[name] = style;
        }

        foreach (var (formatId, fontId, fillId, borderId, rotation, indent, alignment) in cellXfs)
        {
            var font = fontId < _fonts.Count ? _fonts[fontId] : null;
            var fill = fillId < fills.Count ? fills[fillId] : default;
            var border = borderId < borders.Count ? borders[borderId] : NoBorders;
            var horizontal = alignment & 0x07;
            var vertical = (alignment >> 3) & 0x07;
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
                // alc: general, left, center, right, fill, justify, center across selection, distributed.
                Align = horizontal switch
                {
                    1 => CellAlign.Left,
                    2 or 6 => CellAlign.Center,
                    3 => CellAlign.Right,
                    _ => CellAlign.General,
                },
                SpecialAlign = horizontal switch
                {
                    4 => CellSpecialAlign.Fill,
                    5 => CellSpecialAlign.Justify,
                    6 => CellSpecialAlign.CenterAcross,
                    7 => CellSpecialAlign.Distributed,
                    _ => CellSpecialAlign.None,
                },
                // alcv: top, center, bottom, justify, distributed.
                VerticalAlign = vertical switch
                {
                    0 or 3 or 4 => CellVerticalAlign.Top,
                    1 => CellVerticalAlign.Center,
                    _ => CellVerticalAlign.Bottom,
                },
                VerticalJustify = vertical is 3 or 4,
                Wrap = (alignment & 0x40) != 0,
                Shrink = (alignment & 0x100) != 0,
                Unlocked = _whole && (alignment & 0x1000) == 0,
                HidesFormula = _whole && (alignment & 0x2000) != 0,
                Indent = Math.Min(indent, 250),
                Rotation = XlsxReader.Rotation(rotation),
                Left = border.Left,
                Right = border.Right,
                Top = border.Top,
                Bottom = border.Bottom,
                DiagonalUp = border.Up,
                DiagonalDown = border.Down,
            };
            _cellFormats.Add((style, formats.GetValueOrDefault(formatId) ?? NumberFormatter.Standard(formatId) ?? "General"));
        }
    }

    private static readonly (CellBorder Left, CellBorder Right, CellBorder Top, CellBorder Bottom, CellBorder Up, CellBorder Down) NoBorders =
        (CellBorder.None, CellBorder.None, CellBorder.None, CellBorder.None, CellBorder.None, CellBorder.None);

    private FontInfo ReadFont(Fields font)
    {
        var height = font.U16();
        var flags = font.U16();
        var weight = font.U16();
        var script = font.U16();
        var underline = font.U8();
        font.Skip(3); // bFamily, bCharSet, unused
        var color = Color(ref font);
        font.U8(); // bFontScheme
        var name = font.String();
        return new FontInfo(
            weight >= 700,
            (flags & 0x02) != 0,
            underline is not 0,
            underline is 0x02 or 0x22,
            (flags & 0x08) != 0,
            height is >= 20 and <= 0x1FFF ? height / 20.0 : null,
            color,
            name is { Length: > 0 } ? name : null,
            script switch { 1 => 1, 2 => -1, _ => 0 });
    }

    private (string? Color, string? Pattern, string? Background, CellGradient? Gradient) ReadFill(Fields fill)
    {
        var pattern = fill.U32();
        var foreground = Color(ref fill);
        var background = Color(ref fill);
        if (pattern == 0x28)
        {
            var type = fill.U32();
            var degree = fill.F64();
            var inner = (fill.F64(), fill.F64(), fill.F64(), fill.F64());
            var count = fill.U32();
            var stops = new List<(double Position, string Color)>();
            for (var i = 0; i < Math.Min(count, 16u) && fill.Left >= 16; i++)
            {
                var color = Color(ref fill);
                var position = fill.F64();
                if (color is not null)
                    stops.Add((double.IsFinite(position) ? Math.Clamp(position, 0, 1) : 0, color));
            }
            if (stops.Count == 0)
                return default;
            // A rectangular (path) gradient is drawn as a linear one from its first colour to its last.
            return (stops[0].Color, null, null, stops.Count > 1 ? new CellGradient(type == 0 && double.IsFinite(degree) ? degree : 0, stops) { Inner = type == 0 ? null : inner } : null);
        }
        if (pattern >= Patterns.Length || Patterns[pattern] is not { } name || name == "gray125")
            return default;
        return name == "solid"
            ? (foreground ?? background, null, null, null)
            : (foreground ?? "#000000", name, background, null);
    }

    private (CellBorder Left, CellBorder Right, CellBorder Top, CellBorder Bottom, CellBorder Up, CellBorder Down) ReadBorder(Fields border)
    {
        var flags = border.U8();
        var top = Side(ref border);
        var bottom = Side(ref border);
        var left = Side(ref border);
        var right = Side(ref border);
        var diagonal = Side(ref border);
        return (left, right, top, bottom, (flags & 2) != 0 ? diagonal : CellBorder.None, (flags & 1) != 0 ? diagonal : CellBorder.None);
    }

    /// <summary>A table style by name: the workbook's own, else a built-in one in the workbook's theme colours.</summary>
    private TableStyle? TableStyleOf(string? name) =>
        name is null ? null : _tableStyles.TryGetValue(name, out var own) ? own : SheetTables.BuiltIn(name, ThemeColor);

    /// <summary>A PivotTable style by name: the workbook's own, else a built-in one in the workbook's theme colours.</summary>
    private TableStyle? PivotStyleOf(string? name) =>
        name is null ? null : _pivotStyles.TryGetValue(name, out var own) ? own : SheetPivots.BuiltIn(name, ThemeColor);

    private string? ThemeColor(int theme, double tint) => _colors.Spreadsheet(new XElement("color", new XAttribute("theme", theme),
        new XAttribute("tint", tint.ToString("R", CultureInfo.InvariantCulture))));

    /// <summary>
    /// A BrtDXF: what a conditional format or a table style part changes, as XFProps (fill, font colour, bold, italic,
    /// underline, strike, the four borders and those between cells; the rest is left as it is, as for XLSX).
    /// </summary>
    private DifferentialStyle ReadDifferential(Fields dxf, out (CellBorder? Vertical, CellBorder? Horizontal) inner)
    {
        inner = (null, null);
        dxf.U16(); // fNewBorder
        dxf.U16(); // XFProps.reserved
        var count = dxf.U16();
        string? foreground = null, background = null;
        (int Type, double Degree)? gradient = null;
        var stops = new List<(double Position, string Color)>();
        var style = new DifferentialStyle();
        for (var i = 0; i < count && dxf.Left >= 4; i++)
        {
            var type = dxf.U16();
            var size = dxf.U16();
            // cb counts the property's own four bytes.
            if (size < 4 || size - 4 > dxf.Left)
                break;
            var data = new Fields(dxf.Bytes(size - 4), "styles");
            switch (type)
            {
                case 0x01 when data.Left >= 8:
                    foreground = Color(ref data);
                    break;
                case 0x02 when data.Left >= 8:
                    background = Color(ref data);
                    break;
                case 0x03 when data.Left >= 12:
                    gradient = (data.I32(), data.F64());
                    break;
                case 0x04 when data.Left >= 18 && stops.Count < 16:
                    data.U16();
                    var position = data.F64();
                    if (Color(ref data) is { } stop)
                        stops.Add((double.IsFinite(position) ? Math.Clamp(position, 0, 1) : 0, stop));
                    break;
                case 0x05 when data.Left >= 8:
                    style = style with { Color = Color(ref data) };
                    break;
                case (>= 0x06 and <= 0x09) or 0x0B or 0x0C when data.Left >= 10:
                    var color = Color(ref data);
                    var line = data.U16();
                    CellBorder? side = line is > 0 and < 14 ? new CellBorder(BorderStyles[line], color) : null;
                    if (type == 0x0B)
                        inner = (side, inner.Horizontal);
                    else if (type == 0x0C)
                        inner = (inner.Vertical, side);
                    else
                    {
                        style = type switch
                        {
                            0x06 => style with { Top = side },
                            0x07 => style with { Bottom = side },
                            0x08 => style with { Left = side },
                            _ => style with { Right = side },
                        };
                    }
                    break;
                case 0x19 when data.Left >= 2:
                    style = style with { Bold = data.U16() >= 700 };
                    break;
                case 0x1A when data.Left >= 1:
                    style = style with { Underline = (data.Left >= 2 ? data.U16() : data.U8()) != 0 };
                    break;
                case 0x1C when data.Left >= 1:
                    style = style with { Italic = data.U8() != 0 };
                    break;
                case 0x1D when data.Left >= 1:
                    style = style with { Strike = data.U8() != 0 };
                    break;
                case 0x26 when data.Left >= 5:
                    // As [MS-XLS] writes a format: its number, its length, one or two bytes per character, the characters.
                    data.U16();
                    var characters = data.U16();
                    var wide = (data.U8() & 0x01) != 0;
                    if (characters * (wide ? 2 : 1) <= data.Left)
                        style = style with { NumberFormat = (wide ? Encoding.Unicode : Encoding.Latin1).GetString(data.Bytes(characters * (wide ? 2 : 1))) };
                    break;
                case 0x29 when data.Left >= 2:
                    style = style with { NumberFormat = _formatter.BuiltIn(data.U16()) ?? style.NumberFormat };
                    break;
            }
        }
        // A differential fill's colour is its background (the foreground only for patterns), as in XLSX.
        if (gradient is var (kind, degree) && stops.Count > 0)
            return style with { Fill = stops[0].Color, Gradient = stops.Count > 1 ? new CellGradient(kind == 0 && double.IsFinite(degree) ? degree : 0, stops) : null };
        return style with { Fill = background ?? foreground };
    }

    /// <summary>A Blxf: the line style and colour of one border side.</summary>
    private CellBorder Side(ref Fields fields)
    {
        var style = fields.U8();
        fields.U8();
        var color = Color(ref fields);
        return style is 0 or >= 14 ? CellBorder.None : new CellBorder(BorderStyles[style], color);
    }

    /// <summary>
    /// A BrtColor as "#RRGGBB", or null for automatic. Theme indexes and tints mean what they mean in SpreadsheetML,
    /// so they go through the same resolution.
    /// </summary>
    private string? Color(ref Fields fields)
    {
        var type = fields.U8() >> 1;
        var index = fields.U8();
        var tint = fields.I16();
        var (red, green, blue) = (fields.U8(), fields.U8(), fields.U8());
        fields.U8(); // alpha
        var color = type switch
        {
            1 => new XElement("color", new XAttribute("indexed", index)),
            2 => new XElement("color", new XAttribute("rgb", $"FF{red:X2}{green:X2}{blue:X2}")),
            3 => new XElement("color", new XAttribute("theme", index)),
            _ => null,
        };
        if (color is null)
            return null;
        if (tint != 0)
            color.SetAttributeValue("tint", Math.Clamp(tint / 32767.0, -1, 1).ToString("R", CultureInfo.InvariantCulture));
        return _colors.Spreadsheet(color);
    }

    // ───────────────────────── Sheets ─────────────────────────

    private Worksheet ReadSheet(string name, string partPath)
    {
        var sheet = new Worksheet(name);
        using var stream = _package.OpenPart(partPath);
        if (stream is null)
            return sheet;

        var row = -1;
        var views = 0;
        var inView = false;
        var breaks = 0; // 1 = row breaks, 2 = column breaks
        var fitToPage = false;
        (uint Paper, uint Scale, int FirstPage, uint FitWidth, uint FitHeight, int Flags)? page = null;
        double[]? margins = null;
        int? options = null;
        SheetHeaderFooter? headerFooter = null;
        string? headerPictures = null;
        string? drawing = null;
        string? notes = null;
        var inListParts = false;
        var tableParts = new List<string>();
        var metadata = 0;
        PasswordCheck? password = null; // comes before the protection
        var filter = _whole ? new FilterRecords(_book) : null;

        var formats = new SheetFormats(this, sheet);
        var records = new Records(stream, partPath, this);
        while (records.Next())
        {
            if (formats.Read(records) || filter?.Take(records.Type, records) == true)
                continue;
            switch (records.Type)
            {
                case RowHdr:
                    row = ReadRow(records.Fields(), sheet, _whole);
                    break;
                case ValueMeta:
                    metadata = records.Fields().I32();
                    break;
                case >= CellBlank and <= FmlaError or CellRString:
                    if (row >= 0)
                        ReadCell(records.Type, records.Fields(), row, sheet, metadata);
                    metadata = 0; // it is the one cell's after it
                    break;
                case WsProp:
                    var properties = records.Fields();
                    var sheetFlags = properties.U16();
                    fitToPage = (sheetFlags & 0x100) != 0;
                    if (_whole)
                    {
                        (sheet.RowOutline.SummaryBefore, sheet.ColumnOutline.SummaryBefore) = ((sheetFlags & 0x40) == 0, (sheetFlags & 0x80) == 0);
                        if (properties.Left >= 9)
                        {
                            properties.U8();
                            sheet.TabColor = Color(ref properties);
                        }
                    }
                    break;
                case WsFmtInfo:
                    ReadFormatInfo(records.Fields(), sheet);
                    break;
                case BeginWsView:
                    // The first view is the one Excel opens with.
                    inView = views++ == 0;
                    if (inView)
                    {
                        var window = records.Fields();
                        var shows = window.U16();
                        sheet.RightToLeft = (shows & 0x20) != 0;
                        if (_whole && window.Left >= 20)
                            sheet.View = Window(shows, window);
                    }
                    break;
                case EndWsView:
                    inView = false;
                    break;
                case Pane when inView:
                    var pane = records.Fields();
                    var beside = pane.F64(); // xnumXSplit: columns (the spec's prose swaps the two; the order is BIFF8 PANE's x, y)
                    var frozen = pane.F64();
                    var (paneRow, paneColumn, activePane) = (pane.U32(), pane.U32(), pane.U32());
                    var freezes = (pane.U8() & 0x03) != 0;
                    if (freezes && double.IsFinite(frozen) && frozen is >= 0 and <= SheetPagination.MaxRow)
                        sheet.FrozenRows = (int)frozen;
                    if (_whole)
                    {
                        sheet.View = sheet.View with
                        {
                            FrozenColumns = freezes && beside is >= 1 and <= SheetPagination.MaxColumn ? (int)beside : 0,
                            Split = freezes ? default : (beside is > 0 and < 100_000 ? beside / 20 : 0, frozen is > 0 and < 100_000 ? frozen / 20 : 0),
                            PaneTopLeft = paneRow <= SheetPagination.MaxRow && paneColumn <= SheetPagination.MaxColumn ? ((int)paneRow, (int)paneColumn) : null,
                            ActivePane = SheetView.PaneOf(activePane),
                        };
                    }
                    break;
                case Sel when inView && _whole:
                    var chosen = records.Fields();
                    if (chosen.U32() == (uint)(sheet.View.ActivePane ?? SheetPane.TopLeft))
                        sheet.View = Selected(sheet.View, chosen);
                    break;
                case ColInfo:
                    ReadColumns(records.Fields(), sheet);
                    break;
                case MergeCell:
                    var merge = records.Fields();
                    var (top, bottom, left, right) = (merge.U32(), merge.U32(), merge.U32(), merge.U32());
                    if (top <= bottom && left <= right && (bottom > top || right > left) && bottom <= SheetPagination.MaxRow && right <= SheetPagination.MaxColumn)
                        sheet.Merges.Add(new CellRange((int)top, (int)left, (int)bottom, (int)right));
                    break;
                case ActiveX when _whole:
                    _book.LeaveOut(SpreadsheetConverter.ControlsPart);
                    break;
                case OleObject when _whole:
                    _book.LeaveOut(SheetDrawingLosses.ObjectsPart);
                    break;
                case DVal or DVal14 when _whole:
                    SheetValidations.Add(_book, sheet, ReadValidation(records.Fields(), future: records.Type == DVal14));
                    break;
                case SheetLocksIso when _whole:
                    var iso = records.Fields();
                    var times = iso.U32();
                    iso.Skip(16 * 4); // what is locked, which the next record says again
                    password = ReadPassword(ref iso, times, out var damaged);
                    if (damaged)
                        _book.LeaveOut(SheetProtection.PasswordPart);
                    break;
                case SheetLocks when _whole:
                    sheet.Protection = ReadProtection(records.Fields(), password);
                    break;
                case BeginScenMan or BeginUserShViews when _whole:
                    _book.LeaveOut(SheetLosses.ScenariosPart);
                    break;
                case BkHim when _whole:
                    _book.LeaveOut(SpreadsheetConverter.PicturesPart); // behind the cells, in the window only
                    break;
                case EditableRange or EditableRangeIso when _whole:
                    _book.LeaveOut(SheetProtection.RulesPart);
                    break;
                case ShrFmla when _whole && _shared is { } group:
                    var formula = records.Fields();
                    formula.Skip(16);
                    if (formula.U32() is var sharedLength && sharedLength <= formula.Left)
                        _sharedFormulas[group] = FormulaText(formula.Bytes((int)sharedLength).ToArray(), group, cells: true) is { } words ? new SheetFormula(words, group.Row, group.Column) : null;
                    break;
                case HLink when _whole:
                    var link = records.Fields();
                    var (linkTop, linkBottom, linkLeft, linkRight) = (link.U32(), link.U32(), link.U32(), link.U32());
                    var target = link.String(nullable: true);
                    if (linkTop <= linkBottom && linkLeft <= linkRight && linkBottom <= SheetPagination.MaxRow && linkRight <= SheetPagination.MaxColumn)
                    {
                        var address = target is not { Length: > 0 } ? null
                            : _package.Relationships(partPath).TryGetValue(target, out var goal) && goal.External ? goal.Target : "?:"; // nowhere
                        SheetLinks.Add(_book, sheet, new CellRange((int)linkTop, (int)linkLeft, (int)linkBottom, (int)linkRight), address, link.String(), link.String());
                    }
                    break;
                case BeginRwBrk:
                    breaks = 1;
                    break;
                case BeginColBrk:
                    breaks = 2;
                    break;
                case EndRwBrk or EndColBrk:
                    breaks = 0;
                    break;
                case Brk when breaks != 0:
                    var brk = records.Fields();
                    var at = brk.U32();
                    brk.Skip(8);
                    var manual = brk.U32() != 0;
                    if (manual && at > 0 && at <= (breaks == 1 ? SheetPagination.MaxRow : SheetPagination.MaxColumn))
                        (breaks == 1 ? sheet.RowBreaks : sheet.ColumnBreaks).Add((int)at);
                    break;
                case PrintOptions:
                    options = records.Fields().U16();
                    break;
                case Margins:
                    var fields = records.Fields();
                    margins = [fields.F64(), fields.F64(), fields.F64(), fields.F64(), fields.F64(), fields.F64()];
                    break;
                case PageSetup:
                    var setup = records.Fields();
                    var paper = setup.U32();
                    var scale = setup.U32();
                    setup.Skip(12); // iRes, iVRes, iCopies
                    var firstPage = setup.I32();
                    var fitWidth = setup.U32();
                    var fitHeight = setup.U32();
                    page = (paper, scale, firstPage, fitWidth, fitHeight, setup.U16());
                    break;
                case BeginHeaderFooter:
                    headerFooter = ReadHeaderFooter(records.Fields());
                    break;
                case Drawing:
                    drawing = records.Fields().String(nullable: true);
                    break;
                case LegacyDrawingHF:
                    headerPictures = records.Fields().String(nullable: true);
                    break;
                case LegacyDrawing:
                    notes = records.Fields().String(nullable: true);
                    break;
                case BeginListParts:
                    inListParts = true;
                    break;
                case EndListParts:
                    inListParts = false;
                    break;
                case ListPart when inListParts && tableParts.Count < SheetTables.MaxTables:
                    if (records.Fields().String(nullable: true) is { } tableRelation)
                        tableParts.Add(tableRelation);
                    break;
            }
        }

        sheet.Filter = filter?.Filter;
        sheet.PageSetup = PageSetupOf(page, margins, options, fitToPage, headerFooter, partPath, headerPictures);
        var tables = new List<SheetTable>();
        foreach (var relation in tableParts)
        {
            if (++_tables <= SheetTables.MaxTables && _package.Target(partPath, relation) is { } tablePart && ReadTable(tablePart, sheet) is { } table)
                tables.Add(table);
            else if (_whole)
                _book.LeaveOut(SheetFilters.TablesPart);
        }
        if (_whole)
            SheetLosses.Of(_book, _package.Relationships(partPath).Values);
        SheetTables.Apply(sheet, tables, TableStyleOf, _normal, _tableBudget);
        var pivots = new List<SheetPivot>();
        foreach (var relationship in _package.Relationships(partPath).Values)
        {
            // The PivotTable parts are implicit relationships of the sheet ([MS-XLSB] 2.1.7.40: …/PivotTable).
            if (relationship.External || !relationship.Type.EndsWith("/pivotTable", StringComparison.OrdinalIgnoreCase))
                continue;
            if (_whole)
                _book.LeaveOut(SheetFilters.PivotsPart);
            if (++_pivots <= SheetPivots.MaxPivots && ReadPivot(relationship.Target) is { } pivot)
                pivots.Add(pivot);
        }
        SheetPivots.Apply(sheet, pivots, PivotStyleOf, _normal, _tableBudget);
        if (_package.TargetOfType(partPath, "/comments") is { } commentsPart)
            ReadComments(commentsPart, sheet, SheetComments.Vml(_package, _package.Target(partPath, notes)));
        SheetComments.Threaded(_package, partPath, sheet, () => _persons ??= SheetComments.Persons(_package, _package.MainPartPath ?? "xl/workbook.bin"));
        if (_package.Target(partPath, drawing) is { } drawingPart)
            sheet.Drawings.AddRange(XlsxDrawing.Read(_package, drawingPart, _theme?.Root, read: true, _charts, _whole ? _book : null).Drawings);
        return sheet;
    }

    /// <summary>
    /// A table part ([MS-XLSB] 2.1.7.51): BrtBeginList's range, header / total rows, the cell styles it names
    /// (stStyleHeader, stStyleData, stStyleAgg) and formats (nDxfHeader, nDxfData, nDxfAgg and the border ones), each
    /// BrtBeginListCol's (stStyleHeader, stStyleInsertRow and nDxfInsertRow taken as its data rows', stStyleAgg;
    /// nDxfHdr, nDxfAgg), BrtTableStyleClient's style and options; null without a range.
    /// </summary>
    private SheetTable? ReadTable(string partPath, Worksheet sheet)
    {
        using var stream = _package.OpenPart(partPath);
        if (stream is null)
            return null;
        SheetTable? table = null;
        var filter = _whole ? new FilterRecords(_book) : null;
        string? tableName = null;
        var formats = new List<TableFormat>();
        var column = 0;
        void Format(uint dxf, TableArea area, bool outline, int? at)
        {
            if (dxf < _dxfs.Count)
                formats.Add(new TableFormat(area, new TableStylePart(_dxfs[(int)dxf], _dxfInner[(int)dxf].Vertical, _dxfInner[(int)dxf].Horizontal), outline, at));
        }
        // A cell style named for an area goes under that area's own formats.
        void Named(string? name, TableArea area, int? at)
        {
            if (name is { Length: > 0 } && _cellStyles.TryGetValue(name, out var part))
                formats.Add(new TableFormat(area, part, false, at));
        }
        // An XLNullableWideString at the end of a record, or null when the record ends before it.
        static string? Optional(ref Fields fields) => fields.Left >= 4 ? fields.String(nullable: true) : null;
        var records = new Records(stream, partPath, this);
        while (records.Next())
        {
            if (filter?.Take(records.Type, records) == true)
                continue;
            switch (records.Type)
            {
                case BeginList when table is null:
                    var list = records.Fields();
                    var (top, bottom, left, right) = (list.U32(), list.U32(), list.U32(), list.U32());
                    list.Skip(8); // lt, idList
                    var header = list.U32();
                    var totals = list.U32();
                    if (top > bottom || left > right || bottom > SheetPagination.MaxRow || right > SheetPagination.MaxColumn)
                        return null;
                    if (list.Left >= 28)
                    {
                        list.Skip(4); // fShownTotalRow, fSingleCell, ...
                        var (headerDxf, dataDxf, totalsDxf) = (list.U32(), list.U32(), list.U32());
                        var (borderDxf, headerBorderDxf, totalsBorderDxf) = (list.U32(), list.U32(), list.U32());
                        if (list.Left >= 4)
                        {
                            list.Skip(4); // dwConnID
                            Optional(ref list); // stName
                            tableName = Optional(ref list); // stDisplayName
                            Optional(ref list); // stComment
                            var (headerStyle, dataStyle, totalsStyle) = (Optional(ref list), Optional(ref list), Optional(ref list));
                            Named(headerStyle, TableArea.Header, null);
                            Named(dataStyle, TableArea.Data, null);
                            Named(totalsStyle, TableArea.Totals, null);
                        }
                        Format(headerDxf, TableArea.Header, false, null);
                        Format(dataDxf, TableArea.Data, false, null);
                        Format(totalsDxf, TableArea.Totals, false, null);
                        Format(headerBorderDxf, TableArea.Header, true, null);
                        Format(borderDxf, TableArea.Data, true, null);
                        Format(totalsBorderDxf, TableArea.Totals, true, null);
                    }
                    table = new SheetTable(new CellRange((int)top, (int)left, (int)bottom, (int)right), null)
                    {
                        HeaderRows = header == 0 ? 0 : 1,
                        TotalRows = totals == 0 ? 0 : 1,
                        RowStripes = false,
                    };
                    break;
                case BeginListCol when table is not null && column <= SheetPagination.MaxColumn:
                    var listColumn = records.Fields();
                    if (listColumn.Left >= 20)
                    {
                        listColumn.Skip(8); // idField, ilta
                        var (headerDxf, insertDxf, totalsDxf) = (listColumn.U32(), listColumn.U32(), listColumn.U32());
                        if (listColumn.Left >= 4)
                        {
                            listColumn.Skip(4); // idqsif
                            Optional(ref listColumn); // stName
                            Optional(ref listColumn); // stCaption
                            Optional(ref listColumn); // stTotal
                            var (headerStyle, insertStyle, totalsStyle) = (Optional(ref listColumn), Optional(ref listColumn), Optional(ref listColumn));
                            Named(headerStyle, TableArea.Header, column);
                            Named(insertStyle, TableArea.Data, column);
                            Named(totalsStyle, TableArea.Totals, column);
                        }
                        Format(headerDxf, TableArea.Header, false, column);
                        Format(insertDxf, TableArea.Data, false, column);
                        Format(totalsDxf, TableArea.Totals, false, column);
                    }
                    column++;
                    break;
                case TableStyleClient when table is not null:
                    var client = records.Fields();
                    var flags = client.U16();
                    return Done(table with
                    {
                        StyleName = client.String(nullable: true),
                        FirstColumn = (flags & 0x01) != 0,
                        LastColumn = (flags & 0x02) != 0,
                        RowStripes = (flags & 0x04) != 0,
                        ColumnStripes = (flags & 0x08) != 0,
                        Formats = formats,
                    });
            }
        }
        return table is null ? null : Done(table with { Formats = formats });

        SheetTable Done(SheetTable read)
        {
            if (_whole)
                sheet.DataTables.Add(new SheetDataTable(tableName, read.Range, read.HeaderRows, read.TotalRows) { Filter = filter!.Filter, Styled = read.StyleName is { Length: > 0 } });
            return read;
        }
    }

    /// <summary>
    /// A PivotTable part ([MS-XLSB] 2.1.7.40): BrtBeginSXLocation's body and where its header, data rows and data
    /// columns start, the page fields (BrtBeginSXPIs, crwPage rows of them), the row and column fields
    /// (BrtBeginISXVDRws / Cols), the row and column pivot lines (BrtBeginSXLI in SXLIRWS / SXLICOLS: itmtype, and the
    /// level from cSic and cisxvis) and BrtTableStyleClient's style and options; null without a location.
    /// </summary>
    private SheetPivot? ReadPivot(string partPath)
    {
        using var stream = _package.OpenPart(partPath);
        if (stream is null)
            return null;
        SheetPivot? pivot = null;
        (int Rows, int Columns, int Fields) pages = (0, 0, 0);
        var (rowFields, columnFields) = (0, 0);
        var (rows, columns) = (new List<PivotItem>(), new List<PivotItem>());
        List<PivotItem>? lines = null;
        var records = new Records(stream, partPath, this);
        while (records.Next())
        {
            switch (records.Type)
            {
                case BeginSXLocation when pivot is null:
                    var location = records.Fields();
                    var (top, bottom, left, right) = (location.U32(), location.U32(), location.U32(), location.U32());
                    var (head, dataRow, dataColumn) = (location.U32(), location.U32(), location.U32());
                    pages = ((int)Math.Clamp(location.I32(), 0, SheetPivots.MaxPageFields), (int)Math.Clamp(location.I32(), 0, SheetPivots.MaxPageFields), 0);
                    if (top > bottom || left > right || bottom > SheetPagination.MaxRow || right > SheetPagination.MaxColumn)
                        return null;
                    pivot = new SheetPivot(new CellRange((int)top, (int)left, (int)bottom, (int)right), null)
                    {
                        FirstHeaderRow = (int)Math.Clamp((long)head - top, 0, bottom - top + 1),
                        FirstDataRow = (int)Math.Clamp((long)dataRow - top, 0, bottom - top + 1),
                        FirstDataColumn = (int)Math.Clamp((long)dataColumn - left, 0, right - left + 1),
                    };
                    break;
                case BeginISXVDRws:
                    rowFields = (int)Math.Min(records.Fields().U32(), 1000);
                    break;
                case BeginISXVDCols:
                    columnFields = (int)Math.Min(records.Fields().U32(), 1000);
                    break;
                case BeginSXLIRws:
                    lines = rows;
                    break;
                case BeginSXLICols:
                    lines = columns;
                    break;
                case EndSXLIRws or EndSXLICols:
                    lines = null;
                    break;
                case BeginSXLI when lines is not null && lines.Count <= SheetPagination.MaxRow:
                    var line = records.Fields();
                    var reused = line.U16();
                    var type = line.U8();
                    line.U8(); // reserved
                    var entries = line.U32();
                    lines.Add(new PivotItem(type switch
                    {
                        0 => PivotItemKind.Data,
                        13 => PivotItemKind.Grand,
                        14 => PivotItemKind.Blank,
                        _ => PivotItemKind.Subtotal,
                    }, (int)Math.Clamp(reused + (long)Math.Min(entries, 1000) - 1, 0, 1000)));
                    break;
                case BeginSXPIs:
                    pages.Fields = (int)Math.Min(records.Fields().U32(), SheetPivots.MaxPageFields);
                    break;
                case TableStyleClient when pivot is not null:
                    var client = records.Fields();
                    var flags = client.U16();
                    var range = pivot.Range;
                    return pivot with
                    {
                        StyleName = client.String(nullable: true),
                        Rows = rows,
                        Columns = columns,
                        RowFields = rowFields,
                        ColumnFields = columnFields,
                        // crwPage rows of page fields, down then over (ccolPage counts their columns of cells).
                        PageFields = SheetPivots.PageCells(range, pages.Fields, pages.Rows, (pages.Fields + Math.Max(1, pages.Rows) - 1) / Math.Max(1, pages.Rows), false),
                        LastColumn = (flags & 0x02) != 0,
                        RowStripes = (flags & 0x04) != 0,
                        ColumnStripes = (flags & 0x08) != 0,
                        RowHeaders = (flags & 0x10) != 0,
                        ColumnHeaders = (flags & 0x20) != 0,
                    };
            }
        }
        return null;
    }

    /// <summary>The notes of a comments part ([MS-XLSB] 2.1.7.8): authors, then each note's cell and rich text.</summary>
    private void ReadComments(string partPath, Worksheet sheet, Dictionary<(int Row, int Column), (bool Shown, SheetShape? Box)> vml)
    {
        using var stream = _package.OpenPart(partPath);
        if (stream is null)
            return;
        var authors = new List<string>();
        (int Row, int Column)? cell = null;
        var author = -1;
        var records = new Records(stream, partPath, this);
        while (records.Next() && sheet.Comments.Count < SheetComments.MaxComments)
        {
            switch (records.Type)
            {
                case CommentAuthor when authors.Count < SheetComments.MaxComments:
                    authors.Add(records.Fields().String() ?? "");
                    break;
                case BeginComment:
                    var begin = records.Fields();
                    author = begin.I32();
                    var (top, _, left, _) = (begin.U32(), begin.U32(), begin.U32(), begin.U32());
                    cell = top <= SheetPagination.MaxRow && left <= SheetPagination.MaxColumn ? ((int)top, (int)left) : null;
                    break;
                case CommentText when cell is { } at:
                    var text = records.Fields();
                    var (plain, runs) = RichText(ref text);
                    SheetComments.Add(sheet, at.Row, at.Column, plain, runs, vml, _whole ? SheetComments.Author(authors, author) : null);
                    cell = null;
                    break;
            }
        }
    }

    /// <summary>
    /// A chart sheet part ([MS-XLSB] 2.1.7.7): its margins, BrtCsPageSetup, header and footer, and the drawing that holds
    /// its chart (DrawingML XML, as in XLSX); custom views' page setups are skipped. Null without a chart ChartReader draws.
    /// </summary>
    private Worksheet? ReadChartSheet(string name, string partPath)
    {
        using var stream = _package.OpenPart(partPath);
        if (stream is null)
            return null;
        (uint Paper, uint Scale, int FirstPage, uint FitWidth, uint FitHeight, int Flags)? page = null;
        double[]? margins = null;
        SheetHeaderFooter? headerFooter = null;
        string? headerPictures = null;
        string? drawing = null;
        var custom = false;
        var records = new Records(stream, partPath, this);
        while (records.Next())
        {
            switch (records.Type)
            {
                case BeginUserCsView:
                    custom = true;
                    break;
                case EndUserCsView:
                    custom = false;
                    break;
                case Margins when !custom:
                    var fields = records.Fields();
                    margins = [fields.F64(), fields.F64(), fields.F64(), fields.F64(), fields.F64(), fields.F64()];
                    break;
                case CsPageSetup when !custom:
                    var setup = records.Fields();
                    var paper = setup.U32();
                    setup.Skip(12); // iRes, iVRes, iCopies
                    var firstPage = setup.I16();
                    var flags = setup.U16();
                    // fLandscape, fNoOrient and fUsePage where BrtPageSetup keeps them.
                    page = (paper, 100, firstPage, 1, 1, ((flags & 0x01) != 0 ? 0x02 : 0) | ((flags & 0x08) != 0 ? 0x40 : 0) | ((flags & 0x10) != 0 ? 0x80 : 0));
                    break;
                case BeginHeaderFooter when !custom:
                    headerFooter = ReadHeaderFooter(records.Fields());
                    break;
                case Drawing:
                    drawing = records.Fields().String(nullable: true);
                    break;
                case LegacyDrawingHF:
                    headerPictures = records.Fields().String(nullable: true);
                    break;
            }
        }
        if (_package.Target(partPath, drawing) is not { } drawingPart)
            return null;
        // BrtBeginCsView keeps no "sized with window" flag: a chart clearly smaller than the page keeps its size.
        return XlsxReader.ChartSheetOf(_package, drawingPart, name, PageSetupOf(page, margins, null, false, headerFooter, partPath, headerPictures),
            fillsPage: false, _theme?.Root, _charts);
    }

    /// <summary>What a BrtBeginWsView says after its flags: the cell in the corner and the zoom.</summary>
    private static SheetView Window(int flags, Fields fields)
    {
        var pageBreaks = fields.U32() != 0; // or the page layout: their zoom isn't the cells'
        var (row, column) = (fields.U32(), fields.U32());
        fields.U32(); // icvHdr
        var (zoom, normal) = (fields.U16(), fields.U16());
        return new SheetView
        {
            GridLines = (flags & 0x04) != 0,
            Headings = (flags & 0x08) != 0,
            Zeros = (flags & 0x10) != 0,
            TopLeft = row <= SheetPagination.MaxRow && column <= SheetPagination.MaxColumn ? ((int)row, (int)column) : default,
            Zoom = SheetView.ZoomOf(pageBreaks ? normal : zoom),
        };
    }

    /// <summary>A BrtSel after its pane: the active cell and the selected ranges.</summary>
    private static SheetView Selected(SheetView view, Fields fields)
    {
        var (row, column) = (fields.U32(), fields.U32());
        if (row > SheetPagination.MaxRow || column > SheetPagination.MaxColumn)
            return view;
        fields.U32(); // which of the ranges has it
        var ranges = new List<CellRange>();
        var count = fields.U32();
        for (var i = 0; i < count && count <= SheetView.MaxSelection && fields.Left >= 16; i++)
        {
            var (top, bottom, left, right) = (fields.U32(), fields.U32(), fields.U32(), fields.U32());
            if (top <= bottom && left <= right && bottom <= SheetPagination.MaxRow && right <= SheetPagination.MaxColumn)
                ranges.Add(new CellRange((int)top, (int)left, (int)bottom, (int)right));
        }
        return view with { ActiveCell = ((int)row, (int)column), Selection = ranges };
    }

    /// <summary>Whether cells of a format can be changed on a protected sheet.</summary>
    private bool IsUnlocked(uint format) => format < _cellFormats.Count && _cellFormats[(int)format].Style.Unlocked;

    /// <summary>A BrtSheetProtection: the password's verifier, whether the sheet is protected, and what it allows in the order of <see cref="SheetAllowed"/>.</summary>
    private static SheetProtection? ReadProtection(Fields fields, PasswordCheck? password)
    {
        var verifier = fields.U16();
        if (fields.U32() == 0)
            return null;
        var allowed = SheetAllowed.None;
        for (var i = 0; i < 15; i++)
        {
            if (fields.U32() != 0)
                allowed |= (SheetAllowed)(1 << i);
        }
        return new SheetProtection(allowed, password ?? PasswordCheck.OfVerifier(verifier));
    }

    /// <summary>An IsoPasswordData: a hash, its salt and the algorithm; null for no password.</summary>
    /// <param name="damaged">There is one, but not one that can be used.</param>
    private static PasswordCheck? ReadPassword(ref Fields fields, uint spins, out bool damaged)
    {
        static byte[]? Bytes(ref Fields fields)
        {
            var length = (int)Math.Min(fields.U32(), int.MaxValue);
            var bytes = fields.Bytes(length); // refuses more than the record has
            return length <= PasswordCheck.MaxBytes ? bytes.ToArray() : null;
        }
        var hash = Bytes(ref fields);
        var salt = Bytes(ref fields);
        var algorithm = fields.String(nullable: true);
        var check = PasswordCheck.OfSalted(algorithm, hash, salt, spins);
        damaged = check is null && hash is not { Length: 0 };
        return check;
    }

    /// <summary>A BrtRowHdr: the row's height, visibility and outline level; returns the row (or -1 for one beyond the sheet).</summary>
    private int ReadRow(Fields fields, Worksheet sheet, bool whole)
    {
        var row = fields.U32();
        var look = fields.U32();
        var height = fields.U16();
        fields.U8();
        var flags = fields.U8();
        if (row > SheetPagination.MaxRow)
            return -1;
        var r = (int)row;
        if (whole)
            sheet.RowOutline.Set(r, flags & 0x07, (flags & 0x08) != 0);
        if (whole && (flags & 0x40) != 0) // fGhostDirty: the row has a format
            sheet.LockRow(r, IsUnlocked(look));
        if ((flags & 0x10) != 0) // fDyZero
            sheet.HiddenRows.Add(r);
        // miyRw in twips: the custom height (fUnsynced), else the height Excel last fitted the row to.
        if (height is > 0 and <= 8192)
        {
            if ((flags & 0x20) != 0)
                sheet.RowHeights[r] = height / 20.0;
            else
                sheet.AutoRowHeights[r] = height / 20.0;
        }
        return r;
    }

    /// <param name="metadata">The cell's value metadata block, from 1; 0 for none.</param>
    private void ReadCell(int type, Fields fields, int row, Worksheet sheet, int metadata)
    {
        var column = fields.U32();
        var s = (int)(fields.U32() & 0xFFFFFF);
        if (column > SheetPagination.MaxColumn)
            return;
        var (style, format) = s < _cellFormats.Count ? _cellFormats[s] : (CellStyle.Default, "General");
        var cell = type switch
        {
            CellBlank => new SheetCell("", style),
            CellRk => Number(Rk(fields.U32()), style, format),
            CellReal or FmlaNum => Number(fields.F64(), style, format),
            CellError or FmlaError => new SheetCell(ErrorText(fields.U8()), style) { IsError = true },
            CellBool or FmlaBool => fields.U8() != 0
                ? new SheetCell("TRUE", style) { Value = 1, IsBoolean = true }
                : new SheetCell("FALSE", style) { Value = 0, IsBoolean = true },
            CellSt or FmlaString => new SheetCell(fields.String() ?? "", style),
            CellIsst => fields.U32() is var index && index < _sharedStrings.Count
                ? new SheetCell(_sharedStrings[(int)index].Text, style) { Runs = _sharedStrings[(int)index].Runs }
                : new SheetCell("", style),
            _ => RichCell(ref fields, style),
        };
        var text = cell.Text;
        cell = _cellPictures?.Apply(metadata, null, cell) ?? cell;
        // A height Excel stored without marking it as set: nothing would measure it again for a picture.
        if (cell.Picture is not null && sheet.AutoRowHeights.TryGetValue(row, out var stored))
            sheet.RowHeights[row] = stored;
        if (cell.HasContent || _whole && style.Unlocked != sheet.IsUnlocked(row, (int)column))
            sheet.Set(row, (int)column, cell);
        if (_whole && cell.Picture is null && type is FmlaNum or FmlaString or FmlaBool or FmlaError)
            ReadFormula(ref fields, row, (int)column, sheet, style);
        // Text of no characters: what a formula gives for "nothing".
        if (cell is { Text.Length: 0, Picture: null } && text.Length == 0)
            sheet.EmptyTexts.Add((row, (int)column));
    }

    /// <summary>The cell the last formula that points to a shared one points to; the shared formula's record follows the first of them.</summary>
    private (int Row, int Column)? _shared;

    /// <summary>The sheet's shared formulas by the cell the others point to (null for one that can't be put into words), and the cells that point to one.</summary>
    private readonly Dictionary<(int Row, int Column), SheetFormula?> _sharedFormulas = [];
    private readonly List<((int Row, int Column) Cell, (int Row, int Column) Shared, CellStyle Style)> _sharing = [];

    /// <summary>A formula cell's formula, after its value.</summary>
    private void ReadFormula(ref Fields fields, int row, int column, Worksheet sheet, CellStyle style)
    {
        string? text = null;
        if (fields.Left >= 6)
        {
            fields.U16(); // flags
            var length = fields.U32();
            if (length <= fields.Left)
            {
                var rgce = fields.Bytes((int)length).ToArray();
                if (rgce.Length == 5 && rgce[0] == 0x01 && fields.Left >= 8) // PtgExp: the row, and the column after the formula
                {
                    fields.U32();
                    _shared = ((int)Math.Min(BitConverter.ToUInt32(rgce, 1), int.MaxValue), (int)Math.Min(fields.U32(), int.MaxValue));
                    _sharing.Add(((row, column), _shared.Value, style));
                    return;
                }
                text = FormulaText(rgce, (row, column), cells: true);
            }
        }
        SheetFormulas.Add(_book, sheet, row, column, text is null ? null : new SheetFormula(text, row, column), style);
    }

    /// <summary>Gives the cells that share formulas theirs, once the sheet is read.</summary>
    private void ShareFormulas(Worksheet sheet)
    {
        foreach (var (cell, shared, style) in _sharing)
            SheetFormulas.Add(_book, sheet, cell.Row, cell.Column, _sharedFormulas.GetValueOrDefault(shared), style);
        _sharing.Clear();
        _sharedFormulas.Clear();
        _shared = null;
    }

    private SheetCell RichCell(ref Fields fields, CellStyle style)
    {
        var (text, runs) = RichText(ref fields);
        return new SheetCell(text, style) { Runs = runs };
    }

    /// <summary>An RkNumber: the high 30 bits of a double or a 30-bit integer, perhaps × 100.</summary>
    internal static double Rk(uint raw)
    {
        var value = (raw & 0x02) != 0 ? (int)raw >> 2 : BitConverter.Int64BitsToDouble((long)(raw & 0xFFFFFFFC) << 32);
        return (raw & 0x01) != 0 ? value / 100 : value;
    }

    /// <param name="value">The stored number, in the workbook's own date system.</param>
    private SheetCell Number(double value, CellStyle style, string format) => !double.IsFinite(value)
        ? new SheetCell("#NUM!", style) { IsError = true }
        : new SheetCell(_formatter.Format(value, format), style, IsNumber: true)
        {
            Value = _date1904 && _formatter.IsDate(format) ? value + Date1904Offset : value,
            NumberFormat = NumberFormatter.IsGeneral(format) ? null : format,
        };

    private static string ErrorText(byte code) => code switch
    {
        0x00 => "#NULL!",
        0x07 => "#DIV/0!",
        0x0F => "#VALUE!",
        0x17 => "#REF!",
        0x1D => "#NAME?",
        0x24 => "#NUM!",
        0x2A => "#N/A",
        _ => "#GETTING_DATA",
    };

    /// <summary>A BrtWsFmtInfo: the default column width (or Excel's base width) and the default row height.</summary>
    private void ReadFormatInfo(Fields fields, Worksheet sheet)
    {
        var width = fields.U32();
        var baseWidth = fields.U16();
        var height = fields.U16();
        if (width != 0xFFFFFFFF && width / 256.0 <= 255)
        {
            sheet.DefaultColumnWidth = width / 256.0;
            sheet.HasDefaultColumnWidth = true;
        }
        else if (width == 0xFFFFFFFF && baseWidth <= 255)
        {
            sheet.BaseColumnWidth = baseWidth;
        }
        if (height is > 0 and <= 8190)
            sheet.DefaultRowHeight = height / 20.0;
        if (_whole && fields.Left > 0 && (fields.U8() & 0x02) != 0)
            _book.LeaveOut(SheetView.Part); // every row the file doesn't list is hidden
    }

    /// <summary>A BrtColInfo: the width (in characters × 256) and visibility of a range of columns.</summary>
    private void ReadColumns(Fields fields, Worksheet sheet)
    {
        var first = fields.U32();
        var last = Math.Min(fields.U32(), (uint)SheetPagination.MaxColumn);
        var width = Math.Min(fields.U32(), 65535) / 256.0; // Excel's widest column is 255 characters
        var unlocked = IsUnlocked(fields.U32());
        var flags = fields.U16();
        var hidden = (flags & 0x01) != 0 || width == 0;
        if (first > last)
            return;
        if ((_columnEntries += (int)(last - first + 1)) > MaxColumnEntries)
            throw DocumentLimits.Exceeded("The workbook sets more than 4,000,000 column widths.");
        for (var c = (int)first; c <= last; c++)
        {
            sheet.ColumnWidths[c] = width;
            if (hidden)
                sheet.HiddenColumns.Add(c);
            if (unlocked)
                sheet.UnlockedColumns.Add(c);
            if (_whole)
                sheet.ColumnOutline.Set(c, flags >> 8 & 0x07, (flags & 0x1000) != 0 && c == (sheet.ColumnOutline.SummaryBefore ? (int)last : (int)first));
        }
    }

    private static SheetHeaderFooter ReadHeaderFooter(Fields fields)
    {
        var flags = fields.U16();
        return new SheetHeaderFooter
        {
            OddHeader = fields.String(nullable: true),
            OddFooter = fields.String(nullable: true),
            EvenHeader = fields.String(nullable: true),
            EvenFooter = fields.String(nullable: true),
            FirstHeader = fields.String(nullable: true),
            FirstFooter = fields.String(nullable: true),
            DifferentOddEven = (flags & 0x01) != 0,
            DifferentFirst = (flags & 0x02) != 0,
            ScaleWithDocument = (flags & 0x04) != 0,
            AlignWithMargins = (flags & 0x08) != 0,
        };
    }

    /// <summary>The page setup the way the XLSX reader makes it from pageSetup, pageMargins, printOptions and headerFooter.</summary>
    private SheetPageSetup PageSetupOf((uint Paper, uint Scale, int FirstPage, uint FitWidth, uint FitHeight, int Flags)? page, double[]? margins,
        int? options, bool fitToPage, SheetHeaderFooter? headerFooter, string partPath, string? headerPictures)
    {
        var setup = page is null ? SheetPageSetup.ForRegion() : new SheetPageSetup { PaperWidth = Sheets.Paper.Letter.Width, PaperHeight = Sheets.Paper.Letter.Height };
        if (page is { } p)
        {
            if (p.Paper <= int.MaxValue && Sheets.Paper.FromCode((int)p.Paper) is { } paper)
                setup = setup with { PaperWidth = paper.Width, PaperHeight = paper.Height };
            setup = setup with
            {
                // fNoOrient leaves the orientation to the printer.
                Landscape = (p.Flags & 0x02) != 0 && (p.Flags & 0x40) == 0,
                Scale = p.Scale is >= 10 and <= 400 ? (int)p.Scale : 100,
                FitWidth = p.FitWidth <= 32767 ? (int)p.FitWidth : 1,
                FitHeight = p.FitHeight <= 32767 ? (int)p.FitHeight : 1,
                OverThenDown = (p.Flags & 0x01) != 0,
                FirstPageNumber = (p.Flags & 0x80) != 0 && p.FirstPage is >= -32768 and <= 32767 ? p.FirstPage : null,
                // fNotes prints the notes, fEndNotes after the sheet rather than as displayed.
                Comments = (p.Flags & 0x20) == 0 ? SheetCommentsPrint.None : (p.Flags & 0x100) != 0 ? SheetCommentsPrint.AtEnd : SheetCommentsPrint.AsDisplayed,
            };
        }
        setup = setup with { FitToPage = fitToPage };
        if (margins is not null)
        {
            double Margin(double inches, double fallback) => double.IsFinite(inches) && inches is >= 0 and <= 50 ? inches * 72 : fallback;
            setup = setup with
            {
                LeftMargin = Margin(margins[0], setup.LeftMargin),
                RightMargin = Margin(margins[1], setup.RightMargin),
                TopMargin = Margin(margins[2], setup.TopMargin),
                BottomMargin = Margin(margins[3], setup.BottomMargin),
                HeaderMargin = Margin(margins[4], setup.HeaderMargin),
                FooterMargin = Margin(margins[5], setup.FooterMargin),
            };
        }
        if (options is { } o)
        {
            setup = setup with
            {
                CenterHorizontally = (o & 0x01) != 0,
                CenterVertically = (o & 0x02) != 0,
                PrintHeadings = (o & 0x04) != 0,
                PrintGridLines = (o & 0x08) != 0,
            };
        }
        if (headerFooter is not null)
        {
            setup = setup with
            {
                HeaderFooter = headerFooter with
                {
                    Pictures = _package.Target(partPath, headerPictures) is { } vml ? XlsxReader.HeaderPictures(_package, vml) : [],
                },
            };
        }
        return setup;
    }

    // ───────────────────────── Records ─────────────────────────

    /// <summary>Counts a record against what one workbook may hold (as many as the XML elements an XLSX may).</summary>
    private void Count()
    {
        if (++_records > _limits.MaxXmlElements)
            throw DocumentLimits.Exceeded($"The workbook has more than {DocumentLimits.Count(_limits.MaxXmlElements)} records.");
    }

    /// <summary>The records of one part, read one after the other.</summary>
    private sealed class Records(Stream stream, string part, XlsbReader reader)
    {
        private readonly BufferedStream _stream = new(stream, 64 * 1024);
        private byte[] _data = new byte[256];
        private int _length;
        private bool _tooLarge;

        public int Type { get; private set; }

        /// <summary>Moves to the next record; false at the end of the part.</summary>
        public bool Next()
        {
            var low = _stream.ReadByte();
            if (low < 0)
                return false;
            var type = low & 0x7F;
            if ((low & 0x80) != 0)
                type |= (Byte() & 0x7F) << 7;
            var size = 0;
            for (var i = 0; i < 4; i++)
            {
                var b = Byte();
                size |= (b & 0x7F) << (7 * i);
                if ((b & 0x80) == 0 || i == 3)
                    break;
            }
            reader.Count();
            Type = type;
            _tooLarge = size > MaxRecordBytes;
            if (_tooLarge)
            {
                // Kept out of memory: only records the reader skips may be this large.
                Skip(size);
                _length = 0;
                return true;
            }
            if (_data.Length < size)
                _data = new byte[Math.Max(size, _data.Length * 2)];
            if (_stream.ReadAtLeast(_data.AsSpan(0, size), size, throwOnEndOfStream: false) != size)
                throw Damaged();
            _length = size;
            return true;
        }

        /// <summary>The fields of the current record.</summary>
        public Fields Fields() => _tooLarge
            ? throw DocumentLimits.TooLarge($"A record of {part} holds more than {DocumentLimits.Megabytes(MaxRecordBytes)}.")
            : new Fields(_data.AsSpan(0, _length), part);

        private int Byte()
        {
            var b = _stream.ReadByte();
            return b < 0 ? throw Damaged() : b;
        }

        private void Skip(int count)
        {
            Span<byte> buffer = stackalloc byte[4096];
            while (count > 0)
            {
                var read = _stream.Read(buffer[..Math.Min(count, buffer.Length)]);
                if (read <= 0)
                    throw Damaged();
                count -= read;
            }
        }

        private InvalidDataException Damaged() => new($"The part {part} of the workbook ends inside a record. The file may be damaged.");
    }

    /// <summary>The fields of one record, read in order; reading past its end is damage.</summary>
    private ref struct Fields(ReadOnlySpan<byte> data, string part)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at;

        public readonly int Left => _data.Length - _at;

        public byte U8() => Take(1)[0];

        public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

        public short I16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));

        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

        public double F64() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));

        public void Skip(int count) => Take(count);

        public ReadOnlySpan<byte> Bytes(int count) => Take(count);

        /// <summary>An XLWideString (or, <paramref name="nullable"/>, an XLNullableWideString whose 0xFFFFFFFF length is null).</summary>
        public string? String(bool nullable = false)
        {
            var count = U32();
            if (nullable && count == 0xFFFFFFFF)
                return null;
            if (count > Left / 2)
                throw Damaged();
            return Encoding.Unicode.GetString(Take((int)count * 2));
        }

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > Left)
                throw Damaged();
            var span = _data.Slice(_at, count);
            _at += count;
            return span;
        }

        private readonly InvalidDataException Damaged() => new($"A record of {part} in the workbook is shorter than its fields. The file may be damaged.");
    }
}
