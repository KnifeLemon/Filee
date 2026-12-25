// The formulas of cells for spreadsheet → spreadsheet conversions. The readers keep a formula as its file has it, put
// into the A1 notation and English names Excel's files use; it is taken apart only when it is written: every name,
// reference and operator is looked at and written again in the grammar of the output (SpreadsheetML or OpenFormula).
// A formula with anything this doesn't know for certain stays the value the file saved with it: functions outside the
// table below, cells of other workbooks, DDE ("app|topic!item"), several sheets at once, structured references,
// intersections and unions, sheets the output doesn't have. So WEBSERVICE, CALL, REGISTER and the like are never written,
// and a text that starts with "=" is a text: only what a reader found as a formula gets here.
//
// Excel and OpenDocument (as Calc reads it) work out the functions of the table alike; those with the mark E are kept
// between Excel's own formats only. Text is compared, looked up and matched by the workbook's settings in OpenDocument:
// OdsWriter writes the ones that are Excel's rules, and OdsReader keeps formulas that depend on them (mark S) only from
// workbooks that have them.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

/// <summary>A cell's formula as the file has it.</summary>
/// <param name="Text">In A1 notation with "," between arguments, without its "=".</param>
/// <param name="Row">The cell the text is written for: a formula several cells share moves its relative references along.</param>
internal sealed record SheetFormula(string Text, int Row, int Column)
{
    /// <summary>The cells an array formula fills, from its own cell on; null for any other.</summary>
    public CellRange? Array { get; init; }
}

internal sealed class SheetFormulas(Workbook book, Worksheet sheet, IReadOnlyDictionary<string, string> names, bool ods)
{
    /// <summary>What <see cref="Workbook.LeaveOut"/> counts formulas under that are written as their values.</summary>
    public const string Part = "formulas";

    /// <summary>Characters of a formula at most (Excel's limit).</summary>
    public const int MaxLength = 8_192;

    /// <summary>Characters of a text in a formula at most (Excel's limit).</summary>
    private const int MaxText = 255;

    /// <summary>Functions and brackets inside each other at most (Excel's limit for functions).</summary>
    private const int MaxDepth = 64;

    private const int MaxArguments = 255;

    /// <summary>
    /// The functions: arguments at least and at most, and marks. E: between Excel's formats only. S: depends on how text
    /// is compared. R: which arguments must be references, or Excel takes the file for damaged ("0", "0,2", "0+2" = 0, 2, 4, ...).
    /// </summary>
    private static readonly (string Name, int Min, int Max, string Marks)[] Known =
    [
        ("ABS", 1, 1, ""), ("ACOS", 1, 1, ""), ("AND", 1, 255, ""), ("ASIN", 1, 1, ""), ("ATAN", 1, 1, ""), ("ATAN2", 2, 2, ""), ("AVEDEV", 1, 255, ""),
        ("AVERAGE", 1, 255, ""), ("AVERAGEIF", 2, 3, "SR0,2"), ("AVERAGEIFS", 3, 255, "SR0,1+2"), ("CEILING", 2, 2, "E"), ("CHOOSE", 2, 255, ""), ("COLUMN", 0, 1, "R0"),
        ("COLUMNS", 1, 1, ""), ("CONCATENATE", 1, 255, ""), ("COS", 1, 1, ""), ("COSH", 1, 1, ""), ("COUNT", 1, 255, ""), ("COUNTA", 1, 255, ""),
        ("COUNTBLANK", 1, 1, "R0"), ("COUNTIF", 2, 2, "SR0"), ("COUNTIFS", 2, 254, "SR0+2"), ("DATE", 3, 3, ""), ("DAY", 1, 1, ""), ("DAYS360", 2, 3, "E"),
        ("DEGREES", 1, 1, ""), ("EDATE", 2, 2, ""), ("EOMONTH", 2, 2, ""), ("EVEN", 1, 1, ""), ("EXACT", 2, 2, ""), ("EXP", 1, 1, ""), ("FACT", 1, 1, ""),
        ("FALSE", 0, 0, ""), ("FIND", 2, 3, ""), ("FLOOR", 2, 2, "E"), ("FV", 3, 5, ""), ("HLOOKUP", 3, 4, "S"), ("HOUR", 1, 1, ""), ("IF", 2, 3, ""),
        ("IFERROR", 2, 2, ""), ("INDEX", 2, 3, ""), ("INT", 1, 1, ""), ("IPMT", 4, 6, ""), ("IRR", 1, 2, ""), ("ISBLANK", 1, 1, ""), ("ISERR", 1, 1, ""),
        ("ISERROR", 1, 1, ""), ("ISEVEN", 1, 1, ""), ("ISLOGICAL", 1, 1, ""), ("ISNA", 1, 1, ""), ("ISNONTEXT", 1, 1, ""), ("ISNUMBER", 1, 1, ""), ("ISODD", 1, 1, ""),
        ("ISTEXT", 1, 1, ""), ("LARGE", 2, 2, ""), ("LEFT", 1, 2, ""), ("LEN", 1, 1, ""), ("LN", 1, 1, ""), ("LOG", 1, 2, ""), ("LOG10", 1, 1, ""),
        ("LOOKUP", 2, 3, "S"), ("LOWER", 1, 1, ""), ("MATCH", 2, 3, "S"), ("MAX", 1, 255, ""), ("MEDIAN", 1, 255, ""), ("MID", 3, 3, ""), ("MIN", 1, 255, ""),
        ("MINUTE", 1, 1, ""), ("MOD", 2, 2, ""), ("MODE", 1, 255, ""), ("MONTH", 1, 1, ""), ("NA", 0, 0, ""), ("NOT", 1, 1, ""), ("NOW", 0, 0, ""), ("NPER", 3, 5, ""),
        ("NPV", 2, 255, ""), ("ODD", 1, 1, ""), ("OFFSET", 3, 5, "R0"), ("OR", 1, 255, ""), ("PI", 0, 0, ""), ("PMT", 3, 5, ""), ("POWER", 2, 2, ""), ("PPMT", 4, 6, ""),
        ("PRODUCT", 1, 255, ""), ("PROPER", 1, 1, ""), ("PV", 3, 5, ""), ("RADIANS", 1, 1, ""), ("RAND", 0, 0, ""), ("RANK", 2, 3, "R1"), ("RATE", 3, 6, ""),
        ("REPLACE", 4, 4, ""), ("REPT", 2, 2, ""), ("RIGHT", 1, 2, ""), ("ROUND", 2, 2, ""), ("ROUNDDOWN", 2, 2, ""), ("ROUNDUP", 2, 2, ""), ("ROW", 0, 1, "R0"),
        ("ROWS", 1, 1, ""), ("SEARCH", 2, 3, "S"), ("SECOND", 1, 1, ""), ("SIGN", 1, 1, ""), ("SIN", 1, 1, ""), ("SINH", 1, 1, ""), ("SLN", 3, 3, ""), ("SMALL", 2, 2, ""),
        ("SQRT", 1, 1, ""), ("STDEV", 1, 255, ""), ("STDEVP", 1, 255, ""), ("SUBSTITUTE", 3, 4, ""), ("SUBTOTAL", 2, 255, "R1+1"), ("SUM", 1, 255, ""), ("SUMIF", 2, 3, "SR0,2"),
        ("SUMIFS", 3, 255, "SR0,1+2"), ("SUMPRODUCT", 1, 255, ""), ("TAN", 1, 1, ""), ("TANH", 1, 1, ""), ("TEXT", 2, 2, "E"), ("TIME", 3, 3, ""), ("TODAY", 0, 0, ""),
        ("TRIM", 1, 1, ""), ("TRUE", 0, 0, ""), ("TRUNC", 1, 2, ""), ("UPPER", 1, 1, ""), ("VALUE", 1, 1, "E"), ("VAR", 1, 255, ""), ("VARP", 1, 255, ""),
        ("VLOOKUP", 3, 4, "S"), ("WEEKDAY", 1, 2, ""), ("YEAR", 1, 1, ""),
    ];

    private static readonly Dictionary<string, (string Name, int Min, int Max, string Marks)> Functions = Known.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

    private readonly StringBuilder _out = new();
    private string _text = "";
    private int _at;
    private int _depth;
    private (int Rows, int Columns) _moved;

    private bool _failed;

    /// <summary>The columns of the last reference written, for INDEX.</summary>
    private int _width;

    /// <summary>OpenFormula is on one side: only what both programs work out alike.</summary>
    private readonly bool _portable = ods || book.OpenFormula;

    /// <summary>Ends a formula that can't be written: nothing is left of it, so every loop comes to its end.</summary>
    private bool Fail()
    {
        (_failed, _at) = (true, _text.Length);
        return false;
    }

    // ───────────────────────── Reading ─────────────────────────

    /// <summary>
    /// Keeps a cell's formula for the writers. HYPERLINK with a written-out address is a link instead (its text is the
    /// cell's); no formula (null: the reader couldn't put it into words) is counted.
    /// </summary>
    /// <param name="style">The look of the cell, for one whose value is empty.</param>
    public static void Add(Workbook book, Worksheet sheet, int row, int column, SheetFormula? formula, CellStyle style)
    {
        if (formula is { Text.Length: <= MaxLength } && formula.Text.AsSpan().TrimStart().StartsWith("HYPERLINK", StringComparison.OrdinalIgnoreCase)
            && SheetLinks.OfFormula(formula.Text) is { Length: > 0 } target)
        {
            SheetLinks.Add(book, sheet, new CellRange(row, column, row, column), target, null, null);
            return;
        }
        if (formula is null || !book.KeepsFormulas || formula.Text.Length is 0 or > MaxLength)
        {
            book.LeaveOut(Part);
            return;
        }
        sheet.Formulas[(row, column)] = formula;
        if (sheet.Get(row, column) is null)
            sheet.Set(row, column, new SheetCell("", style));
    }

    // ───────────────────────── Writing ─────────────────────────

    /// <summary>The formula of a cell in the grammar of the output, with the cells of an array formula; null for none, or one that stays a value (which is counted).</summary>
    public (string Text, CellRange? Array)? Of(int row, int column, SheetCell cell)
    {
        if (!sheet.Formulas.TryGetValue((row, column), out var formula))
            return null;
        if (cell.Picture is null && Result(cell) && Fits(formula.Array, row, column) && Write(formula, row, column) is { } text)
            return (text, formula.Array);
        book.LeaveOut(Part);
        return null;
    }

    /// <summary>A formula of something other than a cell (a rule, a name) in the grammar of the output; null for one that can't be written.</summary>
    /// <param name="from">The cell its relative references are written for.</param>
    /// <param name="to">The cell the output writes them for.</param>
    public string? Rewrite(string text, (int Row, int Column) from, (int Row, int Column) to) =>
        text.Trim().TrimStart('=') is { Length: > 0 and <= MaxLength } formula ? Write(new SheetFormula(formula, from.Row, from.Column), to.Row, to.Column) : null;

    /// <summary>Counts a link of a cell whose formula was written: OpenDocument links texts, not what formulas give.</summary>
    public void LeaveOutLink() => book.LeaveOut(SheetLinks.Part);

    /// <summary>A result both programs have: any but the errors Calc alone knows.</summary>
    private static bool Result(SheetCell cell) => !cell.IsError || cell.Text is "#NULL!" or "#DIV/0!" or "#VALUE!" or "#REF!" or "#NAME?" or "#NUM!" or "#N/A";

    /// <summary>An array starts at its cell, ends on the sheet and doesn't meet merged cells, which Excel doesn't allow.</summary>
    private bool Fits(CellRange? array, int row, int column) => array is not { } range
        || range.Top == row && range.Left == column && range.Bottom >= row && range.Right >= column && range.Bottom <= SheetPagination.MaxRow && range.Right <= SheetPagination.MaxColumn
            && (range is { Bottom: var bottom, Right: var right } && bottom == row && right == column
                || sheet.Merges.Count <= 1000 && !sheet.Merges.Exists(m => m.Top <= range.Bottom && m.Bottom >= range.Top && m.Left <= range.Right && m.Right >= range.Left));

    private string? Write(SheetFormula formula, int row, int column)
    {
        _out.Clear();
        (_text, _at, _depth, _moved) = (formula.Text, 0, 0, (row - formula.Row, column - formula.Column));
        _failed = false;
        Expression();
        return !_failed && _at == _text.Length && _out.Length <= MaxLength ? _out.ToString() : null;
    }

    private char Next => _at < _text.Length ? _text[_at] : '\0';

    private void Spaces()
    {
        while (Next is ' ' or '\n' or '\r' or '\t')
            _at++;
    }

    /// <summary>Operands with operators between them. Both grammars bind operators alike, so they stay in their order.</summary>
    /// <returns>True when it is nothing but a reference.</returns>
    private bool Expression()
    {
        if (++_depth > MaxDepth || _out.Length > MaxLength)
            return Fail();
        var plain = true;
        while (true)
        {
            Spaces();
            while (Next is '+' or '-')
            {
                _out.Append(_text[_at++]);
                plain = false;
                Spaces();
            }
            plain &= Operand();
            Spaces();
            while (Next == '%')
            {
                _out.Append(_text[_at++]);
                plain = false;
                Spaces();
            }
            if (Next is not ('+' or '-' or '*' or '/' or '^' or '&' or '=' or '<' or '>'))
                break;
            plain = false;
            var first = _text[_at++];
            _out.Append(first);
            if (first == '<' && Next is '=' or '>' || first == '>' && Next == '=')
                _out.Append(_text[_at++]);
            if (first is '=' or '<' or '>' && !book.ExcelTextRules)
                return Fail();
        }
        _depth--;
        return plain;
    }

    /// <returns>True for a reference.</returns>
    private bool Operand()
    {
        switch (Next)
        {
            case '(':
                _out.Append('(');
                _at++;
                Expression();
                Spaces();
                Take(')');
                _out.Append(')');
                return false;
            case '"':
                Text();
                return false;
            case '{':
                Array();
                return false;
            case '\'':
                Reference(QuotedSheet());
                return true;
            case '#':
                Error();
                return false;
            case '.' or >= '0' and <= '9':
                // "1:3" is three rows.
                var digits = _at;
                while (digits < _text.Length && char.IsAsciiDigit(_text[digits]))
                    digits++;
                if (digits < _text.Length && _text[digits] == ':')
                {
                    Reference(null);
                    return true;
                }
                Number();
                return false;
            default:
                return Word();
        }
    }

    private void Take(char wanted)
    {
        if (Next == wanted)
            _at++;
        else
            Fail();
    }

    private void Number()
    {
        var start = _at;
        while (char.IsAsciiDigit(Next) || Next == '.')
            _at++;
        if (Next is 'e' or 'E')
        {
            _at++;
            if (Next is '+' or '-')
                _at++;
            while (char.IsAsciiDigit(Next))
                _at++;
        }
        if (!double.TryParse(_text.AsSpan(start, _at - start), NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
        {
            Fail();
            return;
        }
        _out.Append(value.ToString("R", CultureInfo.InvariantCulture));
    }

    private void Text()
    {
        var start = _at++;
        var length = 0;
        while (true)
        {
            // A control character (a line's end) doesn't come through an XML attribute, nor all of them through Excel.
            if (_at >= _text.Length || char.IsControl(_text[_at]))
            {
                Fail();
                return;
            }
            if (_text[_at++] == '"')
            {
                if (Next != '"')
                    break;
                _at++;
            }
            length++;
        }
        if (length > MaxText)
        {
            Fail();
            return;
        }
        _out.Append(_text, start, _at - start);
    }

    private void Error()
    {
        foreach (var error in new[] { "#N/A", "#DIV/0!", "#VALUE!", "#NUM!", "#NAME?", "#NULL!" })
        {
            if (!ods && string.CompareOrdinal(_text, _at, error, 0, error.Length) == 0)
            {
                _out.Append(error);
                _at += error.Length;
                return;
            }
        }
        Fail(); // "#REF!": the formula is broken already
    }

    /// <summary>{1,2;3,4}: constants in rows of one length.</summary>
    private void Array()
    {
        _out.Append('{');
        _at++;
        var (columns, width) = (1, 0);
        while (true)
        {
            Spaces();
            if (Next is '-' or '+')
                _out.Append(_text[_at++]);
            if (Next == '"')
                Text();
            else if (Next is '.' or >= '0' and <= '9')
                Number();
            else if (!ods && Constant())
                _out.Append(_text[(_at - 4)..].StartsWith("TRUE", StringComparison.OrdinalIgnoreCase) ? "TRUE" : "FALSE");
            else
                Fail();
            Spaces();
            var next = Next == '|' && book.OpenFormula ? ';' : Next;
            if (next == '\0')
            {
                Fail();
                return;
            }
            _at++;
            if (next == ',')
            {
                columns++;
                _out.Append(ods ? ';' : ',');
                continue;
            }
            if (next is not (';' or '}') || width != 0 && width != columns)
            {
                Fail();
                return;
            }
            (width, columns) = (columns, 1);
            if (next == '}')
                break;
            _out.Append(ods ? '|' : ';');
        }
        _out.Append('}');
    }

    /// <summary>TRUE or FALSE in an array.</summary>
    private bool Constant()
    {
        foreach (var word in new[] { "TRUE", "FALSE" })
        {
            if (string.Compare(_text, _at, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                _at += word.Length;
                return true;
            }
        }
        return false;
    }

    private static bool InWord(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or '.' or '$' or '\\' or '?' || char.IsSurrogate(ch);

    /// <summary>A function, TRUE or FALSE, a reference or a name.</summary>
    /// <returns>True for a reference.</returns>
    private bool Word()
    {
        var start = _at;
        while (InWord(Next))
            _at++;
        var word = _text[start.._at];
        if (word.Length == 0)
            return Fail();
        switch (Next)
        {
            case '(':
                Function(word);
                return false;
            case '!':
                _at++;
                Reference(word);
                return true;
        }
        if (word.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || word.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
        {
            _out.Append(word.ToUpperInvariant()).Append(ods ? "()" : "");
            return false;
        }
        if (Next != ':' && Corner(word) is null)
        {
            Name(word);
            return true;
        }
        _at = start;
        Reference(null);
        return true;
    }

    private string QuotedSheet()
    {
        var name = new StringBuilder();
        for (_at++; ; _at++)
        {
            if (_at >= _text.Length)
            {
                Fail();
                return "";
            }
            if (_text[_at] != '\'')
                name.Append(_text[_at]);
            else if (_at + 1 < _text.Length && _text[_at + 1] == '\'')
                name.Append(_text[_at++]);
            else
                break;
        }
        _at++;
        Take('!');
        return name.ToString();
    }

    /// <summary>A defined name that stands for one place of the workbook, which is written instead: not every output has the name.</summary>
    private void Name(string word)
    {
        if (!sheet.Names.TryGetValue(word, out var meaning) && !book.Names.TryGetValue(word, out meaning))
        {
            Fail();
            return;
        }
        var (target, reference) = SheetLinks.SplitSheet(meaning.TrimStart('='));
        // Relative references of names count from the cell they are used in.
        var corners = reference.Split(':');
        if (target is null || corners.Length > 2 || !Fixed(corners))
        {
            Fail();
            return;
        }
        var (text, at, moved) = (_text, _at, _moved);
        (_text, _at, _moved) = (reference, 0, (0, 0));
        Reference(target);
        (_text, _at, _moved) = (text, _failed ? text.Length : at, moved);

        static bool Fixed(string[] corners) => System.Array.TrueForAll(corners, c => Corner(c) is (_, _, true, true));
    }

    /// <summary>A function with its arguments.</summary>
    private void Function(string word)
    {
        if (!Functions.TryGetValue(word, out var function) || _portable && function.Marks.Contains('E', StringComparison.Ordinal)
            || !book.ExcelTextRules && function.Marks.Contains('S', StringComparison.Ordinal))
        {
            Fail();
            return;
        }
        _out.Append(function.Name).Append('(');
        _at++;
        var (count, width) = (0, 0);
        Spaces();
        if (Next != ')')
        {
            while (true)
            {
                Spaces();
                var start = _at;
                if (Next is ',' or ')')
                {
                    // An argument left out, which counts as 0 in Excel. shortcut: OpenFormula knows it for some functions only.
                    if (_portable)
                        Fail();
                }
                else
                {
                    var reference = Expression();
                    if (!reference && NeedsReference(function.Marks, count))
                        Fail();
                    if (count == 0)
                        width = reference ? _width : 0;
                }
                // SUBTOTAL up to 11 counts rows hidden by hand but not those a filter hides, and an output may be without the filter.
                if (function.Name == "SUBTOTAL" && count == 0 && !(int.TryParse(_text.AsSpan(start, _at - start), NumberStyles.None, CultureInfo.InvariantCulture, out var kind) && kind is >= 101 and <= 111))
                    Fail();
                // Calc takes the year 20 for 2020 and Excel for 1920.
                if (_portable && function.Name == "DATE" && count == 0 && !_text.AsSpan(start).StartsWith("YEAR(", StringComparison.OrdinalIgnoreCase)
                    && !(int.TryParse(_text.AsSpan(start, _at - start), NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year >= 1900))
                    Fail();
                if (++count > MaxArguments)
                    Fail();
                Spaces();
                if (Next != ',')
                    break;
                _at++;
                _out.Append(ods ? ';' : ',');
            }
        }
        Take(')');
        if (count < function.Min || count > function.Max || function.Name is "COUNTIFS" && count % 2 != 0 || function.Name is "SUMIFS" or "AVERAGEIFS" && count % 2 == 0
            // One number for a place in a table: Excel and Calc agree when it has one column.
            || _portable && function.Name == "INDEX" && count == 2 && width != 1)
            Fail();
        _out.Append(')');
    }

    /// <summary>Whether argument <paramref name="index"/> must be a reference by a function's marks.</summary>
    private static bool NeedsReference(string marks, int index)
    {
        var at = marks.IndexOf('R', StringComparison.Ordinal);
        foreach (var part in at < 0 ? [] : marks[(at + 1)..].Split(','))
        {
            var step = part.Split('+');
            var first = step[0][0] - '0';
            if (index == first || step.Length > 1 && index > first && (index - first) % (step[1][0] - '0') == 0)
                return true;
        }
        return false;
    }

    /// <summary>A1, A1:B2, A:B or 1:3 at the place reached, moved from the cell the formula is written for.</summary>
    /// <param name="target">The sheet it is on, or null for the formula's own.</param>
    private void Reference(string? target)
    {
        var first = Part();
        string? last = null;
        if (Next == ':')
        {
            _at++;
            last = Part();
        }
        string? written = null;
        // After it: several sheets, a range worked out, a structured or spilled reference.
        if (Next is ':' or '!' or '(' or '[' or '#' or '@' || target is not null && !names.TryGetValue(target, out written))
        {
            Fail();
            return;
        }
        var (from, to) = (Corner(first), last is null ? null : Corner(last));
        if (from is null || last is not null && to is null)
        {
            // Whole columns or rows.
            if (last is null || Line(first) is not { } start || Line(last) is not { } end || start.Column != end.Column)
            {
                Fail();
                return;
            }
            _width = start.Column ? Math.Abs(end.Index - start.Index) + 1 : 0;
            if (!ods)
                _out.Append(written is null ? "" : SheetLinks.Quote(written) + "!").Append(Side(start)).Append(':').Append(Side(end));
            else if (start.Column)
                // Every version of Calc reads whole columns with their first and last rows.
                Append(written, Side(start) + "$1", string.Create(CultureInfo.InvariantCulture, $"{Side(end)}${SheetPagination.MaxRow + 1}"));
            else
                Fail(); // the last column differs between Calc's versions
            return;
        }
        _width = Math.Abs((to ?? from).Value.Column - from.Value.Column) + 1;
        Append(written, Cell(from.Value), to is null ? null : Cell(to.Value));

        string Part()
        {
            var start = _at;
            while (Next is '$' || char.IsAsciiLetterOrDigit(Next))
                _at++;
            return _text[start.._at];
        }
    }

    private void Append(string? target, string first, string? last)
    {
        if (ods)
        {
            _out.Append('[').Append(target is null ? "" : "$'" + target.Replace("'", "''", StringComparison.Ordinal) + "'").Append('.').Append(first);
            if (last is not null)
                _out.Append(":.").Append(last);
            _out.Append(']');
            return;
        }
        _out.Append(target is null ? "" : SheetLinks.Quote(target) + "!").Append(first);
        if (last is not null)
            _out.Append(':').Append(last);
    }

    /// <summary>"$B12" as its row and column (from 0) and whether each is fixed; null for anything else.</summary>
    private static (int Row, int Column, bool RowFixed, bool ColumnFixed)? Corner(string text)
    {
        var at = 0;
        var columnFixed = at < text.Length && text[at] == '$';
        if (columnFixed)
            at++;
        var letters = at;
        while (at < text.Length && char.IsAsciiLetter(text[at]))
            at++;
        if (at == letters || at - letters > 3)
            return null;
        var column = Letters(text.AsSpan(letters, at - letters));
        var rowFixed = at < text.Length && text[at] == '$';
        if (rowFixed)
            at++;
        return at < text.Length && text[at] != '0' && int.TryParse(text.AsSpan(at), NumberStyles.None, CultureInfo.InvariantCulture, out var row)
            && row <= SheetPagination.MaxRow + 1 && column <= SheetPagination.MaxColumn ? (row - 1, column, rowFixed, columnFixed) : null;
    }

    private static int Letters(ReadOnlySpan<char> letters)
    {
        var column = 0;
        foreach (var letter in letters)
            column = column * 26 + (letter | 0x20) - 'a' + 1;
        return column - 1;
    }

    /// <summary>"$B" or "$12", one side of whole columns or rows; null for anything else.</summary>
    private static (int Index, bool Fixed, bool Column)? Line(string text)
    {
        var bare = text.StartsWith('$') ? text[1..] : text;
        if (bare.Length is > 0 and <= 3 && bare.All(char.IsAsciiLetter) && Letters(bare) <= SheetPagination.MaxColumn)
            return (Letters(bare), bare.Length != text.Length, true);
        return int.TryParse(bare, NumberStyles.None, CultureInfo.InvariantCulture, out var row) && row is >= 1 and <= SheetPagination.MaxRow + 1
            ? (row - 1, bare.Length != text.Length, false) : null;
    }

    private string Side((int Index, bool Fixed, bool Column) line) => line.Column ? Column(line.Index, line.Fixed) : Row(line.Index, line.Fixed);

    private string Cell((int Row, int Column, bool RowFixed, bool ColumnFixed) cell) => Column(cell.Column, cell.ColumnFixed) + Row(cell.Row, cell.RowFixed);

    private string Column(int column, bool stays)
    {
        column += stays ? 0 : _moved.Columns;
        if (column < 0 || column >= book.FormulaSheet.Columns)
        {
            Fail();
            return "";
        }
        return (stays ? "$" : "") + XlsxWriter.ColumnName(column);
    }

    private string Row(int row, bool stays)
    {
        row += stays ? 0 : _moved.Rows;
        if (row < 0 || row >= book.FormulaSheet.Rows)
        {
            Fail();
            return "";
        }
        return (stays ? "$" : "") + (row + 1).ToString(CultureInfo.InvariantCulture);
    }
}
