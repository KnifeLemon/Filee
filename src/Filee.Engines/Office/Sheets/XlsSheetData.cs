// Filters and data validations of an XLS sheet ([MS-XLS] AutoFilter, DVal and Dv; BIFF8 only): read for another
// spreadsheet, validations also written. The range of a filter is in the built-in name _FilterDatabase. Filters aren't
// written: their buttons are drawing objects of their own kind.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Office.Sheets;

internal static class XlsSheetData
{
    public const int AutoFilterInfo = 0x009D, AutoFilter = 0x009E, AutoFilter12 = 0x087E, DVal = 0x01B2, Dv = 0x01BE;

    /// <summary>Ranges one Dv record holds at most.</summary>
    private const int MaxRanges = 432;

    /// <summary>The criteria of an AutoFilter record; null for ones it doesn't make sense of.</summary>
    public static FilterColumn? Column(ReadOnlySpan<byte> data)
    {
        if (data.Length < 24)
            return null;
        var column = new FilterColumn(BinaryPrimitives.ReadUInt16LittleEndian(data));
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        if ((flags & 0x10) != 0)
            return column with { Top = new FilterTop(flags >> 7, (flags & 0x20) == 0, (flags & 0x40) != 0, null) };
        var tests = new List<FilterTest>();
        var strings = 24;
        for (var i = 0; i < 2; i++)
        {
            var operand = data.Slice(4 + i * 10, 10);
            string? value;
            switch (operand[0])
            {
                case 0x00:
                    continue;
                case 0x02:
                    value = SheetValidations.Text(Rk(BinaryPrimitives.ReadUInt32LittleEndian(operand[2..])));
                    break;
                case 0x04:
                    value = SheetValidations.Text(BinaryPrimitives.ReadDoubleLittleEndian(operand[2..]));
                    break;
                case 0x06: // its text follows the operands: a flag byte, then the characters
                    var length = operand[6];
                    if (strings >= data.Length)
                        return null;
                    var wide = (data[strings] & 0x01) != 0;
                    var bytes = length * (wide ? 2 : 1);
                    if (strings + 1 + bytes > data.Length)
                        return null;
                    value = (wide ? Encoding.Unicode : Encoding.Latin1).GetString(data.Slice(strings + 1, bytes));
                    strings += 1 + bytes;
                    break;
                case 0x08 when operand[3] == 0:
                    value = operand[2] != 0 ? "TRUE" : "FALSE";
                    break;
                case 0x0C:
                    column = column with { Blank = true };
                    continue;
                case 0x0E:
                    tests.Add(new FilterTest("notEqual", " "));
                    continue;
                default:
                    return null;
            }
            if (operand[1] is < 1 or > 6)
                return null;
            tests.Add(new FilterTest(SheetFilters.Operators[operand[1] - 1], value));
        }
        // Empty cells or something else: only a list of texts says both.
        if (column.Blank && tests.Count > 0)
            return null;
        return column with { Tests = tests, Both = (flags & 0x03) == 0 };
    }

    /// <summary>A number packed into four bytes (RkNumber).</summary>
    private static double Rk(uint rk)
    {
        var value = (rk & 0x02) != 0 ? (int)rk >> 2 : BitConverter.Int64BitsToDouble((long)(rk & 0xFFFFFFFC) << 32);
        return (rk & 0x01) != 0 ? value / 100 : value;
    }

    /// <summary>A Dv record; null for one that ends too early or says nothing known.</summary>
    /// <param name="words">Puts a formula into words, for the cell its relative references count from.</param>
    public static SheetValidation? Validation(ReadOnlySpan<byte> data, Func<byte[], byte[], (int Row, int Column), string?> words)
    {
        if (data.Length < 4)
            return null;
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var at = 4;
        var texts = new string[4];
        for (var i = 0; i < 4; i++)
        {
            if (at + 3 > data.Length)
                return null;
            var count = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
            var wide = (data[at + 2] & 0x01) != 0;
            var bytes = count * (wide ? 2 : 1);
            if (at + 3 + bytes > data.Length)
                return null;
            texts[i] = (wide ? Encoding.Unicode : Encoding.Latin1).GetString(data.Slice(at + 3, bytes));
            at += 3 + bytes;
        }
        var formulas = new byte[2][];
        for (var i = 0; i < 2; i++)
        {
            if (at + 4 > data.Length)
                return null;
            var length = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
            if (at + 4 + length > data.Length)
                return null;
            formulas[i] = data.Slice(at + 4, length).ToArray();
            at += 4 + length;
        }
        if (at + 2 > data.Length)
            return null;
        var ranges = new List<CellRange>();
        int U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        for (var left = U16(data[at..]); left > 0 && at + 10 <= data.Length; left--, at += 8)
        {
            var area = data.Slice(at + 2, 8);
            var range = new CellRange(U16(area), U16(area[4..]), U16(area[2..]), U16(area[6..]));
            if (range.Bottom >= range.Top && range.Right >= range.Left && range.Right <= 0xFF)
                ranges.Add(range);
        }
        if (ranges.Count == 0)
            return null;
        var from = SheetRules.Corner(ranges);
        string? Words(byte[] formula) => formula.Length == 0 ? null : words(formula, [], from);
        return SheetValidations.Create(flags, ranges, Words(formulas[0]), Words(formulas[1]), from, (texts[0], texts[2]), (texts[1], texts[3]));
    }

    /// <summary>The validations of a sheet as records (a DVal and its Dvs); the ones BIFF8 can't say are counted.</summary>
    /// <param name="formulas">Writes for Excel.</param>
    /// <param name="clip">The part of a range on this format's smaller sheet, or null.</param>
    public static List<(int Id, byte[] Data)> Records(Workbook book, Worksheet sheet, SheetFormulas formulas, Func<CellRange, CellRange?> clip)
    {
        var records = new List<(int, byte[])>();
        if (sheet.Validations.Count == 0)
            return records;
        // Ranges off this sheet are gone with their cells.
        var parts = sheet.Validations.SelectMany(v => v.Ranges.Select(clip).OfType<CellRange>().Chunk(MaxRanges).Select(ranges => v with { Ranges = ranges }));
        foreach (var validation in SheetValidations.Written(book, parts, formulas, ods: false))
        {
            if (Tokens(validation, validation.First) is not { } first || Tokens(validation, validation.Second) is not { } second || records.Count >= SheetValidations.Max)
            {
                book.LeaveOut(SpreadsheetConverter.ValidationPart);
                continue;
            }
            records.Add((Dv,
            [
                .. BitConverter.GetBytes(SheetValidations.Flags(validation)),
                .. Text(validation.PromptTitle, SheetValidations.MaxTitle), .. Text(validation.ErrorTitle, SheetValidations.MaxTitle),
                .. Text(validation.Prompt, SheetValidations.MaxPrompt), .. Text(validation.Error, SheetValidations.MaxError),
                .. U16(first.Length), 0, 0, .. first, .. U16(second.Length), 0, 0, .. second,
                .. U16(validation.Ranges.Count), .. validation.Ranges.SelectMany(r => (byte[])[.. U16(r.Top), .. U16(r.Bottom), .. U16(r.Left), .. U16(r.Right)]),
            ]));
        }
        if (records.Count == 0)
            return records;
        // The window for the prompt sits nowhere yet, and no button is shown.
        records.Insert(0, (DVal, [0, 0, .. new byte[8], 0xFF, 0xFF, 0xFF, 0xFF, .. BitConverter.GetBytes(records.Count)]));
        return records;

        static byte[] U16(int value) => [(byte)value, (byte)(value >> 8)];

        // No text is one character 0, as Excel writes it.
        static byte[] Text(string? text, int most)
        {
            text = SheetValidations.Cut(text, most) ?? "\0";
            return text.Any(ch => ch > 0xFF) ? [.. U16(text.Length), 1, .. Encoding.Unicode.GetBytes(text)] : [.. U16(text.Length), 0, .. Encoding.Latin1.GetBytes(text)];
        }
    }

    /// <summary>A formula of a validation as tokens, [] for none; null when BIFF8 can't say it.</summary>
    private static byte[]? Tokens(SheetValidation validation, string? formula)
    {
        if (formula is null)
            return [];
        if (SheetValidations.Entries(validation) is { } entries)
        {
            // One text with the entries apart by a character 0.
            var text = string.Join('\0', entries);
            var wide = text.Any(ch => ch > 0xFF);
            return text.Length > 255 ? null : [0x17, (byte)text.Length, (byte)(wide ? 1 : 0), .. (wide ? Encoding.Unicode : Encoding.Latin1).GetBytes(text)];
        }
        return FormulaTokenWriter.Write(formula, validation.From, value: validation.Type != "list");
    }
}
