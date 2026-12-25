// The formula of a cell as the tokens Excel 97–2003 keeps it in ([MS-XLS] 2.2.2 and 2.5.198: reverse Polish order), for
// XlsWriter. It takes the text SheetFormulas writes for Excel, whose functions, references and names are known already.
//
// A reference, an array or a function's result comes in one of three classes: the reference itself, one value (of
// several cells the one beside the formula) or an array of values. A formula works out as another one with the wrong
// class, and where Excel's own choice isn't known for certain (several cells worked out inside an argument that takes
// references, outside an array formula) there are no tokens, and the cell keeps its value. FormulaTokens reads every
// formula back before it counts.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

/// <param name="extern">The place in EXTERNSHEET of a sheet of the workbook, or null for one it doesn't have.</param>
/// <param name="sheetOf">The name of the sheet a place in EXTERNSHEET stands for.</param>
internal sealed class CellFormulaTokens(Func<string, int?> @extern, Func<int, string?> sheetOf)
{
    /// <summary>Limits of [MS-XLS] 2.5.198.104: the size (counted with wide texts and references), functions inside each other, operands waiting.</summary>
    private const int MaxSize = 1_800, MaxNesting = 8, MaxOperands = 40;

    /// <summary>Arguments Excel 97–2003 takes at most.</summary>
    private const int MaxArguments = 30;

    /// <summary>Functions from here on came with Excel 2007 or are an add-in's in the older ones.</summary>
    private const int FirstNewFunction = 378;

    private const int MaxRow = 0xFFFF, MaxColumn = 0xFF;

    /// <summary>
    /// What functions take ([MS-XLS] 2.5.198.17): V a value, R a reference or a value, A an array; the last letter goes on for
    /// the rest. All others take values.
    /// </summary>
    private static readonly Dictionary<string, string> Classes = new(StringComparer.Ordinal)
    {
        ["COUNT"] = "R",
        ["IF"] = "VR",
        ["SUM"] = "R",
        ["AVERAGE"] = "R",
        ["MIN"] = "R",
        ["MAX"] = "R",
        ["ROW"] = "R",
        ["COLUMN"] = "R",
        ["NPV"] = "VR",
        ["STDEV"] = "R",
        ["LOOKUP"] = "VR",
        ["INDEX"] = "RV",
        ["AND"] = "R",
        ["OR"] = "R",
        ["VAR"] = "R",
        ["IRR"] = "RV",
        ["MATCH"] = "VR",
        ["ROWS"] = "R",
        ["COLUMNS"] = "R",
        ["OFFSET"] = "RV",
        ["CHOOSE"] = "VR",
        ["HLOOKUP"] = "VRRV",
        ["VLOOKUP"] = "VRRV",
        ["COUNTA"] = "R",
        ["PRODUCT"] = "R",
        ["STDEVP"] = "R",
        ["VARP"] = "R",
        ["RANK"] = "VRV",
        ["MEDIAN"] = "R",
        ["SUMPRODUCT"] = "A",
        ["AVEDEV"] = "R",
        ["LARGE"] = "RV",
        ["SMALL"] = "RV",
        ["MODE"] = "A",
        ["SUBTOTAL"] = "VR",
        ["SUMIF"] = "RVR",
        ["COUNTIF"] = "RV",
        ["COUNTBLANK"] = "R",
    };

    private static readonly string[] Operators = ["+", "-", "*", "/", "^", "&", "<", "<=", "=", ">=", ">", "<>"];

    private enum Want
    {
        Reference = 0,
        Value = 0x20,
        Array = 0x40,
    }

    private abstract record Node;

    /// <summary>A constant, whose token has no class; its size as [MS-XLS] counts it.</summary>
    private sealed record Constant(byte[] Token, int Size) : Node;
    private sealed record Constants(byte[] Extra) : Node;
    private sealed record Cells(int? Sheet, (int Row, int Column) First, (int Row, int Column)? Last) : Node;
    private sealed record Unary(byte Token, Node Operand) : Node;
    private sealed record Binary(byte Token, Node Left, Node Right) : Node;
    private sealed record Call(string Name, int Number, bool Fixed, List<Node> Arguments) : Node;

    private readonly StringBuilder _normal = new();
    private readonly List<byte> _tokens = [];
    private readonly List<byte> _extra = [];
    private string _text = "";
    private int _at;
    private int _nodes;
    private int _size;
    private bool _array;
    private bool _volatile;
    private bool _failed;

    /// <summary>The tokens and the constants of its arrays; null for a formula Excel 97–2003 doesn't have.</summary>
    /// <param name="text">What <see cref="SheetFormulas"/> writes for Excel.</param>
    /// <param name="array">It is an array formula: every operand is worked out for all its cells.</param>
    public (byte[] Tokens, byte[] Extra)? Write(string text, bool array)
    {
        _normal.Clear();
        _tokens.Clear();
        _extra.Clear();
        (_text, _at, _nodes, _size, _array, _volatile, _failed) = (text, 0, 0, 0, array, false, false);
        if (Expression(1) is not { } formula || _failed || _at != _text.Length || Waiting(formula) > MaxOperands)
            return null;
        if (_volatile)
            Token([0x19, 0x01, 0, 0]);
        if (!Add(formula, Want.Value, inReference: false, depth: 0))
            return null;
        byte[] tokens = [.. _tokens], extra = [.. _extra];
        return new FormulaTokens(true, (0, 0), sheetOf, cells: true).Text(tokens, extra) == _normal.ToString() ? (tokens, extra) : null;
    }

    // ───────────────────────── The text ─────────────────────────

    private char Next => _at < _text.Length ? _text[_at] : '\0';

    private static int Binding(int op) => op switch { 4 => 5, 2 or 3 => 4, 0 or 1 => 3, 5 => 2, _ => 1 };

    private Node? Fail()
    {
        _failed = true;
        return null;
    }

    private bool Take(char wanted)
    {
        if (Next != wanted)
            return false;
        _at++;
        _normal.Append(wanted);
        return true;
    }

    private Node? Expression(int binding)
    {
        if (++_nodes > MaxSize || Operand() is not { } left)
            return Fail();
        while (!_failed && Next is '+' or '-' or '*' or '/' or '^' or '&' or '<' or '=' or '>')
        {
            var two = _at + 1 < _text.Length ? Array.IndexOf(Operators, _text.Substring(_at, 2)) : -1;
            var op = two >= 0 ? two : Array.IndexOf(Operators, Next.ToString());
            if (Binding(op) < binding)
                break;
            _normal.Append(Operators[op]);
            _at += Operators[op].Length;
            if (Expression(Binding(op) + 1) is not { } right)
                return Fail();
            left = new Binary((byte)(0x03 + op), left, right);
        }
        return left;
    }

    /// <summary>An operand with its signs before it and percents after it: these bind closest.</summary>
    private Node? Operand()
    {
        if (++_nodes > MaxSize)
            return Fail();
        if (Next is '+' or '-')
        {
            var sign = Next;
            Take(sign);
            return Operand() is { } signed ? new Unary((byte)(sign == '+' ? 0x12 : 0x13), signed) : Fail();
        }
        var operand = Next switch
        {
            '(' => Bracketed(),
            '"' => Text() is { } text ? new Constant([0x17, .. Characters(text, shortLength: true)], 1 + (text.Length + 1) * 2) : null,
            '{' => ArrayOfConstants(),
            '#' => Error() is { } code ? new Constant([0x1C, code], 2) : null,
            '\'' => Reference(),
            >= '0' and <= '9' => Rows() ? Reference() : Number() is { } value ? Of(value) : null,
            _ => Word(),
        };
        while (operand is not null && Take('%'))
        {
            _nodes++;
            operand = new Unary(0x14, operand);
        }
        return operand ?? Fail();
    }

    private Unary? Bracketed()
    {
        Take('(');
        return Expression(1) is { } inside && Take(')') ? new Unary(0x15, inside) : null;
    }

    private static Constant Of(double value) => value is >= 0 and <= ushort.MaxValue && value == Math.Floor(value)
        ? new Constant([0x1E, (byte)(int)value, (byte)((int)value >> 8)], 3) : new Constant([0x1F, .. BitConverter.GetBytes(value)], 9);

    /// <summary>"1:3": rows, not a number.</summary>
    private bool Rows()
    {
        var at = _at;
        while (at < _text.Length && char.IsAsciiDigit(_text[at]))
            at++;
        return at < _text.Length && _text[at] == ':';
    }

    private double? Number()
    {
        var start = _at;
        while (char.IsAsciiDigit(Next) || Next == '.' || Next == 'E' || Next is '+' or '-' && _text[_at - 1] == 'E')
            _at++;
        _normal.Append(_text, start, _at - start);
        return double.TryParse(_text.AsSpan(start, _at - start), NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : null;
    }

    private string? Text()
    {
        var text = new StringBuilder();
        var start = _at++;
        while (true)
        {
            if (_at >= _text.Length)
                return null;
            var ch = _text[_at++];
            if (ch == '"')
            {
                if (Next != '"')
                    break;
                _at++;
            }
            text.Append(ch);
        }
        _normal.Append(_text, start, _at - start);
        return text.Length <= 255 ? text.ToString() : null;
    }

    private byte? Error()
    {
        foreach (var error in new[] { "#N/A", "#DIV/0!", "#VALUE!", "#NUM!", "#NAME?", "#NULL!" })
        {
            if (string.CompareOrdinal(_text, _at, error, 0, error.Length) != 0)
                continue;
            _at += error.Length;
            _normal.Append(error);
            return XlsWriter.ErrorCode(error);
        }
        return null;
    }

    /// <summary>{1,2;3,4}: PtgArray and its PtgExtraArray.</summary>
    private Constants? ArrayOfConstants()
    {
        var values = new List<byte>();
        var (columns, rows, column) = (0, 0, 0);
        Take('{');
        while (true)
        {
            if (Next == '"')
            {
                if (Text() is not { } text)
                    return null;
                values.AddRange([0x02, .. Characters(text, shortLength: false)]);
            }
            else if (Next is 'T' or 'F')
            {
                var word = Next == 'T' ? "TRUE" : "FALSE";
                if (string.CompareOrdinal(_text, _at, word, 0, word.Length) != 0)
                    return null;
                _at += word.Length;
                _normal.Append(word);
                values.AddRange([0x04, (byte)(word == "TRUE" ? 1 : 0), 0, 0, 0, 0, 0, 0, 0]);
            }
            else
            {
                var minus = Next == '-';
                if (minus)
                    Take('-');
                else if (Next == '+')
                    _at++;
                if (Number() is not { } value)
                    return null;
                values.AddRange([0x01, .. BitConverter.GetBytes(minus ? -value : value)]);
            }
            column++;
            if (values.Count > XlsFormulas.MaxRecord)
                return null;
            if (Take(','))
                continue;
            if (columns != 0 && column != columns)
                return null;
            (columns, column) = (column, 0);
            rows++;
            if (Take('}'))
                break;
            if (!Take(';'))
                return null;
        }
        return columns <= 256 && rows <= 65_536 ? new Constants([(byte)(columns - 1), (byte)(rows - 1), (byte)(rows - 1 >> 8), .. values]) : null;
    }

    private static bool InWord(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or '.' or '$' or '\\' or '?' || char.IsSurrogate(ch);

    /// <summary>A function, TRUE or FALSE, or a reference.</summary>
    private Node? Word()
    {
        var end = _at;
        while (end < _text.Length && InWord(_text[end]))
            end++;
        var word = _text[_at..end];
        var next = end < _text.Length ? _text[end] : '\0';
        if (next == '(')
        {
            _at = end;
            _normal.Append(word);
            return Function(word);
        }
        if (word is "TRUE" or "FALSE" && next is not ('!' or ':'))
        {
            _at = end;
            _normal.Append(word);
            return new Constant([0x1D, (byte)(word == "TRUE" ? 1 : 0)], 2);
        }
        return Reference();
    }

    private Call? Function(string name)
    {
        if (FormulaTokens.Function(name) is not { } function || function.Number >= FirstNewFunction)
            return null;
        Take('(');
        var arguments = new List<Node>();
        if (!Take(')'))
        {
            do
            {
                if (Next is ',' or ')')
                    arguments.Add(new Constant([0x16], 1));
                else if (Expression(1) is { } argument)
                    arguments.Add(argument);
                else
                    return null;
                _nodes++;
            }
            while (arguments.Count <= MaxArguments && Take(','));
            if (!Take(')'))
                return null;
        }
        if (arguments.Count > MaxArguments || function.Arguments >= 0 && function.Arguments != arguments.Count)
            return null;
        _volatile |= name is "NOW" or "TODAY" or "RAND" or "OFFSET";
        return new Call(name, function.Number, function.Arguments >= 0, arguments);
    }

    /// <summary>'Sheet'!$A1:B$2, A:B or 1:3.</summary>
    private Cells? Reference()
    {
        int? sheet = null;
        var bang = _at;
        var quoted = Next == '\'';
        if (quoted)
        {
            for (bang++; bang < _text.Length && (_text[bang] != '\'' || bang + 1 < _text.Length && _text[bang + 1] == '\''); bang++)
                bang += _text[bang] == '\'' ? 1 : 0;
            bang++;
        }
        else
        {
            while (bang < _text.Length && InWord(_text[bang]))
                bang++;
        }
        if (bang < _text.Length && _text[bang] == '!')
        {
            var name = quoted ? _text[(_at + 1)..(bang - 1)].Replace("''", "'", StringComparison.Ordinal) : _text[_at..bang];
            if (@extern(name) is not { } place)
                return null;
            sheet = place;
            _normal.Append('\'').Append((sheetOf(place) ?? "").Replace("'", "''", StringComparison.Ordinal)).Append("'!");
            _at = bang + 1;
        }
        else if (quoted)
        {
            return null;
        }
        var first = Corner();
        var range = Next == ':';
        var last = range ? Corner(after: true) : null;
        if (first is null)
            return null;
        if (last is not { } end)
        {
            if (range || first.Value.Row is null || first.Value.Column is null || Place(first.Value) is not { } single)
                return null;
            Say(first.Value, null);
            return new Cells(sheet, single, null);
        }
        var start = first.Value;
        if ((start.Row is null) != (end.Row is null) || (start.Column is null) != (end.Column is null))
            return null;
        // A whole column ends at this sheet's last row, a whole row at its last column.
        if (start.Row is (0, true) && end.Row is (SheetPagination.MaxRow, true))
            (start.Row, end.Row) = (null, null);
        else if (start.Column is (0, true) && end.Column is (SheetPagination.MaxColumn, true))
            (start.Column, end.Column) = (null, null);
        if (start.Row is null && start.Column is null)
            return null;
        if (start.Row is { } top && end.Row is { } bottom && top.At > bottom.At)
            (start.Row, end.Row) = (end.Row, start.Row);
        if (start.Column is { } left && end.Column is { } right && left.At > right.At)
            (start.Column, end.Column) = (end.Column, start.Column);
        Say(start, end);
        return Place((start.Row ?? (0, true), start.Column ?? (0, true))) is { } from && Place((end.Row ?? (MaxRow, true), end.Column ?? (MaxColumn, true))) is { } to
            ? new Cells(sheet, from, to) : null;
    }

    private void Say(((int At, bool Fixed)? Row, (int At, bool Fixed)? Column) first, ((int At, bool Fixed)? Row, (int At, bool Fixed)? Column)? last)
    {
        static string One(((int At, bool Fixed)? Row, (int At, bool Fixed)? Column) corner) =>
            (corner.Column is var (column, columnStays) ? (columnStays ? "$" : "") + XlsxWriter.ColumnName(column) : "")
            + (corner.Row is var (row, rowStays) ? (rowStays ? "$" : "") + (row + 1).ToString(CultureInfo.InvariantCulture) : "");
        _normal.Append(One(first));
        if (last is { } end)
            _normal.Append(':').Append(One(end));
    }

    /// <summary>The row and the column of a corner as the tokens have them: which are relative is said with the column.</summary>
    private static (int Row, int Column)? Place(((int At, bool Fixed)? Row, (int At, bool Fixed)? Column) corner) =>
        corner is (( <= MaxRow and var row, var rowStays), ( <= MaxColumn and var column, var columnStays))
            ? (row, column | (columnStays ? 0 : 0x4000) | (rowStays ? 0 : 0x8000)) : null;

    /// <summary>"$B$12", "B" or "12" at the place reached: its row and its column from 0, and whether each stays.</summary>
    private ((int At, bool Fixed)? Row, (int At, bool Fixed)? Column)? Corner(bool after = false)
    {
        _at += after ? 1 : 0;
        ((int, bool)? row, (int, bool)? column) = (null, null);
        var stays = Next == '$';
        _at += stays ? 1 : 0;
        if (char.IsAsciiLetter(Next))
        {
            var value = 0;
            while (char.IsAsciiLetter(Next) && value < 100_000)
                value = value * 26 + (_text[_at++] | 0x20) - 'a' + 1;
            column = (value - 1, stays);
            stays = Next == '$';
            _at += stays ? 1 : 0;
        }
        if (char.IsAsciiDigit(Next))
        {
            var value = 0;
            while (char.IsAsciiDigit(Next) && value < 100_000_000)
                value = value * 10 + _text[_at++] - '0';
            row = (value - 1, stays);
        }
        else if (stays)
        {
            return null;
        }
        return row is null && column is null ? null : (row, column);
    }

    /// <summary>A text as Excel keeps it: its length, whether its characters take two bytes, and they.</summary>
    internal static byte[] Characters(string text, bool shortLength)
    {
        var wide = text.Any(ch => ch > 0xFF);
        byte[] length = shortLength ? [(byte)text.Length] : [(byte)text.Length, (byte)(text.Length >> 8)];
        return [.. length, (byte)(wide ? 1 : 0), .. (wide ? Encoding.Unicode : Encoding.Latin1).GetBytes(text)];
    }

    // ───────────────────────── The tokens ─────────────────────────

    /// <summary>The operands that wait at most while the formula is worked out (OPERAND_COUNT).</summary>
    private static int Waiting(Node node)
    {
        switch (node)
        {
            case Unary unary:
                return Waiting(unary.Operand);
            case Binary binary:
                return Math.Max(Waiting(binary.Left), 1 + Waiting(binary.Right));
            case Call call:
                var (most, before) = (0, 0);
                foreach (var count in call.Arguments.Select(Waiting).Where(c => c > 0))
                    most = Math.Max(most, before++ + count);
                return most;
            default:
                return 1;
        }
    }

    private void Token(ReadOnlySpan<byte> token, int? size = null)
    {
        _tokens.AddRange(token);
        _size += size ?? token.Length;
    }

    /// <param name="want">What the place takes; a reference place takes values too.</param>
    /// <param name="inReference">A value worked out inside an argument that takes references: of several cells it isn't known which count.</param>
    private bool Add(Node node, Want want, bool inReference, int depth)
    {
        if (_size > MaxSize || depth > MaxNesting)
            return false;
        if (_array && want == Want.Value)
            want = Want.Array;
        // What an operator or a function that takes values works out.
        var inner = want == Want.Reference ? _array ? Want.Array : Want.Value : want;
        var inside = inner == Want.Value && (inReference || want == Want.Reference);
        switch (node)
        {
            case Constant constant:
                Token(constant.Token, constant.Size);
                break;
            case Constants constants:
                if (want == Want.Value)
                    return false;
                Token([0x60, 0, 0, 0, 0, 0, 0, 0], 15);
                _extra.AddRange(constants.Extra);
                if (_extra.Count > XlsFormulas.MaxRecord)
                    return false;
                break;
            case Cells cells:
                if (want == Want.Value && inReference && cells.Last is not null)
                    return false;
                Reference(cells, (int)want);
                break;
            case Unary { Token: 0x15 } brackets:
                if (!Add(brackets.Operand, want, inReference, depth))
                    return false;
                Token([0x15]);
                break;
            case Unary unary:
                if (!Add(unary.Operand, inner, inside, depth))
                    return false;
                Token([unary.Token]);
                break;
            case Binary binary:
                if (!Add(binary.Left, inner, inside, depth) || !Add(binary.Right, inner, inside, depth))
                    return false;
                Token([binary.Token]);
                break;
            case Call call:
                return Function(call, want, inner, inside, depth + 1);
        }
        return _size <= MaxSize;
    }

    private bool Function(Call call, Want want, Want inner, bool inside, int depth)
    {
        // More than one row or column from outside an array formula, where it isn't known what becomes of them.
        if (inside && (call.Name is "OFFSET" || call.Name is "ROW" or "COLUMN" && call.Arguments is [Cells { Last: not null }]))
            return false;
        var classes = Classes.GetValueOrDefault(call.Name, "V");
        // These give cells rather than values; of an array formula's choices the values are meant.
        var own = want == Want.Reference && (call.Name is "INDEX" or "OFFSET" || !_array && call.Name is "IF" or "CHOOSE") ? Want.Reference : inner;
        // The conditions that are known to be worked out for each cell where an array is meant.
        var each = inner != Want.Array || _array || classes is "V" or "A" || call.Name is "COUNTIF" or "SUMIF" or "MATCH";
        bool Argument(int index)
        {
            var (takes, loose) = classes[Math.Min(index, classes.Length - 1)] switch
            {
                'R' => (Want.Reference, false),
                'A' => (Want.Array, false),
                _ => each ? (inner, inside) : (Want.Value, true),
            };
            return Add(call.Arguments[index], takes, loose, depth);
        }
        if (call.Name is "IF" or "CHOOSE")
            return Choice(call, own, Argument);
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            if (!Argument(i))
                return false;
        }
        Named(call, own);
        return _size <= MaxSize;
    }

    private void Named(Call call, Want own)
    {
        if (call.Fixed)
            Token([(byte)(0x21 + (int)own), (byte)call.Number, (byte)(call.Number >> 8)]);
        else
            Token([(byte)(0x22 + (int)own), (byte)call.Arguments.Count, (byte)call.Number, (byte)(call.Number >> 8)]);
    }

    /// <summary>IF and CHOOSE with the jumps over the values that don't count (PtgAttrIf, PtgAttrChoose, PtgAttrGoto).</summary>
    private bool Choice(Call call, Want own, Func<int, bool> argument)
    {
        if (call.Arguments.Count < 2 || !argument(0))
            return false;
        var values = call.Arguments.Count - 1;
        var jump = _tokens.Count;
        Token(call.Name == "IF" ? [0x19, 0x02, 0, 0] : [0x19, 0x04, (byte)values, 0, .. new byte[(values + 1) * 2]]);
        var start = _tokens.Count;
        var ends = new List<int>();
        for (var i = 1; i <= values; i++)
        {
            if (!argument(i))
                return false;
            Token([0x19, 0x08, 0, 0]);
            ends.Add(_tokens.Count);
        }
        Named(call, own);
        void Set(int at, int value) => (_tokens[at], _tokens[at + 1]) = ((byte)value, (byte)(value >> 8));
        if (call.Name == "IF")
        {
            Set(jump + 2, ends[0] - start);
        }
        else
        {
            // All counted from the start of the table, the first being its size. [MS-XLS] words the others as if they were
            // counted from its end, which would jump into the middle of a value; LibreOffice writes them from the start too.
            Set(jump + 4, start - (jump + 4));
            for (var i = 0; i < values; i++)
                Set(jump + 6 + i * 2, ends[i] - (jump + 4));
        }
        foreach (var end in ends)
            Set(end - 2, _tokens.Count - end - 1);
        return _size <= MaxSize;
    }

    private void Reference(Cells cells, int kind)
    {
        Span<byte> data = stackalloc byte[11];
        var at = 0;
        void Word(Span<byte> to, int value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(to[at..], (ushort)value);
            at += 2;
        }
        var single = cells.Last is null;
        data[at++] = (byte)((single ? 0x24 : 0x25) + (cells.Sheet is null ? 0 : 0x16) + kind);
        if (cells.Sheet is { } sheet)
            Word(data, sheet);
        Word(data, cells.First.Row);
        if (cells.Last is { } last)
        {
            Word(data, last.Row);
            Word(data, cells.First.Column);
            Word(data, last.Column);
        }
        else
        {
            Word(data, cells.First.Column);
        }
        Token(data[..at], (single ? 7 : 13) + (cells.Sheet is null ? 0 : 2));
    }
}
