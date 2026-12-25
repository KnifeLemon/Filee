// An Excel workbook of the BIFF kind (.xls, .xlt) read from its records in one walk through the stream: XlsCells takes
// the cells, and the rest is read here: column widths (COLINFO) and row heights with their "custom" flag (ROW), the cell
// formats (FONT, XF with XFEXT, PALETTE and Theme in the workbook globals: XlsColors), the names conditional formats
// use, and printing (SETUP, the margin records, HCENTER / VCENTER, PRINTGRIDLINES / PRINTHEADERS, HEADER / FOOTER, page
// breaks, WSBOOL's fit to page, the Print_Area and Print_Titles names, DEFCOLWIDTH / STANDARDWIDTH / DEFAULTROWHEIGHT,
// WINDOW2's right-to-left flag and frozen panes with PANE).
// Fonts, fills, borders, headers and names are read from BIFF8 (Excel 97–2003); older files get alignment, widths,
// heights and the page setup. Conditional formats: BiffConditionalFormats; filters and data validations, for
// another spreadsheet: XlsSheetData.
// Pictures and shapes (BIFF8): XlsDrawings, from MSODRAWINGGROUP, MSODRAWING, OBJ and TXO.
// Charts (BIFF8): an embedded chart's substream follows its OBJ record inside the worksheet's, placed by the
// OfficeArt client anchor of the MSODRAWING before it; a chart sheet is a substream of its own. BiffChartReader reads
// both; the workbook's charts count against one ChartBudget.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Charts;

namespace Filee.Engines.Office.Sheets;

internal static class XlsLayout
{
    /// <summary>What the BIFF records say about the workbook.</summary>
    public sealed class Book
    {
        /// <summary>Cell formats by XF index.</summary>
        public List<CellStyle> Styles { get; } = [];

        /// <summary>What locks the workbook, for another spreadsheet.</summary>
        public BookProtection? Protection { get; set; }

        public string? DefaultFontName { get; set; }
        public double? DefaultFontSize { get; set; }

        /// <summary>What <see cref="Workbook.KeepsFormulas"/> says.</summary>
        public bool KeepsFormulas { get; set; } = true;

        /// <summary>Worksheets in workbook order (chart, macro and module sheets left out).</summary>
        public List<Sheet> Sheets { get; } = [];

        /// <summary>Chart sheets in workbook order.</summary>
        public List<ChartSheet> ChartSheets { get; } = [];

        /// <summary>The workbook's own defined names and the formulas they stand for (a sheet's are in its content).</summary>
        public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Those of <see cref="Names"/> that nobody sees, and what the workbook has that isn't read, by the names <see cref="Workbook.LeaveOut"/> counts it under; for another spreadsheet.</summary>
        public HashSet<string> HiddenNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> NotRead { get; } = [];

        /// <summary>Reads the cells of a hidden sheet; null when only the layout was asked for.</summary>
        public Func<(string Name, int Offset), Worksheet>? ReadHidden { get; set; }
    }

    /// <summary>
    /// A chart sheet: how many worksheets come before it, whether it shows, its name, page setup and chart (null when
    /// BiffChartReader doesn't draw it).
    /// </summary>
    public sealed record ChartSheet(int WorksheetsBefore, bool Visible, string Name, Sheet Layout, Chart? Chart);

    /// <summary>Columns, rows, cell formats and the page setup of one worksheet.</summary>
    public sealed class Sheet
    {
        /// <summary>Width in characters (as XLSX stores it) and hidden flag, by 0-based column.</summary>
        public Dictionary<int, (double Width, bool Hidden)> Columns { get; } = [];

        /// <summary>Height in points, whether it is a custom height, and hidden flag, by 0-based row.</summary>
        public Dictionary<int, (double Points, bool Custom, bool Hidden)> Rows { get; } = [];

        /// <summary>The sheet's name and its cells; null when only the layout was asked for or the sheet is hidden.</summary>
        public Worksheet? Content { get; set; }

        public SheetPageSetup PageSetup { get; set; } = new();
        public List<CellRange> PrintArea { get; } = [];
        public (int First, int Last)? TitleRows { get; set; }
        public (int First, int Last)? TitleColumns { get; set; }
        public SortedSet<int> RowBreaks { get; } = [];
        public SortedSet<int> ColumnBreaks { get; } = [];
        public double? DefaultRowHeight { get; set; }
        public double? DefaultColumnWidth { get; set; }
        public int? BaseColumnWidth { get; set; }
        public bool RightToLeft { get; set; }

        /// <summary>Rows frozen at the top (WINDOW2 frozen panes, PANE's split row); 0 for none.</summary>
        public int FrozenRows { get; set; }

        /// <summary>The window, the tab's colour and the outline, for another spreadsheet.</summary>
        public SheetView View { get; set; } = SheetView.Default;
        public string? TabColor { get; set; }
        public SheetOutline RowOutline { get; } = new();
        public SheetOutline ColumnOutline { get; } = new();

        /// <summary>The sheet the workbook opens with (WINDOW1 itabCur).</summary>
        public bool Active { get; set; }

        /// <summary>The sheet shows (BOUNDSHEET hsState visible).</summary>
        public bool Visible { get; set; } = true;

        /// <summary>BOUNDSHEET hsState 2: hidden from Excel's menus too.</summary>
        public bool VeryHidden { get; set; }

        /// <summary>The name and place of a hidden sheet, for <see cref="Book.ReadHidden"/>.</summary>
        public (string Name, int Offset)? Hidden { get; set; }

        /// <summary>The conditional formats (BiffConditionalFormats; BIFF8 only).</summary>
        public List<ConditionalFormat> ConditionalFormats { get; } = [];

        /// <summary>The pictures and shapes, and the embedded charts BiffChartReader draws, from back to front. Offsets are shares of their column's and row's size; adjust values are the file's.</summary>
        public List<(SheetDrawing Drawing, IReadOnlyDictionary<int, int>? Adjust)> Drawings { get; } = [];

        /// <summary>The hyperlinks (HLINK records) with their tooltips, for another spreadsheet.</summary>
        public List<(CellRange Range, string? Address, string? Location, string? Tooltip)> Links { get; } = [];

        /// <summary>The cells' formulas, for another spreadsheet.</summary>
        public List<(int Row, int Column, SheetFormula? Formula, CellStyle Style)> Formulas { get; set; } = [];

        /// <summary>The notes on cells, for another spreadsheet, and how many of an older file weren't read.</summary>
        public List<SheetComment> Notes { get; } = [];
        public int LostNotes { get; set; }

        /// <summary>What is on the sheet and isn't read, by the names <see cref="Workbook.LeaveOut"/> counts it under; for another spreadsheet.</summary>
        public Dictionary<string, int> NotRead { get; } = [];

        /// <summary>What locks the sheet, for another spreadsheet.</summary>
        public SheetProtection? Protection { get; set; }

        /// <summary>The columns of the sheet's filter with their criteria and the filter's range, and the data validations (null for ones that couldn't be read), for another spreadsheet.</summary>
        public List<FilterColumn> FilterColumns { get; } = [];
        public CellRange? FilterRange { get; set; }
        public bool HasFilter { get; set; }
        public List<SheetValidation?> Validations { get; } = [];

        /// <summary>The workbook works out circular formulas (each sheet says so).</summary>
        public bool Iterates { get; set; }

        /// <summary>The first object the sheet printer doesn't draw (form controls, metafiles, ..., charts not read), or null.</summary>
        public string? FirstObject { get; set; }
    }

    private const int MaxColumn = 16_383;

    /// <summary>Records one theme runs over at most (each holds up to 8 KB; Office's own themes take one or two).</summary>
    private const int MaxThemeRecords = 1000;

    /// <summary>
    /// The first object of a visible sheet the sheet printer doesn't draw (what XlsDrawings names, objects of older files,
    /// charts BiffChartReader doesn't read; comments aside, which print only when the page setup says so), or a visible
    /// chart sheet whose chart isn't read; null when there is none or the file can't be read.
    /// </summary>
    /// <exception cref="Core.Conversion.ConversionRefusedException">A chart has more series or points than Filee draws.</exception>
    public static string? FirstObject(string path)
    {
        Book book;
        try
        {
            book = Read(XlsFile.Open(path), null);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
        if (book.ChartSheets.Any(c => c.Visible && c.Chart is null))
            return "charts";
        return book.Sheets.Where(s => s.Visible).Select(s => s.FirstObject).FirstOrDefault(o => o is not null);
    }

    // ───────────────────────── BIFF records ─────────────────────────

    private sealed record FontRecord(double Size, bool Bold, bool Italic, bool Strike, int Underline, int Script, int Color, string Name);

    /// <summary>Reads the workbook's layout and, into <paramref name="cells"/>, the cells of its visible sheets.</summary>
    /// <param name="cells">Takes the cells; null to read the layout only.</param>
    /// <param name="whole">Hidden sheets are read like the others, not only named in <see cref="Sheet.Hidden"/>.</param>
    /// <exception cref="Core.Conversion.ConversionRefusedException">The workbook has more cells, text or chart points than Filee reads.</exception>
    public static Book Read(XlsFile file, XlsCells? cells, bool whole = false)
    {
        var book = new Book();
        var (lockedStructure, lockedWindows, verifier) = (false, false, (ushort)0);
        var offsets = new List<int>();
        var sheetIndexes = new Dictionary<int, int>(); // BOUNDSHEET position (all sheets) → worksheet index
        var fonts = new List<FontRecord>();
        var xfs = new List<byte[]>();
        var palette = (string[])XlsPalette.Default.Clone();
        var names = new List<(int Sheet, int Kind, byte[] Formula)>();
        var formats = new Dictionary<int, string>();
        var chartSheets = new List<(int Offset, int WorksheetsBefore, bool Visible, string Name)>();
        var visible = new List<bool>();
        var veryHidden = new HashSet<int>();
        var worksheetNames = new List<string>();
        var date1904 = false;
        uint? themeVersion = null;
        var theme = new List<byte[]>();
        var themeContinues = false;
        using var pictures = new MemoryStream(); // MSODRAWINGGROUP
        var picturesContinue = false;
        int? extendedXfs = null;
        var extensions = new List<byte[]>();
        var defined = new List<(string Name, int Sheet, byte[] Formula, bool Hidden)>(); // every name in order, a built-in one without its text
        var links = new List<bool>(); // SUPBOOK: whether it is this workbook
        var references = new List<(int Link, int First, int Last)>(); // EXTERNSHEET: BOUNDSHEET positions
        var biff8 = file.Version == 8;
        int? active = null;
        var position = 0;
        if (whole && file.HasRevisions)
            book.NotRead[SheetLosses.HistoryPart] = 1;
        foreach (var record in file.Records(0))
        {
            cells?.Global(record);
            if (themeContinues && record.Id is XlsFile.Continue or 0x087F) // CONTINUEFRT12
            {
                if (theme.Count < MaxThemeRecords)
                    theme.Add(record.Data[(record.Id == 0x087F ? Math.Min(12, record.Data.Length) : 0)..].ToArray());
                continue;
            }
            themeContinues = false;
            // Its data goes on in CONTINUE records, or in more of its own.
            picturesContinue = biff8 && (record.Id == 0x00EB || picturesContinue && record.Id == XlsFile.Continue);
            if (picturesContinue)
            {
                pictures.Write(record.Data);
                continue;
            }
            if (record.Id is 0x00FC or XlsFile.Continue)
                continue; // the shared strings, by far the most of the globals: XlsCells' alone
            var data = record.Data.ToArray();
            switch (record.Id)
            {
                case 0x0085 when data.Length >= 6: // BOUNDSHEET
                    if (data[5] == 0)
                    {
                        sheetIndexes[position] = offsets.Count;
                        if ((data[4] & 0x03) == 2)
                            veryHidden.Add(offsets.Count);
                        offsets.Add(BinaryPrimitives.ReadInt32LittleEndian(data));
                        visible.Add((data[4] & 0x03) is 0 or 3);
                        worksheetNames.Add(cells?.Name(record, 6) ?? "");
                    }
                    else if (data[5] == 0x02)
                    {
                        chartSheets.Add((BinaryPrimitives.ReadInt32LittleEndian(data), offsets.Count, (data[4] & 0x03) is 0 or 3, biff8 ? ShortString(data, 6) : ""));
                    }
                    else if (whole)
                    {
                        book.NotRead[SpreadsheetConverter.MacrosPart] = 1; // a sheet of macros, or a module
                    }
                    position++;
                    break;
                case 0x041E when biff8 && data.Length >= 5: // FORMAT
                    formats[BinaryPrimitives.ReadUInt16LittleEndian(data)] = LongString(data, 2);
                    break;
                case 0x003D when whole && active is null && data.Length >= 12: // WINDOW1
                    active = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
                    break;
                case 0x0022 when data.Length >= 2: // DATE1904
                    date1904 = BinaryPrimitives.ReadUInt16LittleEndian(data) == 1;
                    book.KeepsFormulas &= !date1904;
                    break;
                case 0x000E when data.Length >= 2: // CALCPRECISION
                    book.KeepsFormulas &= BinaryPrimitives.ReadUInt16LittleEndian(data) != 0;
                    break;
                case 0x0031 when biff8 && data.Length >= 16: // FONT
                    fonts.Add(new FontRecord(BinaryPrimitives.ReadUInt16LittleEndian(data) / 20.0,
                        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)) >= 600,
                        (data[2] & 0x02) != 0, (data[2] & 0x08) != 0, data[10], BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8)),
                        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)), ShortString(data, 14)));
                    break;
                case 0x00E0 when biff8 && data.Length >= 20: // XF
                    xfs.Add(data);
                    break;
                case 0x0896 when biff8 && data.Length >= 16: // Theme: an FrtHeader, the version, the package
                    themeVersion = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));
                    theme = [data[16..]];
                    themeContinues = true;
                    break;
                case 0x087C when data.Length >= 20: // XFCRC
                    extendedXfs = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14));
                    break;
                case 0x087D when biff8 && data.Length >= 20: // XFEXT
                    extensions.Add(data);
                    break;
                case 0x0092 when data.Length >= 2: // PALETTE
                    var count = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data), (data.Length - 2) / 4);
                    for (var i = 0; i < count && i < palette.Length; i++)
                        palette[i] = $"#{data[2 + i * 4]:X2}{data[3 + i * 4]:X2}{data[4 + i * 4]:X2}";
                    break;
                case 0x0018 when biff8 && data.Length >= 15: // NAME
                    {
                        var formulaLength = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
                        var sheet = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
                        var wide = (data[14] & 0x01) != 0;
                        var start = 15 + data[3] * (wide ? 2 : 1);
                        var formula = start + formulaLength <= data.Length ? data.AsSpan(start, formulaLength).ToArray() : [];
                        var builtIn = (data[0] & 0x20) != 0;
                        if (builtIn && data[3] == 1 && sheet > 0 && start <= data.Length)
                            names.Add((sheet - 1, data[15], formula));
                        defined.Add((builtIn || start > data.Length ? "" : (wide ? Encoding.Unicode : Encoding.Latin1).GetString(data.AsSpan(15, start - 15)), sheet - 1, formula, (data[0] & 0x01) != 0));
                    }
                    break;
                case 0x00D3 when whole: // ObProj: the workbook has a macro project
                    book.NotRead[SpreadsheetConverter.MacrosPart] = 1;
                    break;
                case 0x01BD when whole: // ObNoMacros: without a macro in it
                    book.NotRead.Remove(SpreadsheetConverter.MacrosPart);
                    break;
                case 0x0012 or 0x0019 when whole && data.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(data) != 0: // Protect, WinProtect
                    (lockedStructure, lockedWindows) = (lockedStructure || record.Id == 0x0012, lockedWindows || record.Id == 0x0019);
                    break;
                case 0x0013 when whole && data.Length >= 2: // Password
                    verifier = BinaryPrimitives.ReadUInt16LittleEndian(data);
                    break;
                case 0x0876 when whole: // DConn
                    book.NotRead[SheetLosses.ConnectionsPart] = 1;
                    break;
                case 0x01A9 when whole: // UserBView
                    book.NotRead[SheetLosses.ScenariosPart] = 1;
                    break;
                case 0x0086 when whole: // WriteProtect: a password to write the file
                case 0x005B when whole && data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data) != 0: // FileSharing: opens to read only, or the password's verifier
                    book.NotRead[SpreadsheetConverter.ProtectionPart] = 1;
                    break;
                case 0x01AE when biff8: // SUPBOOK
                    links.Add(data.Length >= 4 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)) == 0x0401);
                    if (whole && data.Length >= 4 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)) is not (0x0401 or 0x3A01)) // neither this workbook nor add-in functions
                        book.NotRead[SheetLosses.ExternalPart] = 1;
                    break;
                case 0x0017 when biff8: // EXTERNSHEET
                    for (var i = 2; i + 6 <= data.Length; i += 6)
                    {
                        references.Add((BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i)), BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(i + 2)),
                            BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(i + 4))));
                    }
                    break;
            }
        }

        string? Color(int index) => index switch
        {
            < 8 => XlsPalette.Default[index],
            < 64 => palette[index - 8],
            _ => null, // system colours and "automatic"
        };
        var colors = new XlsColors(Color, themeVersion, [.. theme.SelectMany(part => part)]);
        // Font 4 doesn't exist in BIFF: indexes above it are one lower in the list.
        FontRecord? Font(int index) => (index >= 4 ? index - 1 : index) is var i && i >= 0 && i < fonts.Count ? fonts[i] : null;
        CellRun? RunFont(int index) => Font(index) is not { } font ? null : new CellRun("")
        {
            Bold = font.Bold,
            Italic = font.Italic,
            Underline = font.Underline != 0,
            Strike = font.Strike,
            FontSize = font.Size is > 0 and <= 409 ? font.Size : null,
            FontName = font.Name.Length > 0 ? font.Name : null,
            Color = Color(font.Color),
            Script = font.Script switch { 1 => 1, 2 => -1, _ => 0 },
        };
        if (whole && cells is not null)
            cells.RunFont = RunFont;
        var drawings = biff8 ? new XlsDrawings(pictures.ToArray(), RunFont, Color, whole) : null;
        if (lockedStructure || lockedWindows)
            book.Protection = new BookProtection(lockedStructure, lockedWindows, PasswordCheck.OfVerifier(verifier));
        // The sheets formulas refer to by index, and names by number from 1.
        string? SheetOf(int index) => index < references.Count && references[index] is var (link, first, last) && link < links.Count && links[link] && first == last
            && sheetIndexes.TryGetValue(first, out var at) && worksheetNames[at] is { Length: > 0 } sheetName ? sheetName : null;
        string? NameOf(uint number) => number >= 1 && number <= defined.Count && defined[(int)number - 1].Name is { Length: > 0 } other ? other : null;
        if (whole && cells is not null)
            cells.FormulaWords = (tokens, extra, origin) => new FormulaTokens(true, origin, SheetOf, NameOf, cells: true).Text(tokens, extra);
        if (Font(0) is { } normal)
        {
            book.DefaultFontName = normal.Name.Length > 0 ? normal.Name : null;
            book.DefaultFontSize = normal.Size is > 0 and <= 409 ? normal.Size : null;
        }
        foreach (var xf in xfs)
            book.Styles.Add(Style(xf, Font(BinaryPrimitives.ReadUInt16LittleEndian(xf)), Color, whole));
        // A program that doesn't know XFEXT keeps the records but not their formats: XFCRC tells. shortcut: by the
        // number of XF records; its checksum of them would also tell formats changed in place.
        if (extendedXfs is null || extendedXfs == xfs.Count)
        {
            foreach (var extension in extensions)
            {
                var xf = BinaryPrimitives.ReadUInt16LittleEndian(extension.AsSpan(14));
                if (xf < book.Styles.Count)
                    book.Styles[xf] = colors.Extended(book.Styles[xf], extension.AsSpan(20), BinaryPrimitives.ReadUInt16LittleEndian(extension.AsSpan(18)));
            }
        }
        if (!biff8 && cells is not null)
            book.Styles.AddRange(cells.AlignmentStyles);

        // Charts are read from BIFF8 only (BIFF5's chart records differ).
        string? Format(int id) => formats.TryGetValue(id, out var code) ? code : NumberFormatter.Standard(id);
        var charts = !biff8 ? null : new ChartRecords(new BiffChartBook
        {
            Font = index => Font(index) is { } font ? new BiffFont(font.Name, font.Size, font.Bold, font.Italic, font.Color) : null,
            FontCount = fonts.Count,
            Color = icv => icv switch { 0x40 or 0x4D or 0x4F => "#000000", 0x41 or 0x4E => "#FFFFFF", _ => Color(icv) },
            Format = id => Format(id) is { } code && !NumberFormatter.IsGeneral(code) ? code : null,
            CellFormat = xf => xf >= 0 && xf < xfs.Count && Format(BinaryPrimitives.ReadUInt16LittleEndian(xfs[xf].AsSpan(2))) is { } code
                && !NumberFormatter.IsGeneral(code) ? code : null,
            Date1904 = date1904,
            Formula = whole ? tokens => new FormulaTokens(true, default, SheetOf, NameOf).Text(tokens) : null,
        });

        if (file.IsSheet)
        {
            // The whole file is one sheet, without a name.
            offsets = [0];
            visible = [true];
            worksheetNames = [""];
        }
        for (var i = 0; i < offsets.Count; i++)
        {
            if (visible[i] && (offsets[i] < 0 || offsets[i] >= file.Stream.Length))
                throw new InvalidDataException("The Excel 97–2003 workbook could not be read: it ends before its sheets.");
            var reads = visible[i] || whole && offsets[i] >= 0 && offsets[i] < file.Stream.Length;
            var content = reads && cells is not null ? new Worksheet(worksheetNames[i].Length > 0 ? worksheetNames[i] : "Sheet") : null;
            if (content is not null)
                cells!.Begin(content, book.Styles);
            var sheet = reads ? ReadSheet(file, offsets[i], charts, content is null ? null : cells, Color, drawings) : new Sheet();
            if (!reads && cells is not null && offsets[i] >= 0 && offsets[i] < file.Stream.Length)
                sheet.Hidden = (worksheetNames[i], offsets[i]);
            if (whole && content is not null)
                sheet.Formulas = cells!.TakeFormulas();
            sheet.Visible = visible[i];
            sheet.Active = active is { } tab && sheetIndexes.TryGetValue(tab, out var opens) && opens == i;
            sheet.VeryHidden = veryHidden.Contains(i);
            sheet.Content = content;
            if (biff8 && reads)
            {
                sheet.ConditionalFormats.AddRange(new BiffConditionalFormats(colors, Format, number => number >= 1 && number <= defined.Count && defined[(int)number - 1].Name is { Length: > 0 } name ? name : null).Read(
                    file.Records(offsets[i]).Where(r => BiffConditionalFormats.Takes(r.Id)).Select(r => (r.Id, r.Data.ToArray()))));
            }
            book.Sheets.Add(sheet);
        }
        if (cells is not null)
        {
            book.ReadHidden = hidden =>
            {
                var content = new Worksheet(hidden.Name);
                cells.Begin(content, book.Styles);
                ReadSheet(file, hidden.Offset, null, cells);
                return content;
            };
            // Names of cells, for the formulas of conditional formats.
            var words = new FormulaTokens(true, default, SheetOf, NameOf, cells: whole);
            foreach (var (name, sheet, formula, hides) in defined.Where(d => d.Name.Length > 0 && (whole || d.Formula.Length > 0)))
            {
                if (words.Text(formula) is not { Length: > 0 } text)
                {
                    if (whole && !hides && !SheetNames.IsOwn(name))
                        book.NotRead[SheetNames.Part] = book.NotRead.GetValueOrDefault(SheetNames.Part) + 1;
                    continue;
                }
                if (sheet < 0)
                {
                    book.Names[name] = text;
                    if (hides)
                        book.HiddenNames.Add(name);
                }
                else if (sheetIndexes.TryGetValue(sheet, out var at) && at < book.Sheets.Count && book.Sheets[at].Content is { } own)
                {
                    own.Names[name] = text;
                    if (hides)
                        own.HiddenNames.Add(name);
                }
            }
        }
        foreach (var (offset, before, shows, name) in chartSheets)
        {
            var layout = ReadSheet(file, offset, null, null);
            book.ChartSheets.Add(new ChartSheet(before, shows, name, layout, charts?.Read(file.Substream(offset))));
        }
        foreach (var (sheetPosition, kind, formula) in names)
        {
            if (!sheetIndexes.TryGetValue(sheetPosition, out var index) || index >= book.Sheets.Count)
                continue;
            var areas = Areas(formula);
            if (kind == 0x0D)
                book.Sheets[index].FilterRange = areas is [var filtered] ? filtered : null;
            else if (kind == 0x06)
                book.Sheets[index].PrintArea.AddRange(areas);
            else if (kind == 0x07)
            {
                foreach (var area in areas)
                {
                    if (area.Left == 0 && area.Right == MaxColumn)
                        book.Sheets[index].TitleRows = (area.Top, area.Bottom);
                    else if (area.Top == 0 && area.Bottom == SheetPagination.MaxRow)
                        book.Sheets[index].TitleColumns = (area.Left, area.Right);
                }
            }
        }
        return book;
    }

    /// <summary>What an OBJ record's object counts as when it isn't read; null for charts (read, or counted by <see cref="Sheet.FirstObject"/>), notes, groups and the arrows of filters.</summary>
    private static string? NotReadKind(int kind, bool chartWithoutData) => chartWithoutData ? SpreadsheetConverter.ChartsPart : kind switch
    {
        0x00 or 0x05 or 0x14 or 0x19 => null,
        0x08 => SpreadsheetConverter.PicturesPart,
        0x07 or (>= 0x0B and <= 0x13) => SpreadsheetConverter.ControlsPart,
        _ => SpreadsheetConverter.ShapesPart,
    };

    /// <param name="charts">The workbook's chart context (BIFF8), or null to read no chart.</param>
    /// <param name="cells">Takes the sheet's cells, or null to read the layout only.</param>
    /// <param name="color">The palette's colours, for the sheet's tab.</param>
    /// <param name="drawings">The workbook's pictures and what shapes refer to (BIFF8), or null to read no drawings.</param>
    private static Sheet ReadSheet(XlsFile file, int offset, ChartRecords? charts, XlsCells? cells, Func<int, string?>? color = null, XlsDrawings? drawings = null)
    {
        var whole = cells is { Rich: true };
        var biff8 = file.Version == 8;
        var sheet = new Sheet();
        XlsAnchor? anchor = null;
        (XlsAnchor? Anchor, bool Prints)? chartObject = null;
        var over = drawings is null ? null : new XlsSheetDrawing(drawings, read: cells is not null);
        var drawingContinues = false;
        int? paper = null, scale = null, firstPage = null, fitWidth = null, fitHeight = null;
        bool portrait = true, overThenDown = false, setupValid = false, usePage = false, fitToPage = false;
        double? left = null, right = null, top = null, bottom = null, header = null, footer = null;
        bool hCenter = false, vCenter = false, grid = false, headings = false;
        string? headerText = null, footerText = null;
        SheetHeaderFooter? moreHeaders = null;
        var comments = SheetCommentsPrint.None;
        var (frozen, pageBreaks) = (false, false);
        var (splitRow, splitColumn) = (0, 0);
        var selections = new Dictionary<int, SheetView>();
        var (locked, allowed, verifier, editable) = (false, SheetAllowed.Selecting | SheetAllowed.Objects | SheetAllowed.Scenarios, (ushort)0, 0);
        int? noteObject = null; // the note whose text comes next
        var noteTexts = new Dictionary<int, (string Text, List<(int, int)> Runs)>();
        var noteBoxes = new Dictionary<int, XlsAnchor>();
        var notes = new List<(int Row, int Column, int Object, string? Author, bool Shown)>();
        foreach (var record in file.Records(offset))
        {
            // MSODRAWING's data goes on in CONTINUE records; one after an OBJ or TXO record may hold the next shape.
            drawingContinues = record.Id == 0x00EC || record.Id == XlsFile.Continue && (drawingContinues || XlsSheetDrawing.IsShape(record.Data));
            if (drawingContinues && over is not null)
            {
                over.Add(record.Data.ToArray());
                if (record.Id == XlsFile.Continue)
                    continue;
            }
            // The records most sheets consist of aren't looked at again when only the layout is asked for.
            if (cells?.Cell(record) ?? record.Id is 0x00BD or 0x00BE or 0x00FD or 0x0201 or 0x0203 or 0x027E or 0x0006)
                continue;
            var (id, data, start) = (record.Id, record.Data.ToArray(), record.Offset);
            switch (id)
            {
                case 0x00EC: // MSODRAWING: the shape the next OBJ record describes, with its anchor
                    anchor = ClientAnchor(data) ?? anchor;
                    break;
                case 0x005D when data.Length >= 6: // OBJ: the object's type is at offset 4, in BIFF8's ftCmo as in BIFF5's header
                    {
                        var kind = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
                        noteObject = kind == 0x19 && cells is { Rich: true } ? XlsNotes.ObjectId(data) : null;
                        if (noteObject is { } noteBox && anchor is { } corners && noteBoxes.Count < SheetComments.MaxComments)
                            noteBoxes[noteBox] = corners;
                        if (chartObject is { Prints: true })
                            sheet.FirstObject ??= "charts"; // a chart OBJ without its substream
                        over?.Object(data);
                        if (cells is { Rich: true } && NotReadKind(over is null ? kind : 0, chartObject is not null) is { } notRead)
                            sheet.NotRead[notRead] = sheet.NotRead.GetValueOrDefault(notRead) + 1;
                        chartObject = null;
                        if (kind == 0x05 && charts is not null)
                        {
                            // ftCmo fPrint: a chart set not to print is left out, as Excel leaves it out.
                            chartObject = (anchor, data.Length >= 10 && (data[8] & 0x10) != 0);
                        }
                        else if (over is null && kind != 0x19) // a comment's note prints only when the page setup says so
                        {
                            sheet.FirstObject ??= kind switch
                            {
                                0x05 => "charts",
                                0x08 => "pictures",
                                0x06 => "text boxes",
                                0x07 or (>= 0x0B and <= 0x14) => "form controls",
                                _ => "shapes",
                            };
                        }
                        anchor = null;
                        break;
                    }
                case 0x0809 when start != offset: // an embedded chart's substream, after its OBJ record
                    if (chartObject is { } chart && charts is not null)
                    {
                        var placed = false;
                        if (charts.Read(file.Substream(start)) is not { } read)
                        {
                            sheet.FirstObject ??= "charts";
                        }
                        else if ((chart.Prints || whole) && chart.Anchor is { } where)
                        {
                            over?.Chart(read, where);
                            placed = true;
                        }
                        else if (chart.Prints)
                        {
                            sheet.FirstObject ??= "charts"; // no anchor to place it by
                        }
                        if (!placed && cells is { Rich: true })
                            sheet.NotRead[SpreadsheetConverter.ChartsPart] = sheet.NotRead.GetValueOrDefault(SpreadsheetConverter.ChartsPart) + 1;
                    }
                    chartObject = null;
                    break;
                case 0x007D when data.Length >= 10: // COLINFO
                    {
                        var first = BinaryPrimitives.ReadUInt16LittleEndian(data);
                        var last = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)), MaxColumn);
                        var width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)) / 256.0;
                        var hidden = (data[8] & 0x01) != 0 || width == 0;
                        for (var c = first; c <= last; c++)
                            sheet.Columns[c] = (width, hidden);
                        if (whole && cells!.IsUnlocked(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6))))
                            cells.Sheet.UnlockedColumns.UnionWith(Enumerable.Range(first, Math.Max(0, last - first + 1)));
                        var levels = whole ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8)) : 0;
                        for (var c = first; c <= last && levels > 0xFF; c++)
                            sheet.ColumnOutline.Set(c, levels >> 8 & 0x07, (levels & 0x1000) != 0 && c == (sheet.ColumnOutline.SummaryBefore ? last : first));
                        break;
                    }
                case 0x0024 when data.Length >= 4: // COLWIDTH, BIFF2
                    for (int c = data[0], width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)); c <= data[1]; c++)
                        sheet.Columns[c] = (width / 256.0, width == 0);
                    break;
                case 0x0008 when data.Length >= 8: // ROW, BIFF2: a height of its own unless the top bit is set
                    {
                        var height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6));
                        sheet.Rows[BinaryPrimitives.ReadUInt16LittleEndian(data)] = ((height & 0x7FFF) / 20.0, (height & 0x8000) == 0, (height & 0x7FFF) == 0);
                        break;
                    }
                case 0x0208 when data.Length >= 14: // ROW
                    {
                        var height = (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)) & 0x7FFF) / 20.0;
                        var flags = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12));
                        sheet.Rows[BinaryPrimitives.ReadUInt16LittleEndian(data)] = (height, (flags & 0x40) != 0, (flags & 0x20) != 0);
                        if (whole)
                            sheet.RowOutline.Set(BinaryPrimitives.ReadUInt16LittleEndian(data), flags & 0x07, (flags & 0x10) != 0);
                        if (whole && biff8 && data.Length >= 16 && (flags & 0x80) != 0) // the row has a format of its own
                            cells!.Sheet.LockRow(BinaryPrimitives.ReadUInt16LittleEndian(data), cells.IsUnlocked(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14)) & 0x0FFF));
                        break;
                    }
                case 0x00A1 when data.Length >= 12: // SETUP; BIFF4 ends after the flags
                    {
                        var flags = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
                        setupValid = (flags & 0x04) == 0;
                        paper = BinaryPrimitives.ReadUInt16LittleEndian(data);
                        scale = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2));
                        firstPage = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(4));
                        fitWidth = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6));
                        fitHeight = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
                        overThenDown = (flags & 0x01) != 0;
                        portrait = (flags & 0x02) != 0 || (flags & 0x40) != 0;
                        usePage = (flags & 0x80) != 0;
                        if (cells is { Rich: true } && biff8 && (flags & 0x20) != 0)
                            comments = (flags & 0x200) != 0 ? SheetCommentsPrint.AtEnd : SheetCommentsPrint.AsDisplayed;
                        header = Inches(data, 16);
                        footer = Inches(data, 24);
                        break;
                    }
                case 0x0026 when data.Length >= 8:
                    left = Inches(data, 0);
                    break;
                case 0x0027 when data.Length >= 8:
                    right = Inches(data, 0);
                    break;
                case 0x0028 when data.Length >= 8:
                    top = Inches(data, 0);
                    break;
                case 0x0029 when data.Length >= 8:
                    bottom = Inches(data, 0);
                    break;
                case 0x0083 when data.Length >= 2:
                    hCenter = data[0] != 0;
                    break;
                case 0x0084 when data.Length >= 2:
                    vCenter = data[0] != 0;
                    break;
                case 0x002B when data.Length >= 2:
                    grid = data[0] != 0;
                    break;
                case 0x002A when data.Length >= 2:
                    headings = data[0] != 0;
                    break;
                case 0x0014 when biff8 && data.Length >= 3:
                    headerText = LongString(data, 0);
                    break;
                case 0x0015 when biff8 && data.Length >= 3:
                    footerText = LongString(data, 0);
                    break;
                case 0x089C when biff8 && cells is { Rich: true }: // HEADERFOOTER
                    moreHeaders = MoreHeaders(data) ?? moreHeaders;
                    break;
                case 0x0866 when cells is { Rich: true }: // HFPICTURE: the pictures of headers and footers
                    sheet.NotRead[SpreadsheetConverter.PrintPart] = 1;
                    break;
                case 0x001B or 0x001A when data.Length >= 2: // HORIZONTALPAGEBREAKS, VERTICALPAGEBREAKS
                    {
                        var count = BinaryPrimitives.ReadUInt16LittleEndian(data);
                        var size = biff8 ? 6 : 2;
                        for (var i = 0; i < count && 2 + (i + 1) * size <= data.Length; i++)
                        {
                            var at = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2 + i * size));
                            if (at > 0)
                                (id == 0x001B ? sheet.RowBreaks : sheet.ColumnBreaks).Add(at);
                        }
                        break;
                    }
                case 0x0081 when data.Length >= 2: // WSBOOL
                    fitToPage = (BinaryPrimitives.ReadUInt16LittleEndian(data) & 0x0100) != 0;
                    (sheet.RowOutline.SummaryBefore, sheet.ColumnOutline.SummaryBefore) = ((data[0] & 0x40) == 0, (data[0] & 0x80) == 0);
                    if (whole && biff8 && (data[0] & 0x10) != 0)
                        sheet.NotRead[SheetLosses.SheetsPart] = 1; // a dialog sheet: an empty one stands for it
                    break;
                case 0x00AE or 0x01AA when whole: // ScenMan, UserSViewBegin
                    sheet.NotRead[SheetLosses.ScenariosPart] = 1;
                    break;
                case 0x01AD when whole: // Qsi: a query table
                    sheet.NotRead[SheetLosses.ConnectionsPart] = 1;
                    break;
                case 0x00E9 when whole: // BkHim: a picture behind the cells, in the window only
                    sheet.NotRead[SpreadsheetConverter.PicturesPart] = sheet.NotRead.GetValueOrDefault(SpreadsheetConverter.PicturesPart) + 1;
                    break;
                case 0x01B6 when noteObject is { } textOf && data.Length >= 14: // TXO: a note's text
                    noteObject = null;
                    if (noteTexts.Count < SheetComments.MaxComments)
                    {
                        var runs = new List<(int, int)>();
                        var text = new XlsText(record).TextObject(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10)), runs, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)) / 8 - 1);
                        noteTexts[textOf] = (text, runs);
                    }
                    break;
                case 0x01B6 when noteObject is null: // the text of a shape
                    over?.Text(record, data);
                    break;
                case 0x001C when biff8 && cells is { Rich: true }: // NOTE
                    if (notes.Count < SheetComments.MaxComments && XlsNotes.Read(record) is { } note)
                        notes.Add(note);
                    break;
                case 0x001C when cells is { Rich: true } && data.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(data) != 0xFFFF: // NOTE, BIFF5 and older (0xFFFF: more of the one before)
                    sheet.LostNotes++;
                    break;
                case XlsSheetData.Dv when cells is { Rich: true } && sheet.Validations.Count <= SheetValidations.Max:
                    sheet.Validations.Add(biff8 && cells.FormulaWords is { } words ? XlsSheetData.Validation(data, words) : null);
                    break;
                case XlsSheetData.AutoFilterInfo when cells is { Rich: true }:
                    sheet.HasFilter = true;
                    break;
                case XlsSheetData.AutoFilter when cells is { Rich: true }:
                    if (biff8 && sheet.FilterColumns.Count < SheetFilters.MaxColumns && XlsSheetData.Column(data) is { } filterColumn)
                        sheet.FilterColumns.Add(filterColumn);
                    else
                        sheet.NotRead[SheetFilters.Part] = 1;
                    break;
                case XlsSheetData.AutoFilter12 when cells is { Rich: true }: // lists of values, colours, days
                    sheet.NotRead[SheetFilters.Part] = 1;
                    break;
                case 0x0872 or 0x0878 when cells is { Rich: true }: // Feature11, Feature12: a table
                    sheet.NotRead[SheetFilters.TablesPart] = sheet.NotRead.GetValueOrDefault(SheetFilters.TablesPart) + 1;
                    break;
                case 0x00B0 when cells is { Rich: true }: // SxView
                    sheet.NotRead[SheetFilters.PivotsPart] = sheet.NotRead.GetValueOrDefault(SheetFilters.PivotsPart) + 1;
                    break;
                case 0x0012 when whole && data.Length >= 2: // Protect
                    locked = BinaryPrimitives.ReadUInt16LittleEndian(data) != 0;
                    break;
                case 0x00DD or 0x0063 when whole && data.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(data) != 0: // ScenarioProtect, ObjProtect
                    allowed &= ~(record.Id == 0x00DD ? SheetAllowed.Scenarios : SheetAllowed.Objects);
                    break;
                case 0x0013 when whole && data.Length >= 2: // Password
                    verifier = BinaryPrimitives.ReadUInt16LittleEndian(data);
                    break;
                case 0x0867 when whole && data.Length >= 23 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)) == 2: // FeatHdr of ISFPROTECTION: an EnhancedProtection
                    {
                        const SheetAllowed Told = SheetAllowed.Objects | SheetAllowed.Scenarios; // by records of their own
                        allowed = allowed & Told | (SheetAllowed)(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(19)) & 0x7FFF) & ~Told;
                        break;
                    }
                case 0x0868 when whole && data.Length >= 14 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)) == 2: // Feat: a range with a password of its own
                    editable++;
                    break;
                case 0x0011 when data.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(data) != 0: // CALCITER
                    sheet.Iterates = true;
                    break;
                case 0x01B8 when biff8 && cells is { Rich: true } && sheet.Links.Count <= SheetLinks.MaxLinks: // HLINK
                    if (XlsLinks.Read(data) is { } link)
                        sheet.Links.Add(link);
                    break;
                case 0x0800 when sheet.Links.Count > 0: // HLINKTOOLTIP, after its HLINK
                    if (XlsLinks.Tooltip(data) is var (cellsOf, tooltip) && sheet.Links[^1] is var latest && latest.Range == cellsOf)
                        sheet.Links[^1] = latest with { Tooltip = tooltip };
                    break;
                case 0x0225 when data.Length >= 4: // DEFAULTROWHEIGHT
                    if (whole && (data[0] & 0x02) != 0)
                        sheet.NotRead[SheetView.Part] = 1; // every row the file doesn't list is hidden
                    sheet.DefaultRowHeight = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)) / 20.0 is var points and > 0 and <= 409.5 ? points : null;
                    break;
                case 0x0055 when data.Length >= 2: // DEFCOLWIDTH
                    sheet.BaseColumnWidth = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(data), 255);
                    break;
                case 0x0099 when data.Length >= 2: // STANDARDWIDTH
                    sheet.DefaultColumnWidth = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data) / 256.0, 255);
                    break;
                case 0x023E when data.Length >= 2: // WINDOW2
                    sheet.RightToLeft = (BinaryPrimitives.ReadUInt16LittleEndian(data) & 0x0040) != 0;
                    frozen = (BinaryPrimitives.ReadUInt16LittleEndian(data) & 0x0008) != 0;
                    if (whole)
                        (sheet.View, pageBreaks) = (Window(data), (BinaryPrimitives.ReadUInt16LittleEndian(data) & 0x0800) != 0);
                    break;
                case 0x0041 when data.Length >= 4: // PANE: the split row of frozen panes
                    splitRow = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2));
                    splitColumn = BinaryPrimitives.ReadUInt16LittleEndian(data);
                    if (whole && data.Length >= 9)
                    {
                        sheet.View = sheet.View with
                        {
                            PaneTopLeft = (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)), BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6))),
                            ActivePane = SheetView.PaneOf(data[8]),
                        };
                    }
                    break;
                case 0x00A0 when whole && data.Length >= 4: // SCL: the zoom as a fraction, of the view that is open
                    if ((BinaryPrimitives.ReadInt16LittleEndian(data), BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(2))) is ( > 0, > 0) and var (part, of) && !pageBreaks)
                        sheet.View = sheet.View with { Zoom = SheetView.ZoomOf(100.0 * part / of) };
                    break;
                case 0x001D when whole && data.Length >= 9: // SELECTION, one for each pane
                    selections.TryAdd(data[0], Selected(data));
                    break;
                case 0x0862 when whole && data.Length >= 20: // SHEETEXT: the tab's colour, its own or the palette's
                    sheet.TabColor = data.Length >= 32 && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24)) == 2 ? $"#{data[28]:X2}{data[29]:X2}{data[30]:X2}"
                        : (data[16] & 0x7F) is >= 8 and < 64 and var icon ? color?.Invoke(icon) : null;
                    break;
            }
        }

        if (chartObject is { Prints: true })
            sheet.FirstObject ??= "charts";
        sheet.FrozenRows = frozen ? splitRow : 0;
        if (whole)
        {
            if (locked)
            {
                sheet.Protection = new SheetProtection(allowed, PasswordCheck.OfVerifier(verifier));
                if (editable > 0 || !biff8) // which cells of older files aren't locked isn't read
                    sheet.NotRead[SheetProtection.RulesPart] = 1;
            }
            sheet.View = sheet.View with { FrozenColumns = frozen ? splitColumn : 0, Split = frozen ? default : (splitColumn / 20.0, splitRow / 20.0) };
            if (selections.TryGetValue((int)(sheet.View.ActivePane ?? SheetPane.TopLeft), out var selection))
                sheet.View = sheet.View with { ActiveCell = selection.ActiveCell, Selection = selection.Selection };
        }

        // Excel 97–2003's defaults: 0.75 in left and right, 1 in top and bottom, 0.5 in header and footer.
        var setup = SheetPageSetup.ForRegion();
        if (setupValid && paper is { } code && Paper.FromCode(code) is { } paperSize)
            setup = setup with { PaperWidth = paperSize.Width, PaperHeight = paperSize.Height };
        static double Margin(double? inches, double fallback) => inches is { } value and >= 0 and <= 50 ? value * 72 : fallback;
        sheet.PageSetup = setup with
        {
            Landscape = setupValid && !portrait,
            Scale = setupValid && scale is >= 10 and <= 400 ? scale.Value : 100,
            FitToPage = fitToPage,
            FitWidth = fitWidth ?? 1,
            FitHeight = fitHeight ?? 1,
            OverThenDown = overThenDown,
            FirstPageNumber = usePage ? firstPage : null,
            LeftMargin = Margin(left, 0.75 * 72),
            RightMargin = Margin(right, 0.75 * 72),
            TopMargin = Margin(top, 72),
            BottomMargin = Margin(bottom, 72),
            HeaderMargin = Margin(header, 0.5 * 72),
            FooterMargin = Margin(footer, 0.5 * 72),
            CenterHorizontally = hCenter,
            CenterVertically = vCenter,
            PrintGridLines = grid,
            PrintHeadings = headings,
            HeaderFooter = (moreHeaders ?? new SheetHeaderFooter()) with { OddHeader = headerText, OddFooter = footerText },
            Comments = comments,
        };
        if (over is not null)
        {
            over.Read();
            sheet.Drawings.AddRange(over.Drawings);
            sheet.FirstObject ??= over.LeftOut.FirstOrDefault();
            foreach (var lost in whole ? over.LeftOut.Select(SheetDrawingLosses.PartOf).Concat(over.Lost) : [])
                sheet.NotRead[lost] = sheet.NotRead.GetValueOrDefault(lost) + 1;
        }
        foreach (var (row, column, id, author, shown) in notes)
        {
            if (!noteTexts.TryGetValue(id, out var note))
                continue;
            var box = noteBoxes.TryGetValue(id, out var at) && at.Right >= at.Left && at.Bottom >= at.Top
                ? SheetComments.DefaultBox(new SheetComment(row, column, "")) with
                {
                    Row = at.Top,
                    Column = at.Left,
                    OffsetX = at.Dx1 / 1024.0 * ColumnPoints(sheet, at.Left),
                    OffsetY = at.Dy1 / 256.0 * RowPoints(sheet, at.Top),
                    To = (at.Bottom, at.Right, at.Dx2 / 1024.0 * ColumnPoints(sheet, at.Right), at.Dy2 / 256.0 * RowPoints(sheet, at.Bottom)),
                } : null;
            sheet.Notes.Add(new SheetComment(row, column, note.Text) { Author = author, Shown = shown, Box = box, Runs = note.Runs.Count > 0 ? cells!.Pieces(note.Text, note.Runs) : null });
        }
        return sheet;
    }

    /// <summary>What a WINDOW2 record shows, the cell in its corner and the zoom (BIFF8; SCL has the one that counts).</summary>
    private static SheetView Window(byte[] data)
    {
        int Word(int at) => at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : 0;
        var flags = Word(0);
        return new SheetView
        {
            GridLines = (flags & 0x02) != 0,
            Headings = (flags & 0x04) != 0,
            Zeros = (flags & 0x10) != 0,
            TopLeft = (Word(2), Word(4)),
            Zoom = SheetView.ZoomOf(Word(12)),
        };
    }

    /// <summary>The active cell and the ranges of a SELECTION record.</summary>
    private static SheetView Selected(byte[] data)
    {
        int Word(int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        var ranges = new List<CellRange>();
        for (var i = 0; i < Word(7) && Word(7) <= SheetView.MaxSelection && 9 + (i + 1) * 6 <= data.Length; i++)
        {
            var at = 9 + i * 6;
            if (new CellRange(Word(at), data[at + 4], Word(at + 2), data[at + 5]) is var range && range.Bottom >= range.Top && range.Right >= range.Left)
                ranges.Add(range);
        }
        return new SheetView { ActiveCell = (Word(1), Word(3)), Selection = ranges };
    }

    /// <summary>
    /// The last client anchor (0xF010) of the OfficeArt records in an MSODRAWING record: containers (version 0xF) are
    /// entered, the other records skipped; null when there is none.
    /// </summary>
    private static XlsAnchor? ClientAnchor(byte[] data)
    {
        XlsAnchor? found = null;
        var at = 0L;
        while (at + 8 <= data.Length)
        {
            var i = (int)at;
            var version = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i)) & 0x0F;
            var type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i + 2));
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i + 4));
            if (version == 0x0F)
            {
                at += 8;
                continue;
            }
            if (type == 0xF010 && length >= 18 && i + 8 + 18 <= data.Length)
                found = XlsSheetDrawing.Anchor(data.AsSpan(i + 8, 18));
            at += 8 + (long)length;
        }
        return found;
    }

    /// <summary>
    /// A column's width in points, as Excel 97–2003 lays it out with its default font (Arial 10: digits 7 pixels wide),
    /// for anchors; the sheet printer measures the page itself.
    /// </summary>
    private static double ColumnPoints(Sheet sheet, int column)
    {
        double characters;
        if (sheet.Columns.TryGetValue(column, out var own))
            characters = own.Hidden ? 0 : own.Width;
        else
            characters = sheet.DefaultColumnWidth ?? (sheet.BaseColumnWidth is { } width ? width + 5 / 7.0 : 8.43);
        return Math.Truncate((256 * Math.Clamp(characters, 0, 255) + Math.Truncate(128 / 7.0)) / 256 * 7) * 0.75;
    }

    private static double RowPoints(Sheet sheet, int row) =>
        sheet.Rows.TryGetValue(row, out var own) ? own.Hidden ? 0 : own.Points > 0 ? own.Points : sheet.DefaultRowHeight ?? 12.75 : sheet.DefaultRowHeight ?? 12.75;

    /// <summary>The workbook's charts: what they refer to in the globals, and the points they draw together.</summary>
    private sealed class ChartRecords(BiffChartBook book)
    {
        private readonly ChartBudget _budget = new();

        /// <summary>The chart of a chart substream, counted; null when BiffChartReader doesn't draw it.</summary>
        public Chart? Read(List<(int Id, byte[] Data)> records)
        {
            Chart? chart;
            try
            {
                chart = BiffChartReader.Read(records, book).Chart;
            }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException)
            {
                return null; // a damaged chart: the cells around it are read all the same
            }
            if (chart is not null)
                _budget.Charge(chart);
            return chart;
        }
    }

    /// <summary>
    /// HEADERFOOTER ([MS-XLS] 2.4.137): the headers and footers of even pages and the first one; null for a custom view's
    /// and for a damaged one. The specification doesn't say whether a text of no characters is there with its length
    /// or not at all: what fills the record is right.
    /// </summary>
    private static SheetHeaderFooter? MoreHeaders(byte[] data)
    {
        const int Texts = 38;
        if (data.Length < Texts || data.AsSpan(12, 16).ContainsAnyExcept((byte)0))
            return null;
        int U(int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        var flags = U(28);
        var texts = Read(empty: false) ?? Read(empty: true);
        return new SheetHeaderFooter
        {
            DifferentOddEven = texts is not null && (flags & 0x01) != 0,
            DifferentFirst = texts is not null && (flags & 0x02) != 0,
            ScaleWithDocument = (flags & 0x04) != 0,
            AlignWithMargins = (flags & 0x08) != 0,
            EvenHeader = texts?[0],
            EvenFooter = texts?[1],
            FirstHeader = texts?[2],
            FirstFooter = texts?[3],
        };

        string?[]? Read(bool empty)
        {
            var texts = new string?[4];
            var at = Texts;
            for (var i = 0; i < 4; i++)
            {
                var length = U(30 + i * 2);
                if (length == 0 && !empty)
                    continue;
                if (at + 3 > data.Length || U(at) != length)
                    return null;
                var end = at + 3 + length * ((data[at + 2] & 0x01) != 0 ? 2 : 1);
                if (end > data.Length)
                    return null;
                texts[i] = LongString(data, at);
                at = end;
            }
            return at == data.Length ? texts : null;
        }
    }

    private static double? Inches(byte[] data, int at) =>
        at + 8 <= data.Length && BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(at)) is var value && double.IsFinite(value) ? value : null;

    /// <summary>A cell format from a BIFF8 XF record.</summary>
    private static CellStyle Style(byte[] xf, FontRecord? font, Func<int, string?> color, bool whole)
    {
        var alignment = xf[6];
        var horizontal = alignment & 0x07;
        var vertical = (alignment >> 4) & 0x07;
        var borders = BinaryPrimitives.ReadUInt32LittleEndian(xf.AsSpan(10));
        var more = BinaryPrimitives.ReadUInt32LittleEndian(xf.AsSpan(14));
        var fill = BinaryPrimitives.ReadUInt16LittleEndian(xf.AsSpan(18));
        CellBorder Border(uint style, uint index) => style == 0 ? CellBorder.None : new CellBorder(BorderStyles[Math.Min(style, 13)], color((int)index));
        var pattern = (int)(more >> 26) & 0x3F;
        var foreground = color(fill & 0x7F);
        var background = color((fill >> 7) & 0x7F);
        var diagonal = Border((more >> 21) & 0x0F, (more >> 14) & 0x7F);
        var diagonalFlags = borders >> 30;
        return new CellStyle
        {
            Bold = font?.Bold ?? false,
            Italic = font?.Italic ?? false,
            Strike = font?.Strike ?? false,
            Underline = font is { Underline: not 0 },
            DoubleUnderline = font is { Underline: 2 or 0x22 },
            Script = font?.Script switch { 1 => 1, 2 => -1, _ => 0 },
            FontSize = font?.Size is > 0 and <= 409 ? font.Size : null,
            FontName = font?.Name is { Length: > 0 } name ? name : null,
            Color = font is null ? null : color(font.Color),
            Fill = pattern switch
            {
                0 or 17 or 18 => null, // none and the gray125 / gray0625 patterns
                1 => foreground ?? background,
                _ => foreground ?? "#000000",
            },
            FillPattern = pattern is >= 2 and <= 16 ? PatternNames[pattern] : null,
            PatternBackground = pattern is >= 2 and <= 16 ? background : null,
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
            VerticalAlign = vertical switch
            {
                0 or 3 or 4 => CellVerticalAlign.Top,
                1 => CellVerticalAlign.Center,
                _ => CellVerticalAlign.Bottom,
            },
            VerticalJustify = vertical is 3 or 4,
            Wrap = (alignment & 0x08) != 0,
            Rotation = XlsxReader.Rotation(xf[7]),
            Indent = xf[8] & 0x0F,
            Shrink = (xf[8] & 0x10) != 0,
            Unlocked = whole && (xf[4] & 0x01) == 0,
            HidesFormula = whole && (xf[4] & 0x02) != 0,
            Left = Border(borders & 0x0F, (borders >> 16) & 0x7F),
            Right = Border((borders >> 4) & 0x0F, (borders >> 23) & 0x7F),
            Top = Border((borders >> 8) & 0x0F, more & 0x7F),
            Bottom = Border((borders >> 12) & 0x0F, (more >> 7) & 0x7F),
            DiagonalDown = (diagonalFlags & 1) != 0 ? diagonal : CellBorder.None,
            DiagonalUp = (diagonalFlags & 2) != 0 ? diagonal : CellBorder.None,
        };
    }

    internal static readonly string[] BorderStyles =
    [
        "none", "thin", "medium", "dashed", "dotted", "thick", "double", "hair", "mediumDashed", "dashDot", "mediumDashDot",
        "dashDotDot", "mediumDashDotDot", "slantDashDot",
    ];

    private static readonly string?[] PatternNames =
    [
        null, null, "mediumGray", "darkGray", "lightGray", "darkHorizontal", "darkVertical", "darkDown", "darkUp", "darkGrid",
        "darkTrellis", "lightHorizontal", "lightVertical", "lightDown", "lightUp", "lightGrid", "lightTrellis",
    ];

    /// <summary>The areas of a print area or print titles formula: area and cell references (3D), joined by unions.</summary>
    private static List<CellRange> Areas(byte[] formula)
    {
        var areas = new List<CellRange>();
        var i = 0;
        while (i < formula.Length)
        {
            var token = formula[i];
            switch (token)
            {
                case 0x3B or 0x5B or 0x7B when i + 11 <= formula.Length: // ptgArea3d
                    {
                        var top = BinaryPrimitives.ReadUInt16LittleEndian(formula.AsSpan(i + 3));
                        var bottom = BinaryPrimitives.ReadUInt16LittleEndian(formula.AsSpan(i + 5));
                        var left = BinaryPrimitives.ReadUInt16LittleEndian(formula.AsSpan(i + 7)) & 0x3FFF;
                        var right = BinaryPrimitives.ReadUInt16LittleEndian(formula.AsSpan(i + 9)) & 0x3FFF;
                        // BIFF8 sheets are 65,536 × 256: a reference to all of them means whole columns or rows.
                        areas.Add(new CellRange(top, left, bottom >= 0xFFFF ? SheetPagination.MaxRow : bottom, right >= 0xFF ? MaxColumn : right));
                        i += 11;
                        break;
                    }
                case 0x3A or 0x5A or 0x7A when i + 7 <= formula.Length: // ptgRef3d
                    {
                        var row = BinaryPrimitives.ReadUInt16LittleEndian(formula.AsSpan(i + 3));
                        var column = BinaryPrimitives.ReadUInt16LittleEndian(formula.AsSpan(i + 5)) & 0x3FFF;
                        areas.Add(new CellRange(row, column, row, column));
                        i += 7;
                        break;
                    }
                case 0x29 or 0x49 or 0x69: // ptgMemFunc: the references follow
                    i += 3;
                    break;
                case 0x10: // ptgUnion
                    i++;
                    break;
                default:
                    return areas;
            }
        }
        return areas;
    }

    /// <summary>A ShortXLUnicodeString (1-byte length, flags, characters) at <paramref name="at"/>.</summary>
    private static string ShortString(byte[] data, int at)
    {
        if (at + 2 > data.Length)
            return "";
        var length = data[at];
        var wide = (data[at + 1] & 0x01) != 0;
        var bytes = Math.Min(length * (wide ? 2 : 1), data.Length - at - 2);
        return wide ? Encoding.Unicode.GetString(data, at + 2, bytes & ~1) : Encoding.Latin1.GetString(data, at + 2, bytes);
    }

    /// <summary>An XLUnicodeString (2-byte length, flags, characters) at <paramref name="at"/>.</summary>
    private static string LongString(byte[] data, int at)
    {
        var length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        var wide = (data[at + 2] & 0x01) != 0;
        var bytes = Math.Min(length * (wide ? 2 : 1), data.Length - at - 3);
        return wide ? Encoding.Unicode.GetString(data, at + 3, bytes & ~1) : Encoding.Latin1.GetString(data, at + 3, bytes);
    }
}
