// The cells of an Excel 2 to 2003 workbook, read from its BIFF records ([MS-XLS]; the older versions as the published
// description of Excel's format has them): the records of the globals that cells refer to (code page, date system,
// number formats, cell formats, shared strings) and every record that holds a cell. XlsLayout walks the stream once and
// hands each record over, so the cells and the layout of a sheet come from one pass.
//
//  * Values: numbers (NUMBER, RK, MULRK, BIFF2's INTEGER), text (LABELSST, LABEL, RSTRING), booleans and errors, and
//    the value a formula had when the file was saved, whose text is in the STRING record after it (a shared formula, an
//    array or a table may come between).
//  * Text: BIFF8 stores one or two bytes a character and changes between them where a string goes on in a CONTINUE
//    record; the older versions store bytes in the font's character set or the workbook's code page.
//  * Record identifiers changed with BIFF3 (NUMBER: 0x0003, then 0x0203), and each has one layout: the identifier
//    decides, as files with old records in a new workbook exist.
//
// The file is not trusted: records cut short are left out, text ends where its records do, cells outside the 65,536 ×
// 256 grid are left out, and cells, merged ranges and characters count against the workbook's limits.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Office.Sheets;

internal sealed class XlsCells(XlsFile file, long maxCells, long maxTextCharacters)
{
    private const int MaxRows = 65_536;
    private const int MaxColumns = 256;

    /// <summary>Days between the 1900 and 1904 date systems.</summary>
    private const double Date1904Offset = 1462;

    /// <summary>The built-in formats Excel writes into the file but other programs may not (ECMA-376 18.8.30, en-US).</summary>
    private static readonly Dictionary<int, string> CurrencyFormats = new()
    {
        [5] = "\"$\"#,##0_);(\"$\"#,##0)",
        [6] = "\"$\"#,##0_);[Red](\"$\"#,##0)",
        [7] = "\"$\"#,##0.00_);(\"$\"#,##0.00)",
        [8] = "\"$\"#,##0.00_);[Red](\"$\"#,##0.00)",
        [41] = "_(* #,##0_);_(* (#,##0);_(* \"-\"_);_(@_)",
        [42] = "_(\"$\"* #,##0_);_(\"$\"* (#,##0);_(\"$\"* \"-\"_);_(@_)",
        [43] = "_(* #,##0.00_);_(* (#,##0.00);_(* \"-\"??_);_(@_)",
        [44] = "_(\"$\"* #,##0.00_);_(\"$\"* (#,##0.00);_(\"$\"* \"-\"??_);_(@_)",
    };

    private readonly byte[] _stream = file.Stream;
    private readonly int _version = file.Version;
    private readonly NumberFormatter _formatter = new(); // dates are moved to the 1900 system before they are formatted

    private readonly List<string> _formatList = [];               // BIFF2 to 4: a format's place in the list is its id
    private readonly Dictionary<int, string> _formats = [];       // BIFF5 and 8
    private readonly List<int> _fontCodePages = [];               // BIFF5: the code page of each font's character set, 0 = the workbook's
    private readonly List<(int Font, int Format, CellStyle Style)> _xfs = [];
    private readonly Dictionary<int, (string Code, bool IsDate)> _codes = []; // by format id
    private readonly List<string> _strings = [];
    private readonly Dictionary<int, List<(int Start, int Font)>> _stringRuns = []; // the formatting runs of the rich ones
    private readonly Dictionary<int, IReadOnlyList<CellRun>> _richStrings = [];     // the same with their fonts, once a cell has them
    private bool _date1904;
    private Encoding _encoding = CodePage(1252);

    private readonly long _maxCells = maxCells;
    private readonly long _maxText = maxTextCharacters;
    private long _cellsLeft = maxCells;
    private long _textLeft = maxTextCharacters;

    /// <summary>Blank cells with a fill or borders, and merged ranges: they share their objects, so more of them may come.</summary>
    private long _othersLeft = maxCells * 4;

    private Worksheet _sheet = new("");
    private IReadOnlyList<CellStyle> _styles = [];
    private readonly Dictionary<int, SheetCell> _blanks = []; // by XF: one object for all blank cells of a format
    private int? _bigXf;                                          // BIFF2: the XF index for the next cell
    private (int Row, int Column, int Xf)? _formula;              // the formula whose text is still to come

    /// <summary>
    /// The look of a font by its index, for text in several fonts; null to read text without them. Set before the cells.
    /// </summary>
    public Func<int, CellRun?>? RunFont { get; set; }

    /// <summary>Reads the shared strings' formatting runs and the cells' formulas too.</summary>
    public bool Rich { get; init; }

    /// <summary>Shared strings have readings above their characters.</summary>
    public bool HasPhonetic { get; private set; }

    /// <summary>A formula's tokens and the constants after them as text, its relative references for a cell; null for one that can't be put into words.</summary>
    public Func<byte[], byte[], (int Row, int Column), string?>? FormulaWords { get; set; }

    /// <summary>The sheet's formulas (null for one that can't be put into words) with the looks of their cells.</summary>
    private List<(int Row, int Column, SheetFormula? Formula, CellStyle Style)> _formulas = [];

    /// <summary>The cell the last formula that points to a shared one points to; the shared formula's record follows the first of them.</summary>
    private (int Row, int Column)? _shared;
    private readonly Dictionary<(int Row, int Column), SheetFormula?> _sharedFormulas = [];
    private readonly List<(int Row, int Column, (int, int) Shared, CellStyle Style)> _sharing = [];

    /// <summary>The formulas of the sheet just read, those that share one included.</summary>
    public List<(int Row, int Column, SheetFormula? Formula, CellStyle Style)> TakeFormulas()
    {
        var formulas = _formulas;
        foreach (var (row, column, shared, style) in _sharing)
        {
            var formula = _sharedFormulas.GetValueOrDefault(shared);
            // The other cells of an array formula have values of it.
            if (formula?.Array is not { } array || (row, column) == shared || !array.Contains(row, column))
                formulas.Add((row, column, formula?.Array is not null && (row, column) != shared ? null : formula, style));
        }
        _formulas = [];
        _sharing.Clear();
        _sharedFormulas.Clear();
        _shared = null;
        return formulas;
    }

    /// <summary>The formula of a FORMULA record: 22 bytes into it, its length before it.</summary>
    private void Tokens(Place place, ReadOnlySpan<byte> data)
    {
        if (place is { Row: >= MaxRows } or { Column: >= MaxColumns })
            return;
        SheetFormula? formula = null;
        if (_version == 8 && data.Length >= 22 && U16(data, 20) is var length && length <= data.Length - 22)
        {
            var tokens = data.Slice(22, length);
            if (length == 5 && tokens[0] == 0x01) // ptgExp
            {
                _shared = (U16(tokens, 1), U16(tokens, 3));
                _sharing.Add((place.Row, place.Column, _shared.Value, StyleOf(place)));
                return;
            }
            if (FormulaWords?.Invoke(tokens.ToArray(), data[(22 + length)..].ToArray(), (place.Row, place.Column)) is { } text)
                formula = new SheetFormula(text, place.Row, place.Column);
        }
        _formulas.Add((place.Row, place.Column, formula, StyleOf(place)));
    }

    // ───────────────────────── Globals ─────────────────────────

    /// <summary>Takes a record of the globals (or of the sheet that is the whole file).</summary>
    public void Global(XlsRecord record)
    {
        var data = record.Data;
        switch (record.Id)
        {
            case 0x0042 when data.Length >= 2: // CODEPAGE
                _encoding = CodePage(U16(data, 0));
                break;
            case 0x0022 when data.Length >= 2: // DATE1904
                _date1904 = U16(data, 0) == 1;
                break;
            case 0x0031 when _version == 5 && data.Length >= 13: // FONT
                // The ANSI, default and symbol character sets say nothing of the text's language: the code page does.
                _fontCodePages.Add(data[12] == 2 ? 0 : RtfReader.CharsetCodePage(data[12]));
                break;
            case 0x001E: // FORMAT, BIFF2 and 3
                _formatList.Add(ByteString(data, 0));
                break;
            case 0x041E when _version <= 4: // FORMAT, BIFF4: two bytes unused before the code
                _formatList.Add(ByteString(data, 2));
                break;
            case 0x041E when data.Length >= 3:
                _formats[U16(data, 0)] = _version == 8 ? new XlsText(record).Unicode(longLength: true, at: 2) : ByteString(data, 2);
                break;
            case 0x0043 when data.Length >= 4: // XF, BIFF2
                _xfs.Add((data[0], data[2] & 0x3F, Style(data[3] & 0x07, 2)));
                break;
            case 0x0243 when data.Length >= 5: // XF, BIFF3: no vertical alignment yet, cells are aligned at the bottom
                _xfs.Add((data[0], data[1], Style(data[4] & 0x07, 2)));
                break;
            case 0x0443 when data.Length >= 5: // XF, BIFF4
                _xfs.Add((data[0], data[1], Style(data[4] & 0x07, data[4] >> 4 & 0x03)));
                break;
            case 0x00E0 when data.Length >= 8: // XF, BIFF5 and 8 (whose styles come from XlsLayout)
                _xfs.Add((U16(data, 0), U16(data, 2), _version == 8 ? CellStyle.Default : Style(data[6] & 0x07, data[6] >> 4 & 0x07)));
                break;
            case 0x00FC when _strings.Count == 0: // SST
                ReadStrings(record);
                break;
        }
    }

    /// <summary>The cell formats of a version whose fonts and fills aren't read: alignment only.</summary>
    public IReadOnlyList<CellStyle> AlignmentStyles => [.. _xfs.Select(xf => xf.Style)];

    /// <summary>A sheet's name in the globals: BIFF8's own kind of string, else bytes in the code page.</summary>
    public string Name(XlsRecord record, int at) => _version == 8 ? new XlsText(record).Unicode(longLength: false, at) : ByteString(record.Data, at);

    private static CellStyle Style(int horizontal, int vertical)
    {
        var align = horizontal switch
        {
            1 or 4 or 5 or 7 => CellAlign.Left, // filled, justified and distributed text starts at the left
            2 or 6 => CellAlign.Center,
            3 => CellAlign.Right,
            _ => CellAlign.General,
        };
        var place = vertical switch
        {
            0 => CellVerticalAlign.Top,
            1 or 3 or 4 => CellVerticalAlign.Center,
            _ => CellVerticalAlign.Bottom,
        };
        return align == CellAlign.General && place == CellVerticalAlign.Bottom ? CellStyle.Default : CellStyle.Default with { Align = align, VerticalAlign = place };
    }

    /// <summary>The shared strings, as many as the record and its CONTINUE records hold (their count is often wrong).</summary>
    private void ReadStrings(XlsRecord record)
    {
        var text = new XlsText(record);
        text.Skip(8);
        while (!text.AtEnd)
        {
            if (_strings.Count >= XlsReader.MaxCells)
                throw TooLarge($"over {XlsReader.MaxCells:N0} shared strings");
            var before = text.Position;
            var runs = Rich ? new List<(int, int)>() : null;
            var value = text.Unicode(longLength: true, runs: runs);
            HasPhonetic |= text.Phonetic;
            if (value.Length == 0 && text.Position - before < 3)
                break; // a length cut off by the end
            if (runs?.Count > 0)
                _stringRuns[_strings.Count] = runs;
            _strings.Add(value);
        }
    }

    // ───────────────────────── Sheets ─────────────────────────

    /// <summary>Starts a sheet: the cells that follow go into <paramref name="sheet"/>.</summary>
    /// <param name="styles">Cell formats by XF index.</param>
    public void Begin(Worksheet sheet, IReadOnlyList<CellStyle> styles)
    {
        if (!ReferenceEquals(_styles, styles))
            _blanks.Clear();
        (_sheet, _styles, _bigXf, _formula) = (sheet, styles, null, null);
    }

    /// <summary>Takes a record of the sheet; false when it holds nothing of a cell.</summary>
    public bool Cell(XlsRecord record)
    {
        var data = record.Data;
        switch (record.Id)
        {
            // BIFF2: a value after row, column and three bytes of attributes.
            case 0x0001 or 0x0002 or 0x0003 or 0x0004 or 0x0005:
            case 0x0006 when _version == 2:
                Old(record);
                return true;
            case 0x0044 when data.Length >= 2: // IXFE: the XF index of the next cell, too big for its attributes
                _bigXf = U16(data, 0);
                return true;
            // From BIFF3 on: a value after row, column and XF index.
            case 0x0201 or 0x0203 or 0x0204 or 0x0205 or 0x0006 or 0x0206 or 0x0406 or 0x027E or 0x00D6 or 0x00FD:
                if (data.Length >= 6)
                    Value(record, 6, new Place(U16(data, 0), U16(data, 2), U16(data, 4)));
                return true;
            case 0x00BD: // MULRK: row, first column, (XF, RK) for each column, last column
                for (var (at, column) = (4, data.Length >= 4 ? U16(data, 2) : 0); at + 6 <= data.Length - 2 && column < MaxColumns; at += 6, column++)
                    Number(new Place(U16(data, 0), column, U16(data, at)), Rk(data[(at + 2)..]));
                return true;
            case 0x00BE: // MULBLANK: row, first column, the XF of each column, last column
                for (var (at, column) = (4, data.Length >= 4 ? U16(data, 2) : 0); at + 2 <= data.Length - 2 && column < MaxColumns; at += 2, column++)
                    Blank(new Place(U16(data, 0), column, U16(data, at)));
                return true;
            case 0x0007 or 0x0207: // STRING: the text of the formula before it
                if (_formula is var (row, formulaColumn, xf))
                {
                    _formula = null;
                    var place = new Place(row, formulaColumn, xf);
                    FormulaText(place, _version == 8 && record.Id == 0x0207 ? new XlsText(record).Unicode(longLength: true)
                        : new XlsText(record).Bytes(record.Id == 0x0207, EncodingOf(xf)));
                }
                return true;
            case 0x04BC when Rich && _shared is { } group && data.Length >= 10: // SHRFMLA: its range, then the formula
                if (U16(data, 8) is var size && size <= data.Length - 10)
                    _sharedFormulas[group] = FormulaWords?.Invoke(data.Slice(10, size).ToArray(), [], group) is { } words ? new SheetFormula(words, group.Row, group.Column) : null;
                return true;
            case 0x0221 when Rich && _version == 8 && _shared is var (arrayRow, arrayColumn) && data.Length >= 14: // ARRAY: its range, then the formula
                var filled = new CellRange(U16(data, 0), data[4], U16(data, 2), data[5]);
                if (U16(data, 12) is var tokensSize && tokensSize <= data.Length - 14 && (filled.Top, filled.Left) == (arrayRow, arrayColumn) && filled.Bottom >= filled.Top && filled.Right >= filled.Left)
                {
                    _sharedFormulas[(arrayRow, arrayColumn)] = FormulaWords?.Invoke(data.Slice(14, tokensSize).ToArray(), data[(14 + tokensSize)..].ToArray(), (arrayRow, arrayColumn)) is { } said
                        ? new SheetFormula(said, arrayRow, arrayColumn) { Array = filled } : null;
                }
                return true;
            case 0x00E5 when data.Length >= 2: // MERGEDCELLS: first and last row, first and last column of each range
                for (int i = 0, count = Math.Min(U16(data, 0), (data.Length - 2) / 8); i < count; i++)
                {
                    var range = data[(2 + i * 8)..];
                    var (top, bottom, left, right) = (U16(range, 0), U16(range, 2), U16(range, 4), Math.Min(U16(range, 6), MaxColumns - 1));
                    if (bottom < top || right < left || (bottom == top && right == left))
                        continue;
                    Count(ref _othersLeft);
                    _sheet.Merges.Add(new CellRange(top, left, bottom, right));
                }
                return true;
            default:
                return false;
        }
    }

    private readonly record struct Place(int Row, int Column, int Xf)
    {
        /// <summary>BIFF2: the format and alignment the cell itself names, for files without XF records.</summary>
        public (int Format, int Horizontal)? Own { get; init; }
    }

    private void Old(XlsRecord record)
    {
        var data = record.Data;
        if (data.Length < 7)
            return;
        var xf = data[4] & 0x3F;
        if (xf == 0x3F && _bigXf is { } big)
            xf = big;
        _bigXf = null;
        Value(record, 7, new Place(U16(data, 0), U16(data, 2), xf) { Own = _xfs.Count == 0 ? (data[5] & 0x3F, data[6] & 0x07) : null });
    }

    /// <summary>The value of a cell record, <paramref name="at"/> bytes into its data.</summary>
    private void Value(XlsRecord record, int at, Place place)
    {
        _formula = null;
        var data = record.Data[at..];
        switch (record.Id)
        {
            case 0x0001 or 0x0201:
                Blank(place);
                break;
            case 0x0002 when data.Length >= 2:
                Number(place, U16(data, 0));
                break;
            case 0x0003 or 0x0203 when data.Length >= 8:
                Number(place, BinaryPrimitives.ReadDoubleLittleEndian(data));
                break;
            case 0x027E when data.Length >= 4:
                Number(place, Rk(data));
                break;
            case 0x0005 or 0x0205 when data.Length >= 2:
                if (data[1] == 0)
                    Bool(place, data[0] != 0);
                else
                    Error(place, data[0]);
                break;
            case 0x00FD when data.Length >= 4:
                var index = BinaryPrimitives.ReadUInt32LittleEndian(data);
                if (index < _strings.Count)
                    Set(place, new SheetCell(_strings[(int)index], StyleOf(place)) { Runs = Runs((int)index) });
                else
                    Blank(place);
                break;
            case 0x0004:
                Text(place, new XlsText(record).Bytes(longLength: false, EncodingOf(place.Xf), at));
                break;
            case 0x0204 or 0x00D6: // the formatting runs after RSTRING's text are left out
                Text(place, _version == 8 ? new XlsText(record).Unicode(longLength: true, at) : new XlsText(record).Bytes(longLength: true, EncodingOf(place.Xf), at));
                break;
            case 0x0006 or 0x0206 or 0x0406 when data.Length >= 8:
                Formula(place, data);
                if (Rich)
                    Tokens(place, record.Data);
                break;
        }
    }

    /// <summary>The saved result of a formula: a number, or a value marked by 0xFFFF where the number's exponent is.</summary>
    private void Formula(Place place, ReadOnlySpan<byte> result)
    {
        if (U16(result, 6) != 0xFFFF)
        {
            Number(place, BinaryPrimitives.ReadDoubleLittleEndian(result));
            return;
        }
        switch (result[0])
        {
            case 0:
                _formula = (place.Row, place.Column, place.Xf);
                Blank(place); // unless its text follows
                break;
            case 1:
                Bool(place, result[2] != 0);
                break;
            case 2:
                Error(place, result[2]);
                break;
            default: // 3: an empty text
                FormulaText(place, "");
                break;
        }
    }

    /// <summary>An RK number: 30 bits of an integer or the upper ones of a floating-point number, and whether it is 100 times too big.</summary>
    private static double Rk(ReadOnlySpan<byte> data)
    {
        var rk = BinaryPrimitives.ReadInt32LittleEndian(data);
        var value = (rk & 2) != 0 ? rk >> 2 : BitConverter.Int64BitsToDouble((long)(rk & ~3) << 32);
        return (rk & 1) != 0 ? value / 100 : value;
    }

    // ───────────────────────── Cells ─────────────────────────

    private void Number(Place place, double value)
    {
        var (code, isDate) = Code(place);
        if (_date1904 && isDate)
            value += Date1904Offset;
        Set(place, new SheetCell(_formatter.Format(value, code), StyleOf(place), IsNumber: true)
        {
            Value = value,
            NumberFormat = NumberFormatter.IsGeneral(code) ? null : code,
        });
    }

    /// <summary>The pieces of a shared string in their fonts, or null for one in the cell's.</summary>
    private IReadOnlyList<CellRun>? Runs(int index)
    {
        if (RunFont is null || !_stringRuns.TryGetValue(index, out var starts))
            return null;
        if (_richStrings.TryGetValue(index, out var known))
            return known;
        return _richStrings[index] = Pieces(_strings[index], starts);
    }

    /// <summary>A text in the pieces its formatting runs make, each in its font.</summary>
    public List<CellRun> Pieces(string text, IReadOnlyList<(int Start, int Font)> starts)
    {
        var runs = new List<CellRun>();
        var (at, look) = (0, new CellRun(""));
        foreach (var (start, font) in starts)
        {
            if (start >= text.Length)
                break;
            if (start > at)
                runs.Add(look with { Text = text[at..start] });
            if (start >= at)
                (at, look) = (start, RunFont?.Invoke(font) ?? new CellRun(""));
        }
        runs.Add(look with { Text = text[at..] });
        return runs;
    }

    private void Text(Place place, string text) => Set(place, new SheetCell(text, StyleOf(place)));

    /// <summary>A formula's text. Without characters it isn't an empty cell to the formulas of conditional formats.</summary>
    private void FormulaText(Place place, string text)
    {
        if (text.Length == 0 && place is { Row: < MaxRows, Column: < MaxColumns } && _sheet.EmptyTexts.Add((place.Row, place.Column)))
            Count(ref _othersLeft);
        Text(place, text);
    }

    private void Bool(Place place, bool on) =>
        Set(place, new SheetCell(on ? "TRUE" : "FALSE", StyleOf(place)) { Value = on ? 1 : 0, IsBoolean = true });

    private void Error(Place place, int code) => Set(place, new SheetCell(code switch
    {
        0x00 => "#NULL!",
        0x07 => "#DIV/0!",
        0x0F => "#VALUE!",
        0x17 => "#REF!",
        0x1D => "#NAME?",
        0x24 => "#NUM!",
        0x2A => "#N/A",
        _ => "#GETTING_DATA",
    }, StyleOf(place))
    {
        IsError = true,
    });

    /// <summary>A cell without a value: kept for its fill or borders, where no value was read for it.</summary>
    private void Blank(Place place)
    {
        var style = StyleOf(place);
        if (place.Row >= MaxRows || place.Column >= MaxColumns || style.Fill is null && !style.HasBorders && (!Rich || style.Unlocked == _sheet.IsUnlocked(place.Row, place.Column)) || _sheet.Get(place.Row, place.Column) is not null)
            return;
        if (!_blanks.TryGetValue(place.Xf, out var blank))
            _blanks[place.Xf] = blank = new SheetCell("", style);
        Count(ref _othersLeft);
        _sheet.Set(place.Row, place.Column, blank);
    }

    private void Set(Place place, SheetCell cell)
    {
        if (place.Row >= MaxRows || place.Column >= MaxColumns || !cell.HasContent)
            return;
        Count(ref _cellsLeft);
        _textLeft -= cell.Text.Length;
        if (_textLeft < 0)
            throw TooLarge($"the cell text is over {_maxText:N0} characters");
        _sheet.Set(place.Row, place.Column, cell);
    }

    private void Count(ref long left)
    {
        if (--left < 0)
            throw TooLarge($"{_sheet.Name}: over {_maxCells:N0} cells");
    }

    private static ConversionRefusedException TooLarge(string detail) => new("error.document_too_large", detail);

    /// <summary>The sheet its cells go to.</summary>
    public Worksheet Sheet => _sheet;

    /// <summary>Whether cells of a format can be changed on a protected sheet.</summary>
    public bool IsUnlocked(int xf) => xf < _styles.Count && _styles[xf].Unlocked;

    private CellStyle StyleOf(Place place) =>
        place.Own is var (_, horizontal) ? Style(horizontal, 2) : place.Xf < _styles.Count ? _styles[place.Xf] : CellStyle.Default;

    /// <summary>The number format of a cell, and whether it shows a date or a time of day.</summary>
    private (string Code, bool IsDate) Code(Place place)
    {
        var id = place.Own is var (own, _) ? own : place.Xf < _xfs.Count ? _xfs[place.Xf].Format : 0;
        if (_codes.TryGetValue(id, out var known))
            return known;
        string? code;
        if (_version <= 4)
            code = _formatList.ElementAtOrDefault(id);
        else
            // Built-in formats look as they do from XLSX (dates as the PC shows them, East Asian ids by locale); the
            // file's text is for the workbook's own ones and the currency formats.
            code = _formatter.BuiltIn(id) ?? _formats.GetValueOrDefault(id) ?? CurrencyFormats.GetValueOrDefault(id);
        code ??= "General";
        return _codes[id] = (code, _formatter.IsDate(code));
    }

    // ───────────────────────── Text ─────────────────────────

    /// <summary>What a cell's bytes are written in: its font's character set (BIFF5), else the workbook's code page.</summary>
    private Encoding EncodingOf(int xf)
    {
        if (_version != 5 || xf >= _xfs.Count)
            return _encoding;
        var font = _xfs[xf].Font;
        // Font 4 doesn't exist in BIFF: indexes above it are one lower in the list.
        var page = _fontCodePages.ElementAtOrDefault(font >= 4 ? font - 1 : font);
        return page == 0 ? _encoding : CodePage(page);
    }

    /// <summary>Bytes in the workbook's code page after their one-byte length, as far as the record goes.</summary>
    private string ByteString(ReadOnlySpan<byte> data, int at) =>
        at >= data.Length ? "" : _encoding.GetString(data.Slice(at + 1, Math.Min(data[at], data.Length - at - 1)));

    private static readonly Dictionary<int, Encoding> CodePages = [];

    /// <summary>The encoding of a CODEPAGE number; Windows' Latin-1 for one that isn't known.</summary>
    private static Encoding CodePage(int page)
    {
        page = page switch
        {
            0x8000 => 10000,          // Macintosh
            0x8001 or 1200 or 0 => 1252, // Windows of Excel 2 and 3; UTF-16 is BIFF8's and says nothing of byte strings
            _ => page,
        };
        lock (CodePages)
        {
            if (CodePages.TryGetValue(page, out var known))
                return known;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Encoding encoding;
            try
            {
                encoding = Encoding.GetEncoding(page);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                encoding = Encoding.GetEncoding(1252);
            }
            return CodePages[page] = encoding;
        }
    }

    private static int U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
}

/// <summary>
/// Reads the text in a record's data and the CONTINUE records after it. Where a BIFF8 string's characters go on in a
/// CONTINUE record, its first byte says again whether they take one or two bytes; other data just goes on.
/// </summary>
internal struct XlsText(XlsRecord record)
{
    private readonly byte[] _stream = record.Stream;
    private int _at = record.Start;
    private int _end = record.Start + record.Length;

    /// <summary>Where the reader is in the stream.</summary>
    public readonly int Position => _at;

    /// <summary>The string read last has a reading above its characters.</summary>
    public bool Phonetic { get; private set; }

    /// <summary>No data is left, in the CONTINUE records either.</summary>
    public bool AtEnd => _at >= _end && !Next();

    /// <summary>Goes to the CONTINUE record after the current one; false when another record follows.</summary>
    private bool Next()
    {
        while (_end <= _stream.Length - 4 && BinaryPrimitives.ReadUInt16LittleEndian(_stream.AsSpan(_end)) == XlsFile.Continue)
        {
            var length = BinaryPrimitives.ReadUInt16LittleEndian(_stream.AsSpan(_end + 2));
            _at = _end + 4;
            _end = Math.Min(_at + length, _stream.Length);
            if (_at < _end)
                return true;
        }
        _at = _end;
        return false;
    }

    private int Byte() => AtEnd ? 0 : _stream[_at++];

    private int U16() => Byte() | Byte() << 8;

    /// <summary>Leaves out <paramref name="count"/> bytes, or what there is of them.</summary>
    public void Skip(long count)
    {
        while (count > 0 && !AtEnd)
        {
            var step = (int)Math.Min(count, _end - _at);
            _at += step;
            count -= step;
        }
    }

    /// <summary>A BIFF8 string: its length, flags, characters, and the formatting runs and phonetic data, which are left out.</summary>
    /// <param name="at">Bytes of the record before the string.</param>
    /// <param name="runs">Gets the formatting runs: first character and font.</param>
    public string Unicode(bool longLength, int at = 0, List<(int Start, int Font)>? runs = null)
    {
        Skip(at);
        var count = longLength ? U16() : Byte();
        var flags = Byte();
        var runCount = (flags & 0x08) != 0 ? U16() : 0;
        var phonetic = (flags & 0x04) != 0 ? (uint)U16() | (uint)U16() << 16 : 0;
        var wide = (flags & 0x01) != 0;

        string text;
        if (count == 0)
        {
            text = "";
        }
        else if (_end - _at >= (wide ? count * 2 : count))
        {
            text = Characters(count, wide);
        }
        else
        {
            var pieces = new StringBuilder();
            while (pieces.Length < count)
            {
                var here = Math.Min(count - pieces.Length, wide ? (_end - _at) / 2 : _end - _at);
                pieces.Append(Characters(here, wide));
                if (pieces.Length == count)
                    break;
                if (!Next())
                    break;
                wide = (_stream[_at++] & 0x01) != 0;
            }
            text = pieces.ToString();
        }
        for (; runs is not null && runCount > 0 && !AtEnd; runCount--)
            runs.Add((U16(), U16()));
        Skip(runCount * 4L);
        if (phonetic >= 12)
        {
            // ExtRst: its size and format, how many runs, and how many characters. Excel writes empty ones as well.
            Skip(10);
            Phonetic = U16() > 0;
            phonetic -= 12;
        }
        Skip(phonetic);
        return text;
    }

    /// <summary>The text of a TXO record, which is in the CONTINUE records after it: its characters, then its formatting runs.</summary>
    /// <param name="count">Characters the record says there are.</param>
    /// <param name="runs">Gets the runs: first character and font.</param>
    /// <param name="runCount">Runs the record says there are.</param>
    public string TextObject(int count, List<(int Start, int Font)> runs, int runCount)
    {
        _at = _end;
        var pieces = new StringBuilder();
        while (pieces.Length < count && Next())
        {
            var wide = (_stream[_at++] & 0x01) != 0;
            pieces.Append(Characters(Math.Min(count - pieces.Length, wide ? (_end - _at) / 2 : _end - _at), wide));
        }
        _at = _end;
        for (; runCount > 0 && !AtEnd; runCount--)
        {
            runs.Add((U16(), U16()));
            Skip(4);
        }
        return pieces.ToString();
    }

    private string Characters(int count, bool wide)
    {
        var bytes = _stream.AsSpan(_at, wide ? count * 2 : count);
        _at += bytes.Length;
        return (wide ? Encoding.Unicode : Encoding.Latin1).GetString(bytes);
    }

    /// <summary>A string of the older versions: its length and as many bytes in <paramref name="encoding"/>.</summary>
    /// <param name="at">Bytes of the record before the string.</param>
    public string Bytes(bool longLength, Encoding encoding, int at = 0)
    {
        Skip(at);
        var count = longLength ? U16() : Byte();
        if (_end - _at >= count)
        {
            _at += count;
            return encoding.GetString(_stream, _at - count, count);
        }
        var bytes = new List<byte>();
        while (bytes.Count < count && !AtEnd)
        {
            var step = Math.Min(count - bytes.Count, _end - _at);
            bytes.AddRange(_stream.AsSpan(_at, step));
            _at += step;
        }
        return encoding.GetString([.. bytes]);
    }
}
