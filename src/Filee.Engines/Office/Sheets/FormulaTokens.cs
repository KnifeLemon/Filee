// The parsed formulas of Excel's binary formats (the tokens of [MS-XLS] and [MS-XLSB], in reverse Polish order) as the
// text Excel shows, which CellFormula reads: for the conditional formats of XLS and XLSB. Only what CellFormula works
// out is written; any other token gives null, and the rule is left out.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Filee.Engines.Office.Sheets;

/// <param name="biff8">Excel 97–2003's tokens (65,536 rows, 256 columns); otherwise those of XLSB.</param>
/// <param name="origin">The cell relative references are written for.</param>
/// <param name="sheet">The sheet a reference's sheet index (ixti) names, or null.</param>
/// <param name="name">The name a name's index stands for, or null.</param>
/// <param name="cells">For the formulas of cells (SheetFormulas): also the functions CellFormula doesn't work out.</param>
internal sealed class FormulaTokens(bool biff8, (int Row, int Column) origin, Func<int, string?>? sheet = null, Func<uint, string?>? name = null, bool cells = false)
{
    /// <summary>Characters written at most: more than a formula Excel can hold.</summary>
    private const int MaxLength = 16_384;

    /// <summary>Functions by number: their name and, for those that always take as many, their arguments.</summary>
    private static readonly (int Number, string Name, int Arguments)[] Numbered =
    [
        (0, "COUNT", -1), (1, "IF", -1), (2, "ISNA", 1), (3, "ISERROR", 1), (4, "SUM", -1), (5, "AVERAGE", -1), (6, "MIN", -1),
        (7, "MAX", -1), (8, "ROW", -1), (9, "COLUMN", -1), (24, "ABS", 1), (25, "INT", 1), (27, "ROUND", 2), (29, "INDEX", -1),
        (31, "MID", 3),
        (32, "LEN", 1), (34, "TRUE", 0), (35, "FALSE", 0), (36, "AND", -1), (37, "OR", -1), (38, "NOT", 1), (39, "MOD", 2),
        (64, "MATCH", -1), (65, "DATE", 3), (67, "DAY", 1), (68, "MONTH", 1), (69, "YEAR", 1), (70, "WEEKDAY", -1), (74, "NOW", 0),
        (82, "SEARCH", -1), (101, "HLOOKUP", -1), (102, "VLOOKUP", -1), (112, "LOWER", 1), (113, "UPPER", 1), (115, "LEFT", -1), (116, "RIGHT", -1), (117, "EXACT", 2),
        (118, "TRIM", 1), (124, "FIND", -1), (126, "ISERR", 1), (127, "ISTEXT", 1), (128, "ISNUMBER", 1), (129, "ISBLANK", 1),
        (169, "COUNTA", -1), (190, "ISNONTEXT", 1), (198, "ISLOGICAL", 1), (212, "ROUNDUP", 2), (213, "ROUNDDOWN", 2), (221, "TODAY", 0),
        (285, "FLOOR", 2), (325, "LARGE", 2), (326, "SMALL", 2), (346, "COUNTIF", 2), (347, "COUNTBLANK", 1), (420, "ISEVEN", 1),
        (421, "ISODD", 1), (449, "EDATE", 2), (450, "EOMONTH", 2), (480, "IFERROR", 2), (481, "COUNTIFS", -1),
    ];

    /// <summary>The other functions of the cells' formulas ([MS-XLS] 2.5.198.17).</summary>
    private static readonly (int Number, string Name, int Arguments)[] OfCells =
    [
        (10, "NA", 0), (11, "NPV", -1), (12, "STDEV", -1), (15, "SIN", 1), (16, "COS", 1), (17, "TAN", 1), (18, "ATAN", 1), (19, "PI", 0), (20, "SQRT", 1),
        (21, "EXP", 1), (22, "LN", 1), (23, "LOG10", 1), (26, "SIGN", 1), (28, "LOOKUP", -1), (30, "REPT", 2), (33, "VALUE", 1), (46, "VAR", -1), (48, "TEXT", 2),
        (56, "PV", -1), (57, "FV", -1), (58, "NPER", -1), (59, "PMT", -1), (60, "RATE", -1), (62, "IRR", -1), (63, "RAND", 0), (66, "TIME", 3), (71, "HOUR", 1),
        (72, "MINUTE", 1), (73, "SECOND", 1), (76, "ROWS", 1), (77, "COLUMNS", 1), (78, "OFFSET", -1), (97, "ATAN2", 2), (98, "ASIN", 1), (99, "ACOS", 1),
        (100, "CHOOSE", -1), (109, "LOG", -1), (114, "PROPER", 1), (119, "REPLACE", 4), (120, "SUBSTITUTE", -1), (142, "SLN", 3), (167, "IPMT", -1), (168, "PPMT", -1),
        (183, "PRODUCT", -1), (184, "FACT", 1), (193, "STDEVP", -1), (194, "VARP", -1), (197, "TRUNC", -1), (216, "RANK", -1), (220, "DAYS360", -1), (227, "MEDIAN", -1),
        (228, "SUMPRODUCT", -1), (229, "SINH", 1), (230, "COSH", 1), (231, "TANH", 1), (269, "AVEDEV", -1), (279, "EVEN", 1), (288, "CEILING", 2), (298, "ODD", 1),
        (330, "MODE", -1), (336, "CONCATENATE", -1), (337, "POWER", 2), (342, "RADIANS", 1), (343, "DEGREES", 1), (344, "SUBTOTAL", -1), (345, "SUMIF", -1),
        (359, "HYPERLINK", -1), (482, "SUMIFS", -1), (483, "AVERAGEIF", -1), (484, "AVERAGEIFS", -1),
    ];

    private static readonly Dictionary<int, (string Name, int Arguments)> AllFunctions = Numbered.Concat(OfCells).ToDictionary(f => f.Number, f => (f.Name, f.Arguments));

    private readonly Dictionary<int, (string Name, int Arguments)> _functions = cells ? AllFunctions : Functions;

    private static readonly Dictionary<int, (string Name, int Arguments)> Functions = Numbered.ToDictionary(f => f.Number, f => (f.Name, f.Arguments));

    private static readonly Dictionary<string, (int Number, int Arguments)> Numbers = Numbered.Concat(OfCells).ToDictionary(f => f.Name, f => (f.Number, f.Arguments), StringComparer.Ordinal);

    /// <summary>The number of a function of cells and, when it always takes as many, its arguments (-1 when not); null for an unknown one.</summary>
    public static (int Number, int Arguments)? Function(string name) => Numbers.TryGetValue(name, out var function) ? function : null;

    private static readonly string[] Operators = ["+", "-", "*", "/", "^", "&", "<", "<=", "=", ">=", ">", "<>"];

    /// <summary>How closely what a text says is bound: an operand of a closer operator needs brackets.</summary>
    private static int Binding(string op) => op switch { "^" => 5, "*" or "/" => 4, "+" or "-" => 3, "&" => 2, _ => 1 };

    private const int Whole = 9;

    private int MaxRow => biff8 ? 0xFFFF : SheetPagination.MaxRow;
    private int MaxColumn => biff8 ? 0xFF : SheetPagination.MaxColumn;

    /// <summary>The formula's text, without "="; null when a token isn't one CellFormula reads or the bytes don't add up.</summary>
    /// <param name="extra">The constants of its arrays (RgbExtra), which follow the tokens.</param>
    public string? Text(ReadOnlySpan<byte> rgce, ReadOnlySpan<byte> extra = default)
    {
        var stack = new Stack<(string Text, int Binding)>();
        var at = 0;
        var length = 0;
        while (at < rgce.Length)
        {
            var token = rgce[at++];
            // Tokens from 0x20 on come in three classes, which only say what kind of value is meant.
            var id = token >= 0x40 ? token & 0x1F | 0x20 : token;
            var rest = rgce[at..];
            (string Text, int Binding)? operand = null;
            switch (id)
            {
                case >= 0x03 and <= 0x0E:
                    if (stack.Count < 2)
                        return null;
                    var (right, left) = (stack.Pop(), stack.Pop());
                    var op = Operators[id - 3];
                    var binding = Binding(op);
                    operand = ($"{Bracketed(left, binding)}{op}{Bracketed(right, binding + 1)}", binding);
                    break;
                case 0x12 or 0x13 or 0x14:
                    if (stack.Count < 1)
                        return null;
                    var signed = stack.Pop();
                    operand = id == 0x14 ? (Bracketed(signed, 7) + "%", 7) : ((id == 0x12 ? "+" : "-") + Bracketed(signed, 6), 6);
                    break;
                case 0x15:
                    if (stack.Count < 1)
                        return null;
                    operand = ($"({stack.Pop().Text})", Whole);
                    break;
                case 0x16:
                    operand = ("", Whole);
                    break;
                case 0x17:
                    if (String(rest, out var taken) is not { } text)
                        return null;
                    at += taken;
                    operand = ('"' + text.Replace("\"", "\"\"", StringComparison.Ordinal) + '"', Whole);
                    break;
                case 0x19:
                    if (rest.Length < 3)
                        return null;
                    at += 3;
                    if (rest[0] == 0x04) // CHOOSE's jumps, one for each value and one for the end
                    {
                        if (!cells)
                            return null;
                        at += (BinaryPrimitives.ReadUInt16LittleEndian(rest[1..]) + 1) * 2;
                        if (at > rgce.Length)
                            return null;
                        continue;
                    }
                    if ((rest[0] & 0x10) == 0)
                        continue; // spaces and jumps, which say nothing about the value
                    if (stack.Count < 1)
                        return null;
                    operand = ($"SUM({stack.Pop().Text})", Whole);
                    break;
                case 0x1C when rest.Length >= 1 && ErrorName(rest[0]) is { } error:
                    at++;
                    operand = (error, Whole);
                    break;
                case 0x1D when rest.Length >= 1:
                    at++;
                    operand = (rest[0] != 0 ? "TRUE" : "FALSE", Whole);
                    break;
                case 0x1E when rest.Length >= 2:
                    at += 2;
                    operand = (BinaryPrimitives.ReadUInt16LittleEndian(rest).ToString(CultureInfo.InvariantCulture), Whole);
                    break;
                case 0x1F when rest.Length >= 8 && double.IsFinite(BinaryPrimitives.ReadDoubleLittleEndian(rest)):
                    at += 8;
                    operand = (BinaryPrimitives.ReadDoubleLittleEndian(rest).ToString("R", CultureInfo.InvariantCulture), Whole);
                    break;
                case 0x20 when cells && biff8 && rest.Length >= 7:
                    at += 7;
                    if (Constants(ref extra) is not { } constants)
                        return null;
                    operand = (constants, Whole);
                    break;
                case 0x21 when rest.Length >= 2:
                    at += 2;
                    if (!_functions.TryGetValue(BinaryPrimitives.ReadUInt16LittleEndian(rest), out var fixedOne) || fixedOne.Arguments < 0
                        || Call(stack, fixedOne.Name, fixedOne.Arguments) is not { } called)
                        return null;
                    operand = (called, Whole);
                    break;
                case 0x22 when rest.Length >= 3:
                    at += 3;
                    if (!_functions.TryGetValue(BinaryPrimitives.ReadUInt16LittleEndian(rest[1..]), out var function)
                        || Call(stack, function.Name, rest[0] & 0x7F) is not { } varying)
                        return null;
                    operand = (varying, Whole);
                    break;
                case 0x23 when rest.Length >= 4:
                    at += 4;
                    if (name?.Invoke(BinaryPrimitives.ReadUInt32LittleEndian(rest)) is not { } defined)
                        return null;
                    operand = (defined, Whole);
                    break;
                case 0x24 or 0x2C or 0x3A or 0x25 or 0x2D or 0x3B:
                    var sheetName = "";
                    if (id is 0x3A or 0x3B)
                    {
                        if (rest.Length < 2 || sheet?.Invoke(BinaryPrimitives.ReadUInt16LittleEndian(rest)) is not { } other)
                            return null;
                        sheetName = $"'{other.Replace("'", "''", StringComparison.Ordinal)}'!";
                        rest = rest[2..];
                        at += 2;
                    }
                    var area = id is 0x25 or 0x2D or 0x3B;
                    var size = (biff8 ? 4 : 6) * (area ? 2 : 1);
                    if (rest.Length < size || Reference(rest[..size], area, offsets: id is 0x2C or 0x2D) is not { } reference)
                        return null;
                    at += size;
                    operand = (sheetName + reference, Whole);
                    break;
                case 0x2A or 0x2B:
                    size = (biff8 ? 4 : 6) * (id == 0x2B ? 2 : 1);
                    if (rest.Length < size)
                        return null;
                    at += size;
                    operand = ("#REF!", Whole);
                    break;
            }
            if (operand is not { } made)
                return null;
            length += made.Text.Length;
            if (made.Text.Length > MaxLength || length > MaxLength * 64)
                return null;
            stack.Push(made);
        }
        return stack is { Count: 1 } && stack.Peek().Text is { Length: > 0 } whole ? whole : null;
    }

    private static string Bracketed((string Text, int Binding) operand, int needed) => operand.Binding >= needed ? operand.Text : $"({operand.Text})";

    private static string? Call(Stack<(string Text, int Binding)> stack, string function, int count)
    {
        if (count > stack.Count)
            return null;
        var arguments = new string[count];
        for (var i = count - 1; i >= 0; i--)
            arguments[i] = stack.Pop().Text;
        return $"{function}({string.Join(',', arguments)})";
    }

    /// <summary>The next PtgExtraArray as "{1,2;3,4}"; null for an empty value or an error in it, which SheetFormulas doesn't write.</summary>
    private static string? Constants(ref ReadOnlySpan<byte> extra)
    {
        if (extra.Length < 3)
            return null;
        var (columns, rows) = (extra[0] + 1, BinaryPrimitives.ReadUInt16LittleEndian(extra[1..]) + 1);
        extra = extra[3..];
        var text = new StringBuilder("{");
        for (var i = 0; i < columns * rows; i++)
        {
            if (extra.Length < 4 || text.Length > MaxLength)
                return null;
            text.Append(i == 0 ? "" : i % columns == 0 ? ";" : ",");
            var size = 9;
            if (extra[0] == 0x02)
            {
                var (count, wide) = (BinaryPrimitives.ReadUInt16LittleEndian(extra[1..]), (extra[3] & 0x01) != 0);
                size = 4 + (wide ? count * 2 : count);
                if (extra.Length < size)
                    return null;
                text.Append('"').Append((wide ? Encoding.Unicode : Encoding.Latin1).GetString(extra[4..size]).Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
            }
            else if (extra.Length < size)
            {
                return null;
            }
            else if (extra[0] == 0x01 && BinaryPrimitives.ReadDoubleLittleEndian(extra[1..]) is var number && double.IsFinite(number))
            {
                text.Append(number.ToString("R", CultureInfo.InvariantCulture));
            }
            else if (extra[0] == 0x04)
            {
                text.Append(extra[1] != 0 ? "TRUE" : "FALSE");
            }
            else
            {
                return null;
            }
            extra = extra[size..];
        }
        return text.Append('}').ToString();
    }

    private string? String(ReadOnlySpan<byte> data, out int taken)
    {
        taken = 2;
        if (data.Length < 2)
            return null;
        // BIFF8: a byte of length and one that says whether characters take one byte or two.
        var wide = !biff8 || (data[1] & 0x01) != 0;
        var count = biff8 ? data[0] : BinaryPrimitives.ReadUInt16LittleEndian(data);
        var bytes = wide ? count * 2 : count;
        if (data.Length < 2 + bytes)
            return null;
        taken = 2 + bytes;
        return (wide ? Encoding.Unicode : Encoding.Latin1).GetString(data.Slice(2, bytes));
    }

    private static string? ErrorName(byte code) => code switch
    {
        0x00 => "#NULL!",
        0x07 => "#DIV/0!",
        0x0F => "#VALUE!",
        0x17 => "#REF!",
        0x1D => "#NAME?",
        0x24 => "#NUM!",
        0x2A => "#N/A",
        _ => null,
    };

    /// <param name="offsets">Relative rows and columns are offsets from the origin, not places.</param>
    private string? Reference(ReadOnlySpan<byte> data, bool area, bool offsets)
    {
        var step = biff8 ? 2 : 4;
        long Row(ReadOnlySpan<byte> from) => biff8 ? BinaryPrimitives.ReadUInt16LittleEndian(from) : BinaryPrimitives.ReadUInt32LittleEndian(from);
        var (top, bottom) = (Row(data), area ? Row(data[step..]) : Row(data));
        var columns = data[(area ? step * 2 : step)..];
        var (left, right) = (BinaryPrimitives.ReadUInt16LittleEndian(columns), BinaryPrimitives.ReadUInt16LittleEndian(area ? columns[2..] : columns));
        if (Corner(top, left) is not { } first || Corner(bottom, right) is not { } last)
            return null;
        if (!area)
            return first.Column + first.Row;
        if (!offsets && top == 0 && bottom == MaxRow)
            return $"{first.Column}:{last.Column}";
        if (!offsets && (left & 0x3FFF) == 0 && (right & 0x3FFF) == MaxColumn)
            return $"{first.Row}:{last.Row}";
        return $"{first.Column}{first.Row}:{last.Column}{last.Row}";

        (string Column, string Row)? Corner(long row, int packed)
        {
            // Bit 14: the column is relative; bit 15: the row is.
            var column = packed & 0x3FFF;
            var (columnMoves, rowMoves) = ((packed & 0x4000) != 0, (packed & 0x8000) != 0);
            if (offsets && rowMoves)
            {
                row = origin.Row + (biff8 ? (short)row : (int)row > MaxRow / 2 ? (int)row - MaxRow - 1 : (int)row);
                // Past the edge Excel goes on at the other one. In a sheet of 65,536 rows that is another row than here.
                if (row < 0 && !biff8)
                    row += MaxRow + 1;
            }
            if (offsets && columnMoves)
            {
                column = origin.Column + (biff8 ? (sbyte)(byte)column : column > MaxColumn / 2 ? column - MaxColumn - 1 : column);
                if (column < 0 && !biff8)
                    column += MaxColumn + 1;
            }
            if (row < 0 || row > MaxRow || column < 0 || column > MaxColumn)
                return null;
            return ((columnMoves ? "" : "$") + Letters(column), (rowMoves ? "" : "$") + (row + 1).ToString(CultureInfo.InvariantCulture));
        }
    }

    private static string Letters(int column)
    {
        var letters = "";
        for (var value = column + 1; value > 0; value = (value - 1) / 26)
            letters = (char)('A' + (value - 1) % 26) + letters;
        return letters;
    }
}
