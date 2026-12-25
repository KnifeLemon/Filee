// Where the pictures, shapes and charts of a sheet lie, for spreadsheet → spreadsheet conversions: the readers keep a
// drawing's anchor as its file has it (from a cell with a size, from a cell to a cell, as a share of a group's box, by
// the box a turned drawing covers), the writers want the drawing's own box and the cell it starts in.

namespace Filee.Engines.Office.Sheets;

/// <param name="digit">The width of the default font's digits in pixels: Excel counts column widths in them.</param>
internal sealed class SheetDrawingPlaces(Worksheet sheet, int digit)
{
    private readonly SheetNotes.Places _cells = new(sheet, digit, SheetPagination.MaxRow + 1, SheetPagination.MaxColumn + 1);

    /// <summary>Where the columns and rows looked at so far start, in points.</summary>
    private readonly List<double> _columns = [0], _rows = [0];

    /// <summary>A box on the sheet, in points from its corner.</summary>
    internal readonly record struct Box(double X, double Y, double Width, double Height)
    {
        /// <summary>The box of the same middle with its sides swapped.</summary>
        public Box Swapped => new(X + (Width - Height) / 2, Y + (Height - Width) / 2, Height, Width);
    }

    public double Left(int column) => Start(_columns, column, _cells.Width);

    public double Top(int row) => Start(_rows, row, _cells.Height);

    private static double Start(List<double> starts, int index, Func<int, double> size)
    {
        while (starts.Count <= index)
            starts.Add(starts[^1] + size(starts.Count - 1));
        return starts[index];
    }

    /// <summary>The cell a point of the sheet is in, and how far into it.</summary>
    public (int Row, int Column, double X, double Y) Cell(double x, double y)
    {
        var (column, across) = Find(_columns, x, SheetPagination.MaxColumn, _cells.Width);
        var (row, down) = Find(_rows, y, SheetPagination.MaxRow, _cells.Height);
        return (row, column, across, down);
    }

    private static (int At, double Offset) Find(List<double> starts, double position, int last, Func<int, double> size)
    {
        position = double.IsFinite(position) ? Math.Max(0, position) : 0;
        while (starts[^1] <= position && starts.Count <= last)
            Start(starts, starts.Count, size);
        // The last one that starts at or before the point: hidden ones start where the next one does.
        var (low, high) = (0, Math.Min(starts.Count - 1, last));
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (starts[middle] <= position)
                low = middle;
            else
                high = middle - 1;
        }
        return (low, position - starts[low]);
    }

    /// <summary>A drawing's own box, before it is turned.</summary>
    public Box Of(SheetDrawing drawing)
    {
        var box = Anchor(drawing);
        if (drawing.Part is { } part)
            return new Box(box.X + part.Left * box.Width, box.Y + part.Top * box.Height, (part.Right - part.Left) * box.Width, (part.Bottom - part.Top) * box.Height);
        return SheetPageRenderer.AnchoredTurned(drawing, (float)box.Width, (float)box.Height) ? box.Swapped : box;
    }

    /// <summary>Whether a drawing's anchor in its file is the box it covers turned.</summary>
    public bool IsSideways(SheetDrawing drawing)
    {
        var box = Anchor(drawing);
        return drawing.Part is null && SheetPageRenderer.AnchoredTurned(drawing, (float)box.Width, (float)box.Height);
    }

    /// <summary>The box of a drawing's anchor.</summary>
    private Box Anchor(SheetDrawing drawing)
    {
        static double Size(double points) => double.IsFinite(points) ? Math.Max(0, points) : 0;
        var (x, y) = (Left(Math.Min(drawing.Column, SheetPagination.MaxColumn)) + drawing.OffsetX, Top(Math.Min(drawing.Row, SheetPagination.MaxRow)) + drawing.OffsetY);
        return drawing.To is { } to
            ? new Box(x, y, Size(Left(Math.Min(to.Column, SheetPagination.MaxColumn)) + to.OffsetX - x), Size(Top(Math.Min(to.Row, SheetPagination.MaxRow)) + to.OffsetY - y))
            : new Box(x, y, Size(drawing.Width), Size(drawing.Height));
    }

    /// <summary>Whether Excel anchors a drawing turned so far by the box it covers instead of its own.</summary>
    public static bool IsQuarter(double rotation) => rotation is >= 45 and < 135 or >= 225 and < 315;
}
