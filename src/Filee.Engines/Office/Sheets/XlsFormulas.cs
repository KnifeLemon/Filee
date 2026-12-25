// The formulas of a sheet as XlsWriter writes them: what goes into the FORMULA record of a cell after its value
// (CellFormulaTokens), and the ARRAY record of an array formula, whose other cells point to its first (PtgExp).

namespace Filee.Engines.Office.Sheets;

internal static class XlsFormulas
{
    /// <summary>Bytes a record holds at most.</summary>
    public const int MaxRecord = 8_224;

    /// <summary>Cells of the array formulas of a sheet at most: each cell gets a record of its own.</summary>
    private const int MaxArrayCells = 65_536;

    /// <summary>Bytes of a row's formulas and texts at most: DBCELL finds rows by offsets of 16 bits.</summary>
    private const int MaxRowBytes = 40_000;

    /// <param name="Parsed">The length of the tokens, the tokens and the constants of their arrays.</param>
    /// <param name="Array">The ARRAY record after the FORMULA record of an array formula's first cell.</param>
    internal sealed record Formula(byte[] Parsed, byte[]? Array = null);

    /// <summary>The sheet's formulas; one that stays a value is counted.</summary>
    /// <param name="names">The output's names of the sheets by their own.</param>
    /// <param name="tokens">With the output's names.</param>
    public static Dictionary<(int Row, int Column), Formula> Of(Workbook book, Worksheet sheet, IReadOnlyDictionary<string, string> names, CellFormulaTokens tokens,
        CancellationToken cancellationToken)
    {
        var formulas = new Dictionary<(int Row, int Column), Formula>();
        var texts = new SheetFormulas(book, sheet, names, ods: false);
        var (arrayCells, bytes, at) = (0, 0, -1);
        foreach (var ((row, column), _) in sheet.Formulas.OrderBy(f => f.Key.Row).ThenBy(f => f.Key.Column))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row is < 0 or >= XlsWriter.MaxRows || column is < 0 or >= XlsWriter.MaxColumns || sheet.Get(row, column) is not { } cell || texts.Of(row, column, cell) is not var (text, array))
                continue;
            if (row != at)
                (bytes, at) = (0, row);
            if (tokens.Write(text, array is not null) is not var (rgce, extra) || 22 + rgce.Length + extra.Length > MaxRecord
                || (bytes += 40 + rgce.Length + extra.Length + cell.Text.Length * 2) > MaxRowBytes)
            {
                book.LeaveOut(SheetFormulas.Part);
                continue;
            }
            byte[] parsed = [(byte)rgce.Length, (byte)(rgce.Length >> 8), .. rgce, .. extra];
            if (array is not { } range)
            {
                formulas[(row, column)] = new Formula(parsed);
                continue;
            }
            var size = ((long)range.Bottom - range.Top + 1) * (range.Right - range.Left + 1);
            if (range.Bottom >= XlsWriter.MaxRows || range.Right >= XlsWriter.MaxColumns || arrayCells + size > MaxArrayCells || !Free(range))
            {
                book.LeaveOut(SheetFormulas.Part);
                continue;
            }
            arrayCells += (int)size;
            byte[] first = [0x01, (byte)row, (byte)(row >> 8), (byte)column, 0]; // PtgExp
            byte[] record = [(byte)row, (byte)(row >> 8), (byte)range.Bottom, (byte)(range.Bottom >> 8), (byte)column, (byte)range.Right, 0, 0, 0, 0, 0, 0, .. parsed];
            for (var r = range.Top; r <= range.Bottom; r++)
            {
                for (var c = range.Left; c <= range.Right; c++)
                {
                    formulas[(r, c)] = new Formula([5, 0, .. first], (r, c) == (row, column) ? record : null);
                    // Every cell of the range has a formula, with or without something in it.
                    if (sheet.Get(r, c) is null)
                        sheet.Set(r, c, new SheetCell("", CellStyle.Default));
                }
            }
        }
        return formulas;

        // An array formula has its cells for itself.
        bool Free(CellRange range)
        {
            for (var r = range.Top; r <= range.Bottom; r++)
            {
                for (var c = range.Left; c <= range.Right; c++)
                {
                    if (formulas.ContainsKey((r, c)) || (r, c) != (range.Top, range.Left) && sheet.Formulas.ContainsKey((r, c)))
                        return false;
                }
            }
            return true;
        }
    }
}
