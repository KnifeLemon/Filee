// How a sheet looks in the program that opens it, for spreadsheet → spreadsheet conversions: frozen and split panes,
// zoom, gridlines, headings and zeros shown or not, the selected cells, the tab's colour, and the outline (rows and
// columns grouped under a summary, folded away or not).
//
// XLSX, XLSB and XLS say the same things in the same terms. OpenDocument keeps the window in settings.xml, whose items
// belong to the program that wrote them: LibreOffice's are read and written, except split panes that aren't frozen, whose
// position it counts in pixels of a screen no file knows. Headings and zeros are the whole workbook's there.

namespace Filee.Engines.Office.Sheets;

/// <summary>The panes of a split window, by the numbers BIFF gives them.</summary>
internal enum SheetPane
{
    BottomRight = 0,
    TopRight = 1,
    BottomLeft = 2,
    TopLeft = 3,
}

/// <summary>The window of a sheet; what a file doesn't say is as in a new sheet.</summary>
internal sealed record SheetView
{
    public static readonly SheetView Default = new();

    /// <summary>What <see cref="Workbook.LeaveOut"/> counts settings of windows and outlines under.</summary>
    public const string Part = "view";

    /// <summary>Excel's zoom in percent.</summary>
    public const int MinZoom = 10, MaxZoom = 400;

    /// <summary>Ranges of a selection at most; a selection of more is its active cell.</summary>
    public const int MaxSelection = 64;

    public int Zoom { get; init; } = 100;
    public bool GridLines { get; init; } = true;
    public bool Headings { get; init; } = true;
    public bool Zeros { get; init; } = true;

    /// <summary>The cell in the window's corner, where frozen panes start.</summary>
    public (int Row, int Column) TopLeft { get; init; }

    /// <summary>Columns frozen at the left; the rows are <see cref="Worksheet.FrozenRows"/>.</summary>
    public int FrozenColumns { get; init; }

    /// <summary>The size in points of the left and upper panes of a window split without being frozen, 0 for no split that way.</summary>
    public (double Width, double Height) Split { get; init; }

    /// <summary>The cell in the corner of the lower right pane; null for where the frozen ones end.</summary>
    public (int Row, int Column)? PaneTopLeft { get; init; }

    public SheetPane? ActivePane { get; init; }

    /// <summary>The cell the cursor is on, one of <see cref="Selection"/>.</summary>
    public (int Row, int Column) ActiveCell { get; init; }

    /// <summary>The selected cells; empty for the active one alone.</summary>
    public IReadOnlyList<CellRange> Selection { get; init; } = [];

    /// <summary>A zoom of Excel's, or 100 for none.</summary>
    public static int ZoomOf(double percent) => percent is > 0 and < 10_000 ? (int)Math.Clamp(Math.Round(percent), MinZoom, MaxZoom) : 100;

    /// <summary>The window of a sheet as an output with <paramref name="rows"/> rows and <paramref name="columns"/> columns can have it.</summary>
    /// <param name="frozenRows">The rows frozen at the top, 0 when they don't leave any to scroll.</param>
    public static SheetView Within(Worksheet sheet, int rows, int columns, out int frozenRows)
    {
        var view = sheet.View;
        bool Inside((int Row, int Column) cell) => cell.Row >= 0 && cell.Row < rows && cell.Column >= 0 && cell.Column < columns;
        var topLeft = Inside(view.TopLeft) ? view.TopLeft : default;
        frozenRows = sheet.FrozenRows > 0 && topLeft.Row + (long)sheet.FrozenRows < rows ? sheet.FrozenRows : 0;
        var frozenColumns = view.FrozenColumns > 0 && topLeft.Column + (long)view.FrozenColumns < columns ? view.FrozenColumns : 0;
        static double Size(double points) => points is > 0 and <= 3000 ? points : 0;
        var split = frozenRows + frozenColumns > 0 ? default : (Width: Size(view.Split.Width), Height: Size(view.Split.Height));
        var (below, beside) = (frozenRows > 0 || split.Height > 0, frozenColumns > 0 || split.Width > 0);
        var start = (Row: topLeft.Row + frozenRows, Column: topLeft.Column + frozenColumns);
        var pane = view.PaneTopLeft is { } at && Inside(at) ? at : start;
        // The lower right pane starts after the frozen cells; where there is no pane, the window does.
        pane = (frozenRows > 0 ? Math.Max(pane.Row, start.Row) : below ? pane.Row : topLeft.Row, frozenColumns > 0 ? Math.Max(pane.Column, start.Column) : beside ? pane.Column : topLeft.Column);
        var last = (below, beside) switch { (true, true) => SheetPane.BottomRight, (true, false) => SheetPane.BottomLeft, (false, true) => SheetPane.TopRight, _ => SheetPane.TopLeft };
        var active = view.ActivePane switch
        {
            SheetPane.TopLeft => SheetPane.TopLeft,
            SheetPane.TopRight when beside => SheetPane.TopRight,
            SheetPane.BottomLeft when below => SheetPane.BottomLeft,
            _ => last,
        };
        var cursor = Inside(view.ActiveCell) ? view.ActiveCell : default;
        var selection = view.Selection.Where(r => r.Top >= 0 && r.Left >= 0 && r.Bottom >= r.Top && r.Right >= r.Left && r.Top < rows && r.Left < columns)
            .Take(MaxSelection + 1).Select(r => r with { Bottom = Math.Min(r.Bottom, rows - 1), Right = Math.Min(r.Right, columns - 1) }).ToList();
        if (selection.Count > MaxSelection || !selection.Exists(r => r.Contains(cursor.Row, cursor.Column)))
            selection = [new CellRange(cursor.Row, cursor.Column, cursor.Row, cursor.Column)];
        return view with
        {
            Zoom = ZoomOf(view.Zoom),
            TopLeft = topLeft,
            FrozenColumns = frozenColumns,
            Split = split,
            PaneTopLeft = pane,
            ActivePane = active,
            ActiveCell = cursor,
            Selection = selection,
        };
    }

    /// <summary>"A1 C3:D5" as ranges; none for a selection of more than <see cref="MaxSelection"/>.</summary>
    public static List<CellRange> Ranges(string? references)
    {
        var parts = (references ?? "").Split((char[]?)null, MaxSelection + 1, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > MaxSelection ? [] : [.. parts.Select(CellRange.Parse).OfType<CellRange>()];
    }

    /// <summary>An active pane by its number, or null for one there isn't.</summary>
    public static SheetPane? PaneOf(long number) => number is >= 0 and <= 3 ? (SheetPane)(int)number : null;
}

/// <summary>
/// The outline of a sheet's rows or columns as Excel keeps it: a level for each, and a mark on the summary of a group
/// that is folded away, which is the row (column) after the group, or before it.
/// </summary>
internal sealed class SheetOutline
{
    /// <summary>Levels of groups inside each other, in Excel and LibreOffice.</summary>
    public const int MaxLevel = 7;

    /// <summary>Rows and columns with a level a workbook's reader keeps at most, all sheets together.</summary>
    public const int MaxEntries = 2_000_000;

    /// <summary>The levels, 1 to <see cref="MaxLevel"/>, by 0-based row or column.</summary>
    public SortedDictionary<int, int> Levels { get; } = [];

    /// <summary>The summaries of groups that are folded away.</summary>
    public HashSet<int> Collapsed { get; } = [];

    /// <summary>The summaries stand before their groups (above or left of them).</summary>
    public bool SummaryBefore { get; set; }

    /// <summary>The highest level.</summary>
    public int Deepest => Levels.Count == 0 ? 0 : Levels.Values.Max();

    public void Set(int at, int level, bool collapsed)
    {
        if (at is < 0 or >= 1_048_576)
            return;
        if (level > 0)
            Levels[at] = Math.Min(level, MaxLevel);
        if (collapsed)
            Collapsed.Add(at);
    }

    /// <summary>The groups, each before the ones inside it.</summary>
    /// <param name="hidden">The hidden rows or columns: a group folded away has nothing else.</param>
    /// <param name="limit">The number of rows or columns there are.</param>
    public List<SheetGroup> Groups(HashSet<int> hidden, int limit)
    {
        var groups = new List<SheetGroup>();
        var open = new Stack<int>();
        var last = -2;
        foreach (var (at, level) in Levels.Where(l => l.Key >= 0 && l.Key < limit))
        {
            while (open.Count > (at == last + 1 ? level : 0))
                Close();
            while (open.Count < level)
                open.Push(at);
            last = at;
        }
        while (open.Count > 0)
            Close();
        // Outer groups first where two start together.
        groups.Sort((a, b) => a.First != b.First ? a.First.CompareTo(b.First) : a.Level.CompareTo(b.Level));
        return groups;

        void Close()
        {
            var level = open.Count;
            var first = open.Pop();
            var folded = Collapsed.Contains(SummaryBefore ? first - 1 : last + 1);
            for (var i = first; folded && i <= last; i++)
                folded = hidden.Contains(i);
            groups.Add(new SheetGroup(first, last, level, folded));
        }
    }

    /// <summary>
    /// Takes the groups of a format whose groups say themselves that they are folded away. Two next to each other are one
    /// in Excel's terms.
    /// </summary>
    /// <returns>False when some could not be kept apart.</returns>
    public bool Take(IEnumerable<SheetGroup> groups, HashSet<int> hidden)
    {
        var kept = true;
        var ends = new HashSet<(int Level, int At)>();
        foreach (var group in groups)
        {
            for (var at = group.First; at <= group.Last; at++)
            {
                Levels[at] = Math.Max(Levels.GetValueOrDefault(at), group.Level);
                if (group.Collapsed)
                    hidden.Add(at);
            }
            if (group.Collapsed)
                Collapsed.Add(group.Last + 1);
            kept &= !ends.Contains((group.Level, group.First - 1));
            ends.Add((group.Level, group.Last));
        }
        return kept;
    }
}

/// <summary>Rows or columns grouped together, at a level from 1.</summary>
internal readonly record struct SheetGroup(int First, int Last, int Level, bool Collapsed);
