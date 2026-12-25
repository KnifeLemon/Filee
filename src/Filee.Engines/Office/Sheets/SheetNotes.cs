// The notes on cells for the spreadsheet writers: one a cell (the formats have no more), threaded comments as one note
// with the messages under each other ("Name:" before each, as Excel's own notes begin), and where each box is.

using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

/// <summary>A note as the writers take it.</summary>
/// <param name="Cell">The text with its runs over the note font, as a cell holds them.</param>
internal sealed record SheetNote(int Row, int Column, SheetCell Cell, string? Author, bool Shown, SheetShape Box);

internal static class SheetNotes
{
    /// <summary>What <see cref="Workbook.LeaveOut"/> counts notes under.</summary>
    public const string Part = "comments";

    /// <summary>Excel's font for notes.</summary>
    public static readonly CellStyle Font = new() { FontName = "Tahoma", FontSize = 9 };

    /// <summary>The sheet's notes by row and column; those outside the format's sheet are left out and counted.</summary>
    /// <param name="rows">Rows of the format's sheets.</param>
    /// <param name="columns">Columns of the format's sheets.</param>
    public static List<SheetNote> Of(Workbook book, Worksheet sheet, int rows = SheetPagination.MaxRow + 1, int columns = SheetPagination.MaxColumn + 1)
    {
        var notes = new SortedDictionary<(int, int), SheetNote>();
        foreach (var comment in sheet.Comments)
        {
            if (comment.Row < 0 || comment.Column < 0 || comment.Row >= rows || comment.Column >= columns || notes.ContainsKey((comment.Row, comment.Column)))
            {
                book.LeaveOut(Part);
                continue;
            }
            var (text, runs) = Text(comment);
            notes[(comment.Row, comment.Column)] = new SheetNote(comment.Row, comment.Column, new SheetCell(text, Font) { Runs = runs }, comment.Author, comment.Shown,
                comment.Box ?? SheetComments.DefaultBox(comment));
        }
        return [.. notes.Values];
    }

    private static (string Text, IReadOnlyList<CellRun>? Runs) Text(SheetComment comment)
    {
        static string Clean(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        static string Message(string? author, string text) => author is { Length: > 0 } ? author + ":\n" + text : text;
        if (!comment.Threaded && comment.Replies.Count == 0)
        {
            var clean = Clean(comment.Text);
            return (clean, clean == comment.Text ? comment.Runs : null);
        }
        var thread = new System.Text.StringBuilder(Message(comment.Author, comment.Text));
        foreach (var (author, reply) in comment.Replies)
        {
            if (thread.Length > SheetComments.MaxCharacters)
                break;
            thread.Append('\n').Append(Message(author, reply));
        }
        var all = Clean(thread.ToString());
        return (all.Length > SheetComments.MaxCharacters ? all[..SheetComments.MaxCharacters] : all, null);
    }

    /// <summary>
    /// The cells under the corners of notes' boxes on a sheet, with the offsets in points and the sizes of those cells. A
    /// box at the end of the sheet moves in front of its cell.
    /// </summary>
    /// <param name="digit">The width of the default font's digits in pixels.</param>
    public sealed class Places(Worksheet sheet, int digit, int rows, int columns)
    {
        private const double DefaultHeight = 15;

        private readonly double _standard = SheetPagination.StandardWidth(sheet, digit);

        /// <summary>Columns and rows looked at for all boxes at most: a box is placed past hidden ones, and OpenDocument's from the sheet's corner.</summary>
        private int _steps = 5_000_000;

        public (int Left, double X1, int Top, double Y1, int Right, double X2, int Bottom, double Y2) Of(SheetNote note)
        {
            var box = note.Box;
            if (box.To is { } to && to.Row < rows && to.Column < columns)
                return (box.Column, box.OffsetX, box.Row, box.OffsetY, to.Column, to.OffsetX, to.Row, to.OffsetY);
            var (left, x1) = Walk(box.Column, box.OffsetX, columns, Width);
            var (top, y1) = Walk(box.Row, box.OffsetY, rows, Height);
            var width = box.To is null && box.Width > 0 ? box.Width : 108;
            var height = box.To is null && box.Height > 0 ? box.Height : 59.25;
            var (right, x2) = Walk(left, x1 + width, columns, Width);
            var (bottom, y2) = Walk(top, y1 + height, rows, Height);
            if (right == left && x2 - x1 < 12 && left > 2)
                (left, x1) = (left - 2, 0);
            if (bottom == top && y2 - y1 < 12 && top > 4)
                (top, y1) = (top - 4, 0);
            return (left, x1, top, y1, right, x2, bottom, y2);
        }

        /// <summary>The cell an offset from the start of cell <paramref name="at"/> ends in, and what is left of the offset there.</summary>
        private (int At, double Offset) Walk(int at, double offset, int count, Func<int, double> size)
        {
            offset = double.IsFinite(offset) ? Math.Max(0, offset) : 0;
            for (at = Math.Clamp(at, 0, count - 1); ; at++)
            {
                var own = size(at);
                if (offset <= own || at == count - 1 || _steps-- <= 0)
                    return (at, Math.Min(offset, own));
                offset -= own;
            }
        }

        public double Width(int column) => sheet.HiddenColumns.Contains(column) ? 0
            : sheet.ColumnWidths.TryGetValue(column, out var own) ? SheetPagination.WidthPoints(sheet, own, digit) : _standard;

        public double Height(int row) => sheet.HiddenRows.Contains(row) ? 0
            : sheet.RowHeights.TryGetValue(row, out var own) || sheet.AutoRowHeights.TryGetValue(row, out own) ? own : sheet.DefaultRowHeight ?? DefaultHeight;
    }

    /// <summary>The colour of a note's box and of its outline.</summary>
    public static (SKColor Fill, SKColor Line) Colors(SheetNote note) => (note.Box.Fill ?? SheetComments.DefaultFill, note.Box.Line ?? SKColors.Black);
}
