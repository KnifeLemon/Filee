// Formulas as the tokens Excel 97–2003 keeps them in ([MS-XLS] 2.2.2: reverse Polish order), for the conditional formats
// XlsWriter writes; FormulaTokens reads them back. The formula is one CellFormula reads, so every part of it is known;
// what BIFF8 has no token for, or only through an add-in or another sheet, gives null.
//
// An operand comes in one of two classes here: a value (the cell's content) or a reference (the cells themselves).
// Which one a function takes is part of its definition: Excel takes a file with the wrong ones for damaged.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static class FormulaTokenWriter
{
    /// <summary>Bytes of a formula at most: both of a rule fit its record then.</summary>
    private const int MaxLength = 3_000;

    private const int MaxRow = 0xFFFF, MaxColumn = 0xFF;

    /// <summary>
    /// The functions BIFF8 has: number, arguments when it always has as many (-1 when not), and what the arguments are: V a value,
    /// R a reference; the last letter goes on for the rest.
    /// </summary>
    private static readonly Dictionary<string, (int Number, int Arguments, string Classes)> Functions = new(StringComparer.Ordinal)
    {
        ["COUNT"] = (0, -1, "R"),
        ["IF"] = (1, -1, "VRR"),
        ["ISNA"] = (2, 1, "V"),
        ["ISERROR"] = (3, 1, "V"),
        ["SUM"] = (4, -1, "R"),
        ["AVERAGE"] = (5, -1, "R"),
        ["MIN"] = (6, -1, "R"),
        ["MAX"] = (7, -1, "R"),
        ["ROW"] = (8, -1, "R"),
        ["COLUMN"] = (9, -1, "R"),
        ["ABS"] = (24, 1, "V"),
        ["INT"] = (25, 1, "V"),
        ["ROUND"] = (27, 2, "V"),
        ["INDEX"] = (29, -1, "RV"),
        ["MID"] = (31, 3, "V"),
        ["LEN"] = (32, 1, "V"),
        ["TRUE"] = (34, 0, "V"),
        ["FALSE"] = (35, 0, "V"),
        ["AND"] = (36, -1, "R"),
        ["OR"] = (37, -1, "R"),
        ["NOT"] = (38, 1, "V"),
        ["MOD"] = (39, 2, "V"),
        ["MATCH"] = (64, -1, "VRR"),
        ["DATE"] = (65, 3, "V"),
        ["DAY"] = (67, 1, "V"),
        ["MONTH"] = (68, 1, "V"),
        ["YEAR"] = (69, 1, "V"),
        ["WEEKDAY"] = (70, -1, "V"),
        ["NOW"] = (74, 0, "V"),
        ["SEARCH"] = (82, -1, "V"),
        ["HLOOKUP"] = (101, -1, "VRRV"),
        ["VLOOKUP"] = (102, -1, "VRRV"),
        ["LOWER"] = (112, 1, "V"),
        ["UPPER"] = (113, 1, "V"),
        ["LEFT"] = (115, -1, "V"),
        ["RIGHT"] = (116, -1, "V"),
        ["EXACT"] = (117, 2, "V"),
        ["TRIM"] = (118, 1, "V"),
        ["FIND"] = (124, -1, "V"),
        ["ISERR"] = (126, 1, "V"),
        ["ISTEXT"] = (127, 1, "V"),
        ["ISNUMBER"] = (128, 1, "V"),
        ["ISBLANK"] = (129, 1, "V"),
        ["COUNTA"] = (169, -1, "R"),
        ["ISNONTEXT"] = (190, 1, "V"),
        ["ISLOGICAL"] = (198, 1, "V"),
        ["ROUNDUP"] = (212, 2, "V"),
        ["ROUNDDOWN"] = (213, 2, "V"),
        ["TODAY"] = (221, 0, "V"),
        ["FLOOR"] = (285, 2, "V"),
        ["LARGE"] = (325, 2, "RV"),
        ["SMALL"] = (326, 2, "RV"),
        ["COUNTIF"] = (346, 2, "RV"),
        ["COUNTBLANK"] = (347, 1, "R"),
    };

    /// <summary>The operators in the order of their tokens, from 0x03 on.</summary>
    private static readonly string[] Operators = ["+", "-", "*", "/", "^", "&", "<", "<=", "=", ">=", ">", "<>"];

    /// <summary>The tokens of a formula whose value counts; null when BIFF8 can't hold it.</summary>
    /// <param name="origin">The cell its relative references are written for.</param>
    /// <param name="absolute">Only absolute references are allowed.</param>
    public static byte[]? Write(string text, (int Row, int Column) origin, bool absolute = false, bool value = true)
    {
        var data = new List<byte>();
        return CellFormula.Parse(text, origin) is { } formula && Add(data, formula, value, absolute) && data.Count <= MaxLength ? [.. data] : null;
    }

    /// <summary>How closely a part is bound: one bound less closely than its operator needs brackets, which are a token too.</summary>
    private static int Binding(FormulaNode node) => node switch
    {
        BinaryNode binary => binary.Operator switch { "^" => 5, "*" or "/" => 4, "+" or "-" => 3, "&" => 2, _ => 1 },
        UnaryNode { Operator: '%' } => 7,
        UnaryNode => 6,
        _ => 9,
    };

    private static bool Bracketed(List<byte> data, FormulaNode node, int needed, bool absolute)
    {
        if (!Add(data, node, value: true, absolute))
            return false;
        if (Binding(node) < needed)
            data.Add(0x15);
        return true;
    }

    /// <param name="value">The value is meant rather than the reference.</param>
    private static bool Add(List<byte> data, FormulaNode node, bool value, bool absolute)
    {
        if (data.Count > MaxLength)
            return false;
        // The class is in the token: 0x20 more for a value.
        var kind = value ? 0x20 : 0;
        switch (node)
        {
            case NumberNode { Value: >= 0 and <= ushort.MaxValue } whole when whole.Value == Math.Floor(whole.Value):
                data.AddRange([0x1E, (byte)(int)whole.Value, (byte)((int)whole.Value >> 8)]);
                return true;
            case NumberNode number when double.IsFinite(number.Value):
                data.AddRange([0x1F, .. BitConverter.GetBytes(number.Value)]);
                return true;
            case TextNode { Value.Length: <= 255 } text:
                var wide = text.Value.Any(ch => ch > 0xFF);
                data.AddRange([0x17, (byte)text.Value.Length, (byte)(wide ? 1 : 0), .. (wide ? Encoding.Unicode : Encoding.Latin1).GetBytes(text.Value)]);
                return true;
            case BooleanNode flag:
                data.AddRange([0x1D, (byte)(flag.Value ? 1 : 0)]);
                return true;
            case ErrorNode error when XlsWriter.ErrorCode(error.Value) is { } code:
                data.AddRange([0x1C, code]);
                return true;
            case MissingNode:
                data.Add(0x16);
                return true;
            case UnaryNode unary:
                if (!Bracketed(data, unary.Operand, unary.Operator == '%' ? 7 : 6, absolute))
                    return false;
                data.Add((byte)(unary.Operator switch { '+' => 0x12, '-' => 0x13, _ => 0x14 }));
                return true;
            case BinaryNode binary when Array.IndexOf(Operators, binary.Operator) is >= 0 and var op:
                if (!Bracketed(data, binary.Left, Binding(binary), absolute) || !Bracketed(data, binary.Right, Binding(binary) + 1, absolute))
                    return false;
                data.Add((byte)(0x03 + op));
                return true;
            // Several cells where one value is meant are another formula in a rule than in a cell.
            case ReferenceNode { Sheet: null } reference when reference.Single || !value:
                return (reference.Absolute || !absolute) && Reference(data, reference, kind);
            case CallNode { Name: "IF" } call when call.Arguments.Count is 2 or 3:
                return Choice(data, call, kind, absolute);
            case CallNode call when Functions.TryGetValue(call.Name, out var function) && call.Arguments.Count <= 30:
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    if (!Add(data, call.Arguments[i], function.Classes[Math.Min(i, function.Classes.Length - 1)] == 'V', absolute))
                        return false;
                }
                if (function.Arguments >= 0 && function.Arguments != call.Arguments.Count)
                    return false;
                // These all give a value; only INDEX and IF can give cells.
                if (call.Name != "INDEX")
                    kind = 0x20;
                data.AddRange(function.Arguments >= 0 ? [(byte)(0x21 + kind)] : [(byte)(0x22 + kind), (byte)call.Arguments.Count]);
                data.AddRange([(byte)function.Number, (byte)(function.Number >> 8)]);
                return true;
            default:
                return false;
        }
    }

    /// <summary>IF, with the jumps past the part that doesn't count (PtgAttrIf, PtgAttrGoto).</summary>
    private static bool Choice(List<byte> data, CallNode call, int kind, bool absolute)
    {
        List<byte> whenTrue = [], whenFalse = [];
        if (!Add(data, call.Arguments[0], value: true, absolute) || !Add(whenTrue, call.Arguments[1], value: false, absolute)
            || call.Arguments.Count > 2 && !Add(whenFalse, call.Arguments[2], value: false, absolute)
            || data.Count + whenTrue.Count + whenFalse.Count > MaxLength)
            return false;
        static byte[] Jump(int token, int bytes) => [0x19, (byte)token, (byte)bytes, (byte)(bytes >> 8)];
        data.AddRange(Jump(0x02, whenTrue.Count + 4));
        data.AddRange(whenTrue);
        if (call.Arguments.Count > 2)
        {
            data.AddRange(Jump(0x08, whenFalse.Count + 4 + 4 - 1)); // over the other part, its own jump and IF's token
            data.AddRange(whenFalse);
        }
        data.AddRange(Jump(0x08, 4 - 1));
        data.AddRange([(byte)(0x22 + kind), (byte)call.Arguments.Count, 1, 0]);
        return true;
    }

    /// <summary>PtgRef, PtgArea, or PtgRefN and PtgAreaN with offsets from the cell a rule is worked out for.</summary>
    private static bool Reference(List<byte> data, ReferenceNode reference, int kind)
    {
        // A whole column ends at this sheet's last row, a whole row at its last column.
        static ReferencePart End(ReferencePart first, ReferencePart last, int end, int here) =>
            first is { Relative: false, Value: 0 } && last is { Relative: false } && last.Value == end ? last with { Value = here } : last;
        var (bottom, right) = (End(reference.Top, reference.Bottom, SheetPagination.MaxRow, MaxRow), End(reference.Left, reference.Right, SheetPagination.MaxColumn, MaxColumn));
        static bool Fits(ReferencePart part, int end, int reach) => part.Relative ? part.Value >= -reach && part.Value < reach : part.Value >= 0 && part.Value <= end;
        if (!Fits(reference.Top, MaxRow, 0x8000) || !Fits(bottom, MaxRow, 0x8000) || !Fits(reference.Left, MaxColumn, 0x80) || !Fits(right, MaxColumn, 0x80))
            return false;
        static int Column(ReferencePart column, ReferencePart row) => column.Value & 0xFF | (column.Relative ? 0x4000 : 0) | (row.Relative ? 0x8000 : 0);
        data.Add((byte)((reference.Single ? 0x24 : 0x25) + (reference.Absolute ? 0 : 0x08) + kind));
        Span<byte> bytes = stackalloc byte[8];
        var at = 0;
        foreach (var part in reference.Single ? [reference.Top.Value, Column(reference.Left, reference.Top)]
            : (ReadOnlySpan<int>)[reference.Top.Value, bottom.Value, Column(reference.Left, reference.Top), Column(right, bottom)])
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes[at..], unchecked((ushort)part));
            at += 2;
        }
        data.AddRange(bytes[..at]);
        return true;
    }
}
