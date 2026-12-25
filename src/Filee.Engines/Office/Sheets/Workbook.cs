// In-memory spreadsheet between the readers (XLSX, XLS, ODS, CSV/TSV) and the writers (XLSX, ODS, CSV/TSV, HWPX
// tables). Cells hold the text as the spreadsheet shows it (numbers and dates already formatted) plus, for numbers,
// the value and its number format, so spreadsheet → spreadsheet conversions keep real numbers.

namespace Filee.Engines.Office.Sheets;

internal sealed class Workbook
{
    public List<Worksheet> Sheets { get; } = [];

    /// <summary>
    /// Chart sheets, for the printer only (the writers to other spreadsheet formats leave them out): each with the
    /// number of <see cref="Sheets"/> before it in the workbook's order.
    /// </summary>
    public List<(int Position, Worksheet Sheet)> ChartSheets { get; } = [];

    /// <summary>The sheets in the workbook's order, chart sheets among them: what the printer prints.</summary>
    public IEnumerable<Worksheet> Printed()
    {
        var charts = 0;
        for (var i = 0; i <= Sheets.Count; i++)
        {
            while (charts < ChartSheets.Count && ChartSheets[charts].Position <= i)
                yield return ChartSheets[charts++].Sheet;
            if (i < Sheets.Count)
                yield return Sheets[i];
        }
        while (charts < ChartSheets.Count)
            yield return ChartSheets[charts++].Sheet;
    }

    /// <summary>
    /// Sheets that don't print but that formulas of conditional formats point to (hidden ones): their cells are only
    /// looked at.
    /// </summary>
    public List<Worksheet> FormulaSheets { get; } = [];

    /// <summary>The workbook's defined names and the formulas they stand for, for the formulas of conditional formats.</summary>
    public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Those of <see cref="Names"/> that nobody sees: other spreadsheets don't get them.</summary>
    public HashSet<string> HiddenNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Shows values (<see cref="SheetCell.Value"/>) in number formats a conditional format gives them.</summary>
    public NumberFormatter Formatter { get; set; } = new();

    /// <summary>The font of the Normal style: Excel measures column widths in its digits.</summary>
    public string DefaultFontName { get; set; } = "Calibri";

    /// <summary>Size of the Normal style's font in points.</summary>
    public double DefaultFontSize { get; set; } = 11;

    /// <summary>Cells whose picture (<see cref="SheetCell.Picture"/>) the file doesn't hold or in a format that isn't drawn.</summary>
    public int CellPicturesLeftOut { get; set; }

    /// <summary>
    /// What a conversion to another spreadsheet leaves out, by kind ("links", "formulas", ...): counted by the readers
    /// for what they can't put into the model and by the writers for what their format has no place for.
    /// </summary>
    public Dictionary<string, int> LeftOut { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The cells' formulas mean the same in another spreadsheet. Not in workbooks that count dates from 1904, calculate
    /// with rounded numbers or work out circles, whose rules outputs don't have: they keep the values.
    /// </summary>
    public bool KeepsFormulas { get; set; } = true;

    /// <summary>The rows and columns of a sheet where the formulas come from: a reference moved past its edge goes on at the other one there.</summary>
    public (int Rows, int Columns) FormulaSheet { get; set; } = (SheetPagination.MaxRow + 1, SheetPagination.MaxColumn + 1);

    /// <summary>The formulas come from OpenDocument.</summary>
    public bool OpenFormula { get; set; }

    /// <summary>Text is compared and searched as Excel does: capitals or not, whole cells, "*" and "?" for any characters.</summary>
    public bool ExcelTextRules { get; set; } = true;

    /// <summary>The sheet the workbook opens with; null for the first one that shows.</summary>
    public Worksheet? ActiveSheet { get; set; }

    /// <summary>What keeps the workbook's sheets and windows as they are; read only for another spreadsheet.</summary>
    public BookProtection? Protection { get; set; }

    /// <summary>
    /// The place in <paramref name="sheets"/> of the one an output opens with: the workbook's own if it shows, else the
    /// first one that does. Without any (a workbook must have one) the first sheet is shown.
    /// </summary>
    public int Active(IList<Worksheet> sheets) => ActiveSheet is { Visibility: SheetVisibility.Visible } sheet && sheets.IndexOf(sheet) is >= 0 and var at ? at
        : Math.Max(0, sheets.ToList().FindIndex(s => s.Visibility == SheetVisibility.Visible));

    /// <summary>Counts <paramref name="count"/> things of a kind as left out.</summary>
    public void LeaveOut(string kind, int count = 1)
    {
        if (count > 0)
            LeftOut[kind] = (int)Math.Min(int.MaxValue, LeftOut.GetValueOrDefault(kind) + (long)count);
    }
}

/// <summary>Whether a sheet's tab shows. A very hidden one can't be shown from Excel's menus, only by a macro.</summary>
internal enum SheetVisibility
{
    Visible,
    Hidden,
    VeryHidden,
}

internal sealed class Worksheet(string name)
{
    /// <summary>Excel's default column width, in characters of the default font.</summary>
    public const double StandardColumnWidth = 8.43;

    public string Name { get; } = name;

    /// <summary>Hidden sheets are in <see cref="Workbook.Sheets"/> only when the workbook is read for another spreadsheet.</summary>
    public SheetVisibility Visibility { get; set; }

    /// <summary>Cells by 0-based row, then 0-based column. Only cells with a value or visible formatting.</summary>
    public SortedDictionary<int, SortedDictionary<int, SheetCell>> Rows { get; } = [];

    /// <summary>Column widths in characters, for columns that set one.</summary>
    public Dictionary<int, double> ColumnWidths { get; } = [];

    public double DefaultColumnWidth { get; set; } = StandardColumnWidth;

    /// <summary>Row heights in points, for rows with a custom height.</summary>
    public Dictionary<int, double> RowHeights { get; } = [];

    public HashSet<int> HiddenRows { get; } = [];
    public HashSet<int> HiddenColumns { get; } = [];
    public List<CellRange> Merges { get; } = [];

    /// <summary>Rows frozen at the top (usually headers): repeated on every printed page.</summary>
    public int FrozenRows { get; set; }

    /// <summary>
    /// 0-based rows to repeat at the top of every printed page (Page Layout → Print Titles), or null. They win over
    /// <see cref="FrozenRows"/> and need not start at the top.
    /// </summary>
    public (int First, int Last)? TitleRows { get; set; }

    /// <summary>0-based rows that start a new printed page (page breaks set in Excel: Page Layout → Breaks).</summary>
    public SortedSet<int> RowBreaks { get; } = [];

    // ───────────── Printing (SheetPrinter, and the writers to other spreadsheet formats) ─────────────

    /// <summary>Paper, margins, scaling, print options, headers and footers (Page Layout → Page Setup).</summary>
    public SheetPageSetup PageSetup { get; set; } = SheetPageSetup.Unset;

    /// <summary>The print area (Page Layout → Print Area), one or more ranges printed one after the other; empty = the used range.</summary>
    public List<CellRange> PrintArea { get; } = [];

    /// <summary>0-based columns to repeat at the left of every printed page (Print Titles), or null.</summary>
    public (int First, int Last)? TitleColumns { get; set; }

    /// <summary>0-based columns that start a new printed page.</summary>
    public SortedSet<int> ColumnBreaks { get; } = [];

    /// <summary>
    /// Heights in points the file stores for rows sized to their content (Excel's and Calc's autofit), which
    /// <see cref="RowHeights"/> leaves out; rows in neither are measured.
    /// </summary>
    public Dictionary<int, double> AutoRowHeights { get; } = [];

    /// <summary>Height of rows the file says nothing about, in points; null = from the default font.</summary>
    public double? DefaultRowHeight { get; set; }

    /// <summary>True when <see cref="DefaultColumnWidth"/> came from the file (XLSX defaultColWidth, XLS STANDARDWIDTH).</summary>
    public bool HasDefaultColumnWidth { get; set; }

    /// <summary>Excel's base column width in digits (sheetFormatPr baseColWidth, XLS DEFCOLWIDTH); null = 8.</summary>
    public int? BaseColumnWidth { get; set; }

    /// <summary>
    /// Column widths are points / <see cref="OdsReader.PointsPerCharacter"/> (OpenDocument) rather than Excel's
    /// characters of the default font with padding.
    /// </summary>
    public bool WidthsInPoints { get; set; }

    /// <summary>Columns run from right to left (Arabic and Hebrew sheets: Page Layout → Sheet Right-to-Left).</summary>
    public bool RightToLeft { get; set; }

    /// <summary>The window: frozen columns, zoom, what shows, the selection; read only for another spreadsheet.</summary>
    public SheetView View { get; set; } = SheetView.Default;

    /// <summary>The colour of the sheet's tab ("#1F4E79"), or null.</summary>
    public string? TabColor { get; set; }

    /// <summary>The rows and columns grouped under a summary; read only for another spreadsheet.</summary>
    public SheetOutline RowOutline { get; } = new();
    public SheetOutline ColumnOutline { get; } = new();

    /// <summary>What locks the sheet, or null; read only for another spreadsheet, as is which cells aren't locked.</summary>
    public SheetProtection? Protection { get; set; }

    /// <summary>
    /// Columns whose cells aren't locked unless they say otherwise, and rows that say so for theirs (true: not locked).
    /// Empty cells that differ from their row or column are in <see cref="Rows"/>.
    /// </summary>
    public HashSet<int> UnlockedColumns { get; } = [];
    public Dictionary<int, bool> UnlockedRows { get; } = [];

    /// <summary>Whether a cell the file doesn't list is unlocked.</summary>
    public bool IsUnlocked(int row, int column) => UnlockedRows.TryGetValue(row, out var unlocked) ? unlocked : UnlockedColumns.Contains(column);

    /// <summary>Notes how a row locks its cells, where that differs from the columns.</summary>
    public void LockRow(int row, bool unlocked)
    {
        if (unlocked || UnlockedColumns.Count > 0)
            UnlockedRows[row] = unlocked;
    }

    /// <summary>Conditional formats that change how cells look (fills, font colours, borders), in priority order.</summary>
    public List<ConditionalFormat> ConditionalFormats { get; } = [];

    /// <summary>The small charts inside cells (sparklines of XLSX, XLSB and ODS).</summary>
    public List<Sparkline> Sparklines { get; } = [];

    /// <summary>Cells with a formula that gives no text: they look empty, but formulas tell them from empty cells.</summary>
    public HashSet<(int Row, int Column)> EmptyTexts { get; } = [];

    /// <summary>The defined names of this sheet alone, which come before the workbook's.</summary>
    public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pictures and shapes placed on the sheet, in drawing order (the last one on top).</summary>
    public List<SheetDrawing> Drawings { get; } = [];

    /// <summary>Those of <see cref="Names"/> that nobody sees.</summary>
    public HashSet<string> HiddenNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The sheet's own filter, its tables (whose looks are in the cells already) and its data validations; read for another spreadsheet.</summary>
    public SheetFilter? Filter { get; set; }
    public List<SheetDataTable> DataTables { get; } = [];
    public List<SheetValidation> Validations { get; } = [];

    /// <summary>The ranges of all of them, as SheetValidations.Add counts them.</summary>
    public int ValidationRanges { get; set; }

    /// <summary>
    /// The notes on cells (Excel's comments, Calc's annotations), in the file's order; printed when
    /// <see cref="SheetPageSetup.Comments"/> asks for them.
    /// </summary>
    public List<SheetComment> Comments { get; } = [];

    /// <summary>The hyperlinks on the sheet's cells; read only for another spreadsheet.</summary>
    public List<SheetLink> Links { get; } = [];

    /// <summary>The formulas behind the cells' values; read only for another spreadsheet.</summary>
    public Dictionary<(int Row, int Column), SheetFormula> Formulas { get; } = [];

    /// <summary>The chart of a chart sheet (<see cref="Workbook.ChartSheets"/>), printed alone on one page; null for a worksheet.</summary>
    public Charts.Chart? Chart { get; set; }

    /// <summary>What reads <see cref="Chart"/> again with the workbook's cells (<see cref="SheetChart.Uncached"/>).</summary>
    public UncachedChart? UncachedChart { get; set; }

    /// <summary>
    /// Where a chart sheet's chart is anchored (its absolute anchor: points from the corner of the area inside the
    /// margins, and its size), or null. <see cref="Drawings"/> over the chart are placed in the same space.
    /// </summary>
    public (double X, double Y, double Width, double Height)? ChartAnchor { get; set; }

    /// <summary>
    /// The chart sheet's chart is sized to the window and fills the page (XLSX sheetView zoomToFit); otherwise a chart
    /// clearly smaller than the page prints at its own size and place.
    /// </summary>
    public bool ChartFillsPage { get; set; }

    public void Set(int row, int column, SheetCell cell)
    {
        if (!Rows.TryGetValue(row, out var cells))
            Rows[row] = cells = [];
        cells[column] = cell;
    }

    /// <summary>The cells whose value is a picture.</summary>
    public IEnumerable<(int Row, int Column, SheetCell Cell)> Pictures() =>
        Rows.SelectMany(row => row.Value.Where(cell => cell.Value.Picture is not null).Select(cell => (row.Key, cell.Key, cell.Value)));

    public SheetCell? Get(int row, int column) =>
        Rows.TryGetValue(row, out var cells) && cells.TryGetValue(column, out var cell) ? cell : null;

    public double ColumnWidth(int column) => ColumnWidths.TryGetValue(column, out var width) ? width : DefaultColumnWidth;

    /// <summary>
    /// The smallest range holding every cell with text, fill or borders (merged areas included); null for an empty
    /// sheet.
    /// </summary>
    public CellRange? UsedRange()
    {
        int top = int.MaxValue, left = int.MaxValue, bottom = -1, right = -1;
        foreach (var (row, cells) in Rows)
        {
            foreach (var (column, cell) in cells)
            {
                if (!cell.HasContent)
                    continue;
                top = Math.Min(top, row);
                bottom = Math.Max(bottom, row);
                left = Math.Min(left, column);
                right = Math.Max(right, column);
            }
        }
        if (bottom < 0)
            return null;
        foreach (var merge in Merges.Where(m => m.Top <= bottom && m.Left <= right && m.Top >= top && m.Left >= left))
        {
            bottom = Math.Max(bottom, merge.Bottom);
            right = Math.Max(right, merge.Right);
        }
        return new CellRange(top, left, bottom, right);
    }
}

/// <summary>An inclusive, 0-based range of cells.</summary>
internal readonly record struct CellRange(int Top, int Left, int Bottom, int Right)
{
    public bool Contains(int row, int column) => row >= Top && row <= Bottom && column >= Left && column <= Right;

    /// <summary>The range around both.</summary>
    public CellRange Union(CellRange other) =>
        new(Math.Min(Top, other.Top), Math.Min(Left, other.Left), Math.Max(Bottom, other.Bottom), Math.Max(Right, other.Right));

    public bool Overlaps(CellRange other) => Top <= other.Bottom && other.Top <= Bottom && Left <= other.Right && other.Left <= Right;

    /// <summary>Parses "B2" or "A1:C3".</summary>
    public static CellRange? Parse(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;
        var parts = reference.Replace("$", "", StringComparison.Ordinal).Split(':');
        if (!TryParseCell(parts[0], out var r1, out var c1))
            return null;
        if (parts.Length == 1)
            return new CellRange(r1, c1, r1, c1);
        return TryParseCell(parts[1], out var r2, out var c2)
            ? new CellRange(Math.Min(r1, r2), Math.Min(c1, c2), Math.Max(r1, r2), Math.Max(c1, c2))
            : null;
    }

    /// <summary>"AB12" → row 11, column 27.</summary>
    public static bool TryParseCell(string reference, out int row, out int column)
    {
        row = column = -1;
        var i = 0;
        var col = 0;
        while (i < reference.Length && char.IsAsciiLetter(reference[i]))
            col = col * 26 + (char.ToUpperInvariant(reference[i++]) - 'A' + 1);
        if (i == 0 || i == reference.Length || !int.TryParse(reference.AsSpan(i), out var r) || r < 1)
            return false;
        row = r - 1;
        column = col - 1;
        return true;
    }
}

internal enum CellAlign
{
    General,
    Left,
    Center,
    Right,
}

internal enum CellVerticalAlign
{
    Bottom,
    Center,
    Top,
}

/// <summary>One border side: Excel style name ("thin", "medium", "dashed", ...) and colour.</summary>
internal readonly record struct CellBorder(string Style, string? Color)
{
    public static readonly CellBorder None = new("none", null);
    public bool IsVisible => Style is not ("none" or "");
}

internal sealed record CellStyle
{
    public static readonly CellStyle Default = new();

    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strike { get; init; }

    /// <summary>Font size in points; null = the workbook default.</summary>
    public double? FontSize { get; init; }

    public string? Color { get; init; }
    public string? Fill { get; init; }
    public CellAlign Align { get; init; }
    public CellVerticalAlign VerticalAlign { get; init; }
    public bool Wrap { get; init; }

    /// <summary>Font family; null = the workbook default.</summary>
    public string? FontName { get; init; }

    /// <summary>Superscript (1) or subscript (-1).</summary>
    public int Script { get; init; }

    /// <summary>Double underline (Excel's "double" and "doubleAccounting").</summary>
    public bool DoubleUnderline { get; init; }

    /// <summary>
    /// Horizontal alignments beyond <see cref="Align"/> (which holds the nearest of left, centre and right, for the
    /// writers): repeated, justified, distributed, centred across the empty cells to the right.
    /// </summary>
    public CellSpecialAlign SpecialAlign { get; init; }

    /// <summary>Vertical justify / distributed (spread the lines over the cell); <see cref="VerticalAlign"/> is Top.</summary>
    public bool VerticalJustify { get; init; }

    /// <summary>Degrees counter-clockwise, -90 to 90; <see cref="Stacked"/> for letters one under another.</summary>
    public int Rotation { get; init; }

    /// <summary>Excel's textRotation 255: the letters stacked one under another.</summary>
    public const int Stacked = 255;

    /// <summary>Indent level (each about three spaces of the default font).</summary>
    public int Indent { get; init; }

    /// <summary>Shrink to fit: the font is made smaller until the text fits the cell's width.</summary>
    public bool Shrink { get; init; }

    /// <summary>The cell can be changed while its sheet is protected; read only for another spreadsheet.</summary>
    public bool Unlocked { get; init; }

    /// <summary>The cell's formula doesn't show while its sheet is protected; read only for another spreadsheet.</summary>
    public bool HidesFormula { get; init; }

    /// <summary>Fill pattern other than solid ("darkGray", "lightHorizontal", ...), drawn over <see cref="PatternBackground"/>.</summary>
    public string? FillPattern { get; init; }

    /// <summary>The background colour of a pattern fill (the pattern itself is <see cref="Fill"/>).</summary>
    public string? PatternBackground { get; init; }

    /// <summary>A linear gradient fill (angle in degrees, colour stops from 0 to 1); <see cref="Fill"/> holds its first colour.</summary>
    public CellGradient? Gradient { get; init; }

    public CellBorder DiagonalUp { get; init; } = CellBorder.None;
    public CellBorder DiagonalDown { get; init; } = CellBorder.None;
    public CellBorder Left { get; init; } = CellBorder.None;
    public CellBorder Right { get; init; } = CellBorder.None;
    public CellBorder Top { get; init; } = CellBorder.None;
    public CellBorder Bottom { get; init; } = CellBorder.None;

    public bool HasBorders => Left.IsVisible || Right.IsVisible || Top.IsVisible || Bottom.IsVisible || DiagonalUp.IsVisible || DiagonalDown.IsVisible;
}

internal enum CellSpecialAlign
{
    None,
    Fill,
    Justify,
    Distributed,
    CenterAcross,
}

/// <summary>A linear gradient: the angle in degrees (0 = left to right) and colour stops by position from 0 to 1.</summary>
internal sealed record CellGradient(double Degree, IReadOnlyList<(double Position, string Color)> Stops)
{
    /// <summary>
    /// A gradient from a rectangle inside the cell (its edges as fractions from the cell's left and top) out to the
    /// edges, or null for a linear one. Only the writers use it: the printer draws a linear one.
    /// </summary>
    public (double Left, double Right, double Top, double Bottom)? Inner { get; init; }
}

/// <summary>A piece of a rich-text cell in its own font (null members: the cell's).</summary>
internal sealed record CellRun(string Text)
{
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public bool? Underline { get; init; }
    public bool? Strike { get; init; }
    public double? FontSize { get; init; }
    public string? Color { get; init; }
    public string? FontName { get; init; }

    /// <summary>Superscript (1), subscript (-1) or as the cell (null).</summary>
    public int? Script { get; init; }
}

/// <summary>
/// Something drawn over the cells (a picture or a shape), from its anchor: top-left cell and offset in points, and its
/// size in points or the bottom-right cell it reaches.
/// </summary>
internal abstract record SheetDrawing(int Row, int Column, double OffsetX, double OffsetY, double Width, double Height)
{
    /// <summary>The bottom-right cell and offset of a drawing that moves and sizes with its cells (instead of the size).</summary>
    public (int Row, int Column, double OffsetX, double OffsetY)? To { get; init; }

    /// <summary>
    /// The part of the anchor's box the drawing takes, as fractions of it (left, top, right, bottom): a picture or shape
    /// inside a group, whose anchor is the group's. Null for the whole box. <see cref="Size"/> is the drawing's own then.
    /// </summary>
    public (double Left, double Top, double Right, double Bottom)? Part { get; init; }

    /// <summary>Clockwise turn in degrees (a:xfrm rot), about the centre of the box.</summary>
    public double Rotation { get; init; }

    /// <summary>Mirrored left to right (a:xfrm flipH), before the turn.</summary>
    public bool FlipH { get; init; }

    /// <summary>Mirrored top to bottom (a:xfrm flipV), before the turn.</summary>
    public bool FlipV { get; init; }

    /// <summary>
    /// The unturned width and height in points (a:xfrm ext). Excel anchors a turned
    /// drawing by the box it covers, so a picture turned 90° has an anchor as wide as the picture is tall; this tells
    /// the two apart. Null when the file doesn't say.
    /// </summary>
    public (double Width, double Height)? Size { get; init; }

    // For the spreadsheet writers: read only when a workbook is read whole.

    /// <summary>The object's name, or null.</summary>
    public string? Name { get; init; }

    /// <summary>The text that describes the object for people who can't see it, or null.</summary>
    public string? Description { get; init; }

    /// <summary>The object is there but not shown.</summary>
    public bool Hidden { get; init; }

    /// <summary>The object is shown on the sheet but not printed.</summary>
    public bool NotPrinted { get; init; }

    /// <summary>A drawing between two cells that moves with them, but keeps its size when theirs change (Excel's way with pictures).</summary>
    public bool KeepsSize { get; init; }

    /// <summary>The object's place from back to front where the file counts them (OpenDocument); those without stay in order.</summary>
    public int Order { get; init; }
}

/// <summary>A picture on a sheet.</summary>
/// <param name="Data">The picture file (PNG, JPEG, GIF, BMP).</param>
internal sealed record SheetPicture(byte[] Data, int Row, int Column, double OffsetX, double OffsetY, double Width, double Height)
    : SheetDrawing(Row, Column, OffsetX, OffsetY, Width, Height)
{
    /// <summary>
    /// What is cut off each edge of the picture (a:srcRect), as fractions of its width and height (left, top, right,
    /// bottom). Negative values add empty space instead.
    /// </summary>
    public (double Left, double Top, double Right, double Bottom) Crop { get; init; }
}

/// <summary>A chart on a sheet (a graphic frame of a chart part), drawn by ChartDrawer.</summary>
internal sealed record SheetChart(Charts.Chart Chart, int Row, int Column, double OffsetX, double OffsetY, double Width, double Height)
    : SheetDrawing(Row, Column, OffsetX, OffsetY, Width, Height)
{
    /// <summary>What reads the chart again with the workbook's cells, when the file has no values for some of its references.</summary>
    public UncachedChart? Uncached { get; init; }
}

/// <summary>A chart whose file leaves values to the program that opens it.</summary>
/// <param name="References">The references without values.</param>
/// <param name="Read">Reads the chart with the cells the workbook gives.</param>
internal sealed record UncachedChart(IReadOnlyList<string> References, Func<Charts.ChartCellLookup, Charts.Chart?> Read);

/// <summary>A preset shape on a sheet (rectangle, oval, line, arrow, ...), filled and outlined in one colour each.</summary>
/// <param name="Preset">The a:prstGeom name, one <see cref="Slides.PresetShapes"/> draws.</param>
internal sealed record SheetShape(string Preset, int Row, int Column, double OffsetX, double OffsetY, double Width, double Height)
    : SheetDrawing(Row, Column, OffsetX, OffsetY, Width, Height)
{
    /// <summary>The shape's adjust values (a:avLst), by name, as their formulas ("val 16667").</summary>
    public IReadOnlyDictionary<string, string>? Adjust { get; init; }

    /// <summary>Fill colour, or null for none.</summary>
    public SkiaSharp.SKColor? Fill { get; init; }

    /// <summary>Outline colour, or null for none.</summary>
    public SkiaSharp.SKColor? Line { get; init; }

    /// <summary>Outline width in points.</summary>
    public double LineWidth { get; init; } = 0.75;

    /// <summary>A dashed outline's dashes and gaps as multiples of its width, or null for a solid one.</summary>
    public float[]? Dash { get; init; }

    /// <summary>The marks at a line's ends; read only for the spreadsheet writers (whole workbooks), the printer draws none.</summary>
    public Engines.Slides.LineEnd Head { get; init; }

    public Engines.Slides.LineEnd Tail { get; init; }

    /// <summary>
    /// An outline of the shape's own (a freeform shape) instead of the preset: the paths for a box of the given width
    /// and height in points, in the box's coordinates, and the text area; null for the preset's.
    /// </summary>
    public Func<double, double, Engines.Slides.GeometryResult>? Geometry { get; init; }

    /// <summary>A gradient fill instead of <see cref="Fill"/> (which then holds a colour standing for it), or null.</summary>
    public Engines.Slides.GradientFill? Gradient { get; init; }

    /// <summary>A picture that fills the shape, stretched or tiled and cut to its outline, or null.</summary>
    public Engines.Slides.PictureFill? Picture { get; init; }

    /// <summary>The picture stays upright when the shape is turned or mirrored (a:blipFill rotWithShape="0").</summary>
    public bool PictureUpright { get; init; }

    /// <summary>The shape's text, or null.</summary>
    public ShapeText? Text { get; init; }

    /// <summary>
    /// The cell the shape's text shows (DrawingML textlink: "$A$1", "Sheet2!$B$3"), or null. The readers put that
    /// cell's text into <see cref="Text"/> once every sheet is read (SheetShapeLinks).
    /// </summary>
    public string? TextLink { get; init; }
}

/// <summary>
/// The text of a shape: paragraphs of runs (null members of a run: the shape's font), where it sits in the shape and
/// how far it keeps from the shape's edges (points).
/// </summary>
internal sealed record ShapeText(IReadOnlyList<ShapeParagraph> Paragraphs)
{
    /// <summary>The font of runs that set none of their own: family (null = the workbook's), size, colour, bold, italic.</summary>
    public CellStyle Font { get; init; } = CellStyle.Default;

    public CellVerticalAlign Anchor { get; init; } = CellVerticalAlign.Center;

    public (double Left, double Top, double Right, double Bottom) Insets { get; init; } = (7.2, 3.6, 7.2, 3.6);

    /// <summary>Lines break at the shape's width (else the text runs on past it).</summary>
    public bool Wrap { get; init; } = true;

    /// <summary>Which way the lines run (DrawingML bodyPr vert) and which characters stand upright in vertical text.</summary>
    public ShapeTextFlow Flow { get; init; }
}

/// <summary>The direction of a shape's text (DrawingML ST_TextVerticalType).</summary>
internal enum ShapeTextFlow
{
    /// <summary>Lines across, the next one below (horz).</summary>
    Across,

    /// <summary>Turned 90° clockwise: lines run down, the next one to the left (vert).</summary>
    Down,

    /// <summary>Turned 270°: lines run up, the next one to the right (vert270).</summary>
    Up,

    /// <summary>East Asian vertical writing: lines run down with CJK characters upright (eaVert, mongolianVert).</summary>
    EastAsian,

    /// <summary>Stacked: lines run down with every character upright (wordArtVert, wordArtVertRtl).</summary>
    Stacked,
}

/// <summary>A paragraph of a shape's text: its runs, alignment, bullet or number, indents and line spacing.</summary>
internal sealed record ShapeParagraph(IReadOnlyList<CellRun> Runs, CellAlign Align)
{
    /// <summary>The bullet or number before the paragraph's first line, in its own font, or null.</summary>
    public CellRun? Bullet { get; init; }

    /// <summary>Space between the text's left edge and the lines (marL), in points.</summary>
    public double Left { get; init; }

    /// <summary>Where the first line (its bullet) starts against <see cref="Left"/> (indent; negative hangs), in points.</summary>
    public double Indent { get; init; }

    /// <summary>Line spacing as a multiple of single spacing (lnSpc spcPct, less a shrunk text's reduction).</summary>
    public double LineSpacing { get; init; } = 1;

    /// <summary>An exact line height in points (lnSpc spcPts) instead of <see cref="LineSpacing"/>, or null.</summary>
    public double? LineHeight { get; init; }
}

/// <summary>A note on a cell, as the printer prints it.</summary>
/// <param name="Text">The note's text; Excel's starts with its author's name and a colon, as Excel wrote it.</param>
internal sealed record SheetComment(int Row, int Column, string Text)
{
    /// <summary>Rich text: the pieces of <see cref="Text"/> in their own fonts, or null.</summary>
    public IReadOnlyList<CellRun>? Runs { get; init; }

    /// <summary>The note's author when the file keeps it apart from the text, or null.</summary>
    public string? Author { get; init; }

    /// <summary>A threaded comment's replies in their order: author (null when unknown) and text.</summary>
    public IReadOnlyList<(string? Author, string Text)> Replies { get; init; } = [];

    /// <summary>The note is a threaded comment (Excel prints those only at the end of the sheet).</summary>
    public bool Threaded { get; init; }

    /// <summary>The note is shown on the sheet (not only when the pointer is over its cell).</summary>
    public bool Shown { get; init; }

    /// <summary>
    /// The box of a shown note as a rectangle placed on the sheet (its fill, outline and text font taken from the file);
    /// null for Excel's default box beside the cell.
    /// </summary>
    public SheetShape? Box { get; init; }
}

/// <summary>A cell as displayed: formatted text plus style.</summary>
/// <param name="Text">What the cell shows ("1,234.50", "2026-10-01", "TRUE").</param>
/// <param name="IsNumber">Numbers (and dates) align right under the General alignment.</param>
internal sealed record SheetCell(string Text, CellStyle Style, bool IsNumber = false)
{
    /// <summary>
    /// The value behind <see cref="Text"/>: numbers, dates and times as Excel serial days (1900 date system) and
    /// booleans as 1 / 0; null for text and errors. Writers store it instead of the text.
    /// </summary>
    public double? Value { get; init; }

    /// <summary>Excel number format code of <see cref="Value"/> ("#,##0", "yyyy-mm-dd"); null = General.</summary>
    public string? NumberFormat { get; init; }

    /// <summary>A TRUE / FALSE cell (<see cref="Value"/> is 1 or 0).</summary>
    public bool IsBoolean { get; init; }

    /// <summary>An error value (#N/A, #DIV/0!, ...).</summary>
    public bool IsError { get; init; }

    /// <summary>Rich text: the pieces of <see cref="Text"/> in their own fonts, or null.</summary>
    public IReadOnlyList<CellRun>? Runs { get; init; }

    /// <summary>A picture that is the cell's value (Excel's Place in Cell and IMAGE(), WPS's DISPIMG); <see cref="Text"/> is empty then.</summary>
    public CellPicture? Picture { get; init; }

    /// <summary>
    /// Text, a picture, a fill or borders; or an empty cell centred across with the cell before it (it belongs to that text).
    /// </summary>
    public bool HasContent => Text.Length > 0 || Picture is not null || Style.Fill is not null || Style.HasBorders || Style.SpecialAlign == CellSpecialAlign.CenterAcross;
}
