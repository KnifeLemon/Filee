// The rich text of a cell for the spreadsheet writers: its pieces with the whole look of each, neighbours of one look
// together. The readers give pieces what their format says (null: as the cell); each format has its own idea of what a
// piece without a property looks like, so the writers get every property of every piece.

namespace Filee.Engines.Office.Sheets;

internal static class CellRuns
{
    /// <summary>
    /// Where each piece of the cell's text starts and how it looks (as a cell with that font would), the first at 0; null
    /// for text in one font. Only the font's properties of the look count.
    /// </summary>
    public static IReadOnlyList<(int Start, CellStyle Font)>? Of(SheetCell cell)
    {
        if (cell.Runs is not { Count: > 0 } runs)
            return null;
        var pieces = new List<(int, CellStyle)>(runs.Count);
        var at = 0;
        foreach (var run in runs)
        {
            if (string.CompareOrdinal(cell.Text, at, run.Text, 0, run.Text.Length) != 0)
                return null; // not the pieces of this text
            if (run.Text.Length > 0 && Font(cell.Style, run) is var font && (pieces.Count == 0 || pieces[^1].Item2 != font))
                pieces.Add((at, font));
            at += run.Text.Length;
        }
        return at != cell.Text.Length || pieces.Count == 0 || pieces.Count == 1 && pieces[0].Item2 == cell.Style ? null : pieces;
    }

    private static CellStyle Font(CellStyle cell, CellRun run) => cell with
    {
        Bold = run.Bold ?? cell.Bold,
        Italic = run.Italic ?? cell.Italic,
        Underline = run.Underline ?? cell.Underline,
        DoubleUnderline = run.Underline is null && cell.DoubleUnderline,
        Strike = run.Strike ?? cell.Strike,
        FontSize = run.FontSize ?? cell.FontSize,
        FontName = run.FontName ?? cell.FontName,
        Color = run.Color ?? cell.Color,
        Script = run.Script ?? cell.Script,
    };
}
