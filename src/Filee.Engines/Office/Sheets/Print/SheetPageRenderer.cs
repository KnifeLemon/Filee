// Draws one printed page of a sheet: the print titles and the page's cells at their place inside the margins (centred
// when the sheet says so), fills (solid, patterns as their mixed colour, gradients), data bars, the gridlines and the row and
// column headings when they print, borders (shared with the neighbour, merged areas only at their edges, diagonals),
// icons of icon sets, text (aligned, indented, wrapped, justified, shrunk, rotated or stacked; text overflowing into empty cells; numbers
// too wide for their column as ####), pictures (turned, mirrored and cropped), preset and freeform shapes (filled in
// one colour or a gradient, with their text) and charts, the shown notes on cells when they print as displayed, and the
// header and footer with their fields. A chart sheet's page is its chart inside the margins, with the header and
// footer; the list of notes printed at a sheet's end is a page of lines (DrawCommentPage).

using System.Globalization;
using Filee.Engines.Charts;
using Filee.Engines.Rendering;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

/// <summary>What the header and footer fields of a page show.</summary>
/// <param name="Pictures">Decoded header / footer pictures by section key.</param>
internal sealed record PageFields(int Number, int Total, string SheetName, string FileName, string Folder, DateTime Now,
    IReadOnlyDictionary<string, (SKImage Image, double Width, double Height)> Pictures);

internal sealed class SheetPageRenderer
{
    private readonly Workbook _book;
    private readonly SheetPrintPlan _plan;
    private readonly SheetIndex _index;
    private readonly SheetFonts _fonts;
    private readonly ConditionalLook _conditional;
    private readonly ILookup<int, ((int Row, int Column) Cell, SparklineFigures Figures)> _sparklines;
    private readonly List<(CellRange Merge, SparklineFigures Figures)> _mergedSparklines = [];
    private readonly Dictionary<int, List<(int Column, CellStyle Style)>> _blanks = [];
    private readonly IReadOnlyList<(SheetDrawing Drawing, SKImage? Image)> _drawings;
    private readonly float _scale;
    private readonly Func<CellPicture, SKImage?> _cellPicture;

    /// <summary>The decoded pictures that fill shapes.</summary>
    private readonly SlideImages _fills;
    private ChartFonts? _charts;

    /// <summary>Characters "fill" alignment repeats a cell's text to at most (Excel's limit for a cell's text).</summary>
    private const int MaxFillCharacters = 32_767;

    /// <summary>Rows and columns narrower than this on the page get no heading label (it couldn't be read).</summary>
    private const float MinHeadingLabel = 1f;

    /// <param name="cellPicture">The image of a picture in a cell, or null when it can't be decoded.</param>
    /// <param name="fills">Decodes the pictures that fill shapes; must outlive the pages.</param>
    public SheetPageRenderer(Workbook book, SheetPrintPlan plan, SheetIndex index, SheetFonts fonts,
        ConditionalLook conditional, SparklineLook sparklines, IReadOnlyList<(SheetDrawing, SKImage?)> drawings, Func<CellPicture, SKImage?> cellPicture,
        SlideImages fills)
    {
        _cellPicture = cellPicture;
        _fills = fills;
        _book = book;
        _plan = plan;
        _index = index;
        _fonts = fonts;
        _conditional = conditional;
        // Blank cells a rule colours (containsBlanks) by row: the only conditional looks the cell index doesn't list.
        foreach (var ((row, column), style) in conditional.Styles)
        {
            if (index.Get(row, column) is not null)
                continue;
            if (!_blanks.TryGetValue(row, out var list))
                _blanks[row] = list = [];
            list.Add((column, style));
        }
        _drawings = drawings;
        // By row, so that each page looks only at its own; those of merged areas may reach over several pages.
        _sparklines = sparklines.Drawn.Where(s => index.Merge(s.Key.Row, s.Key.Column) is null).ToLookup(s => s.Key.Row, s => (s.Key, s.Value));
        foreach (var ((row, column), figures) in sparklines.Drawn)
        {
            if (index.Merge(row, column) is { } merge && merge.Top == row && merge.Left == column)
                _mergedSparklines.Add((merge, figures));
        }
        _scale = (float)plan.Scale;
    }

    private Worksheet Sheet => _plan.Sheet;
    private SheetGrid Grid => _plan.Grid;

    /// <summary>A column or row placed on the page: its index and where it is (page points).</summary>
    private readonly record struct Placed(int Index, float Start, float Size)
    {
        public float End => Start + Size;
    }

    public PageContent Draw(SheetPage page, PageFields fields)
    {
        var setup = Sheet.PageSetup;
        var (width, height) = setup.PageSize;
        var content = new PageContent((float)width, (float)height);
        var s = _scale;

        var areaWidth = (float)(width - setup.LeftMargin - setup.RightMargin);
        var areaHeight = (float)(height - setup.TopMargin - setup.BottomMargin);
        // Print titles repeat only as far as they fit on the page: titles longer than a page would otherwise be drawn
        // whole on every page.
        var columnIndexes = Visible(page.RepeatColumns && Sheet.TitleColumns is { } tc ? Fitting(tc.First, tc.Last, Grid.Widths, areaWidth / s) : [],
            page.Left, page.Right, Grid.Widths);
        var rowIndexes = Visible(page.RepeatRows && Sheet.TitleRows is { } tr ? Fitting(tr.First, tr.Last, Grid.Heights, areaHeight / s) : [],
            page.Top, page.Bottom, Grid.Heights);
        var gridWidth = (float)(columnIndexes.Sum(c => Grid.Width(c)) * s);
        var gridHeight = (float)(rowIndexes.Sum(r => Grid.Height(r)) * s);
        var headingWidth = (float)(_plan.HeadingWidth * s);
        var headingHeight = (float)(_plan.HeadingHeight * s);

        var left = (float)setup.LeftMargin;
        var top = (float)setup.TopMargin;
        if (setup.CenterHorizontally)
            left += Math.Max(0, (areaWidth - gridWidth - headingWidth) / 2);
        if (setup.CenterVertically)
            top += Math.Max(0, (areaHeight - gridHeight - headingHeight) / 2);
        var gridLeft = left + headingWidth;
        var gridTop = top + headingHeight;

        // Columns from the left, or from the right on a right-to-left sheet.
        var columns = new List<Placed>();
        var x = Sheet.RightToLeft ? gridLeft + gridWidth : gridLeft;
        foreach (var c in columnIndexes)
        {
            var w = (float)(Grid.Width(c) * s);
            columns.Add(Sheet.RightToLeft ? new Placed(c, x - w, w) : new Placed(c, x, w));
            x += Sheet.RightToLeft ? -w : w;
        }
        var rows = new List<Placed>();
        var y = gridTop;
        foreach (var r in rowIndexes)
        {
            var h = (float)(Grid.Height(r) * s);
            rows.Add(new Placed(r, y, h));
            y += h;
        }
        var gridArea = new SKRect(gridLeft, gridTop, gridLeft + gridWidth, gridTop + gridHeight);
        var columnAt = columns.ToDictionary(p => p.Index);
        var rowAt = rows.ToDictionary(p => p.Index);

        // The header first and the footer last, so the page's text reads from top to bottom.
        DrawHeaderFooter(content, fields, (float)width, (float)height, header: true);
        if (Sheet.Chart is { } chart)
        {
            // A chart sheet: the chart fills the page inside the margins, or keeps its own size and place.
            _charts ??= new ChartFonts(_fonts.Resolver, _fonts.Shaper);
            var (marginLeft, marginTop) = ((float)setup.LeftMargin, (float)setup.TopMargin);
            var printable = new SKRect(marginLeft, marginTop, marginLeft + areaWidth, marginTop + areaHeight);
            var (box, place) = ChartSheetBox(printable);
            ChartDrawer.Draw(content, chart, box, _charts);
            DrawOverChart(content, place, printable);
            DrawHeaderFooter(content, fields, (float)width, (float)height, header: false);
            return content;
        }
        if (columns.Count > 0 && rows.Count > 0)
        {
            var blocks = Blocks(columns, rows);
            DrawFills(content, blocks, columns, rows, columnAt, rowAt);
            DrawBars(content, blocks, columns, rows, columnAt, rowAt);
            if (setup.PrintGridLines)
                DrawGridLines(content, columns, rows, blocks);
            DrawBorders(content, blocks, columns, rows, columnAt, rowAt);
            DrawSparklines(content, columns, rows, columnAt);
            DrawIcons(content, blocks, columns, rows, columnAt, rowAt);
            DrawTexts(content, blocks, columns, rows, columnAt, rowAt, gridArea);
            DrawCellPictures(content, blocks, columns, rows, columnAt, rowAt);
            DrawDrawings(content, columns, rows, gridArea);
        }
        if (setup.PrintHeadings)
            DrawHeadings(content, columns, rows, gridLeft, gridTop, headingWidth, headingHeight);
        DrawHeaderFooter(content, fields, (float)width, (float)height, header: false);
        return content;
    }

    private static IEnumerable<int> Range(int first, int last) => Enumerable.Range(first, Math.Max(0, last - first + 1));

    /// <summary>The indexes from <paramref name="first"/> on whose sizes add up to no more than <paramref name="room"/>.</summary>
    private static IEnumerable<int> Fitting(int first, int last, double[] sizes, double room)
    {
        var used = 0.0;
        for (var i = Math.Max(0, first); i <= last && i < sizes.Length; i++)
        {
            used += sizes[i];
            if (used > room + 0.01)
                yield break;
            yield return i;
        }
    }

    /// <summary>The titles and the page's own indexes that aren't hidden.</summary>
    private static List<int> Visible(IEnumerable<int> titles, int first, int last, double[] sizes) =>
        [.. titles.Concat(Range(first, last)).Where(i => i >= 0 && i < sizes.Length && sizes[i] > 0)];

    /// <summary>
    /// The page in blocks of rows × columns that follow each other in the sheet (titles and the page's own cells are
    /// separate blocks; hidden ones between don't split a block), so cells and merges are looked up per block.
    /// </summary>
    private List<(int Top, int Bottom, int Left, int Right)> Blocks(List<Placed> columns, List<Placed> rows)
    {
        static List<(int, int)> Runs(List<Placed> placed, Func<int, int, double> span)
        {
            var runs = new List<(int, int)>();
            foreach (var p in placed)
            {
                if (runs.Count > 0 && p.Index > runs[^1].Item2 && span(runs[^1].Item2 + 1, p.Index) <= 0)
                    runs[^1] = (runs[^1].Item1, p.Index);
                else
                    runs.Add((p.Index, p.Index));
            }
            return runs;
        }
        var blocks = new List<(int, int, int, int)>();
        foreach (var (top, bottom) in Runs(rows, Grid.RowSpan))
            foreach (var (left, right) in Runs(columns, Grid.ColumnSpan))
                blocks.Add((top, bottom, left, right));
        return blocks;
    }

    /// <summary>The blank cells a conditional format changes in a block.</summary>
    private IEnumerable<(int Row, int Column, CellStyle Style)> Blanks(int top, int bottom, int left, int right)
    {
        if (_blanks.Count == 0)
            yield break;
        for (var row = top; row <= bottom; row++)
        {
            if (!_blanks.TryGetValue(row, out var list))
                continue;
            foreach (var (column, style) in list)
            {
                if (column >= left && column <= right)
                    yield return (row, column, style);
            }
        }
    }

    private CellStyle StyleAt(int row, int column, SheetCell? cell) =>
        _conditional.Styles.TryGetValue((row, column), out var conditional) ? conditional : cell?.Style ?? CellStyle.Default;

    private SKRect CellRect(Placed column, Placed row) => new(column.Start, row.Start, column.End, row.End);

    /// <summary>The positions in <paramref name="placed"/> of its first and last index within first..last; null when none is.</summary>
    private static (int, int)? Between(List<Placed> placed, int first, int last)
    {
        var from = LowerBound(placed, first);
        var to = LowerBound(placed, last + 1) - 1;
        return from <= to ? (from, to) : null;
    }

    /// <summary>The position of the first placed index at or after <paramref name="index"/>.</summary>
    private static int LowerBound(List<Placed> placed, long index)
    {
        int low = 0, high = placed.Count;
        while (low < high)
        {
            var mid = (low + high) >>> 1;
            if (placed[mid].Index < index)
                low = mid + 1;
            else
                high = mid;
        }
        return low;
    }

    /// <summary>
    /// Where a merged area lies on the page, whole (also the part off the page, for centring its text) and the part
    /// that shows; null when none of it shows.
    /// </summary>
    private (SKRect Whole, SKRect Shown)? MergeRect(CellRange merge, List<Placed> columns, List<Placed> rows)
    {
        // The placed columns and rows ascend by index (the titles, then the page's own), and lie side by side.
        if (Between(columns, merge.Left, merge.Right) is not (int c0, int c1) || Between(rows, merge.Top, merge.Bottom) is not (int r0, int r1))
            return null;
        var (firstColumn, lastColumn, firstRow, lastRow) = (columns[c0], columns[c1], rows[r0], rows[r1]);
        var shown = new SKRect(Math.Min(firstColumn.Start, lastColumn.Start), Math.Min(firstRow.Start, lastRow.Start),
            Math.Max(firstColumn.End, lastColumn.End), Math.Max(firstRow.End, lastRow.End));
        var before = (float)(Grid.ColumnSpan(merge.Left, firstColumn.Index) * _scale);
        var wide = (float)(Grid.ColumnSpan(merge.Left, merge.Right + 1) * _scale);
        var above = (float)(Grid.RowSpan(merge.Top, firstRow.Index) * _scale);
        var tall = (float)(Grid.RowSpan(merge.Top, merge.Bottom + 1) * _scale);
        var wholeLeft = Sheet.RightToLeft ? firstColumn.End + before - wide : firstColumn.Start - before;
        var whole = new SKRect(wholeLeft, firstRow.Start - above, wholeLeft + wide, firstRow.Start - above + tall);
        return (whole, shown);
    }

    // ───────────────────────── Fills ─────────────────────────

    private void DrawFills(PageContent page, List<(int Top, int Bottom, int Left, int Right)> blocks, List<Placed> columns, List<Placed> rows,
        Dictionary<int, Placed> columnAt, Dictionary<int, Placed> rowAt)
    {
        var fills = new List<(SKRect Rect, CellStyle Style)>();
        var mergesDone = new HashSet<CellRange>();
        foreach (var (top, bottom, left, right) in blocks)
        {
            foreach (var (row, column, cell) in _index.Cells(top, bottom, left, right))
            {
                if (_index.Merge(row, column) is not null || !columnAt.TryGetValue(column, out var c) || !rowAt.TryGetValue(row, out var r))
                    continue;
                var style = StyleAt(row, column, cell);
                if (style.Fill is not null || style.Gradient is not null)
                    fills.Add((CellRect(c, r), style));
            }
            foreach (var merge in _index.Merges(top, bottom, left, right))
            {
                if (!mergesDone.Add(merge) || MergeRect(merge, columns, rows) is not { } rect)
                    continue;
                var anchor = _index.Get(merge.Top, merge.Left);
                var style = StyleAt(merge.Top, merge.Left, anchor);
                if (style.Fill is not null || style.Gradient is not null)
                    fills.Add((rect.Shown, style));
            }
            // Conditional fills on blank cells (containsBlanks).
            foreach (var (row, column, style) in Blanks(top, bottom, left, right))
            {
                if (style.Fill is null || _index.Merge(row, column) is not null || !columnAt.TryGetValue(column, out var c) || !rowAt.TryGetValue(row, out var r))
                    continue;
                fills.Add((CellRect(c, r), style));
            }
        }
        if (fills.Count == 0)
            return;
        page.Draw(canvas =>
        {
            using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
            foreach (var (rect, style) in fills)
            {
                if (style.Gradient is { Stops.Count: >= 2 } gradient)
                {
                    var angle = gradient.Degree * Math.PI / 180;
                    var (dx, dy) = ((float)Math.Cos(angle), (float)Math.Sin(angle));
                    var (cx, cy) = (rect.MidX, rect.MidY);
                    var half = (Math.Abs(dx) * rect.Width + Math.Abs(dy) * rect.Height) / 2;
                    using var shader = SKShader.CreateLinearGradient(new SKPoint(cx - dx * half, cy - dy * half), new SKPoint(cx + dx * half, cy + dy * half),
                        [.. gradient.Stops.Select(stop => SheetColors.Parse(stop.Color, SKColors.White))],
                        [.. gradient.Stops.Select(stop => (float)Math.Clamp(stop.Position, 0, 1))], SKShaderTileMode.Clamp);
                    paint.Shader = shader;
                    canvas.DrawRect(rect, paint);
                    paint.Shader = null;
                    continue;
                }
                paint.Color = FillColor(style);
                canvas.DrawRect(rect, paint);
            }
        });
    }

    // ───────────────────────── Data bars and icons ─────────────────────────

    /// <summary>The cells with a number on the page that a rule gave something, with their place, merged ones as one.</summary>
    private IEnumerable<((int Row, int Column) Position, CellStyle Style, T Drawn, SKRect Whole, SKRect Shown)> Given<T>(IReadOnlyDictionary<(int, int), T> given,
        List<(int Top, int Bottom, int Left, int Right)> blocks, List<Placed> columns, List<Placed> rows, Dictionary<int, Placed> columnAt, Dictionary<int, Placed> rowAt)
    {
        if (given.Count == 0)
            yield break;
        var mergesDone = new HashSet<CellRange>();
        foreach (var (top, bottom, left, right) in blocks)
        {
            foreach (var (row, column, cell) in _index.Cells(top, bottom, left, right))
            {
                if (given.TryGetValue((row, column), out var drawn) && _index.Merge(row, column) is null
                    && columnAt.TryGetValue(column, out var c) && rowAt.TryGetValue(row, out var r))
                    yield return ((row, column), StyleAt(row, column, cell), drawn, CellRect(c, r), CellRect(c, r));
            }
            foreach (var merge in _index.Merges(top, bottom, left, right))
            {
                if (given.TryGetValue((merge.Top, merge.Left), out var drawn) && _index.Get(merge.Top, merge.Left) is { } anchor
                    && mergesDone.Add(merge) && MergeRect(merge, columns, rows) is { } area)
                    yield return ((merge.Top, merge.Left), StyleAt(merge.Top, merge.Left, anchor), drawn, area.Whole, area.Shown);
            }
        }
    }

    /// <summary>The data bars, a pixel inside their cells: over the fills, under gridlines, borders and text.</summary>
    private void DrawBars(PageContent page, List<(int Top, int Bottom, int Left, int Right)> blocks, List<Placed> columns, List<Placed> rows,
        Dictionary<int, Placed> columnAt, Dictionary<int, Placed> rowAt)
    {
        var bars = Given(_conditional.Bars, blocks, columns, rows, columnAt, rowAt).Select(b => (b.Drawn, b.Whole, b.Shown)).ToList();
        if (bars.Count == 0)
            return;
        var pixel = 0.75f * _scale;
        page.Draw(canvas =>
        {
            using var paint = new SKPaint { IsAntialias = true };
            foreach (var (drawn, whole, shown) in bars)
            {
                var room = SKRect.Inflate(whole, -Math.Min(pixel, whole.Width / 4), -Math.Min(pixel, whole.Height / 4));
                if (room.Width <= 0 || room.Height <= 0)
                    continue;
                var backwards = drawn.Bar.RightToLeft ?? Sheet.RightToLeft;
                float X(double at) => (float)(backwards ? room.Right - at * room.Width : room.Left + at * room.Width);
                canvas.Save();
                canvas.ClipRect(shown);
                var (from, to) = (X(drawn.From), X(drawn.To));
                if (Math.Abs(to - from) > 0.01f)
                {
                    var rect = new SKRect(Math.Min(from, to), room.Top, Math.Max(from, to), room.Bottom);
                    var color = SheetColors.Parse(drawn.Negative ? drawn.Bar.Negative ?? drawn.Bar.Color : drawn.Bar.Color, SKColors.Gray);
                    paint.Style = SKPaintStyle.Fill;
                    paint.Color = color;
                    // A gradient fades towards the bar's end, to a tenth of its colour.
                    using var shader = drawn.Bar.Gradient
                        ? SKShader.CreateLinearGradient(new SKPoint(from, 0), new SKPoint(to, 0), [color, Faded(color)], SKShaderTileMode.Clamp)
                        : null;
                    paint.Shader = shader;
                    canvas.DrawRect(rect, paint);
                    paint.Shader = null;
                    if ((drawn.Negative ? drawn.Bar.NegativeBorder ?? drawn.Bar.Border : drawn.Bar.Border) is { } border)
                    {
                        paint.Style = SKPaintStyle.Stroke;
                        paint.StrokeWidth = pixel;
                        paint.Color = SheetColors.Parse(border, color);
                        var inset = Math.Min(pixel, Math.Min(rect.Width, rect.Height)) / 2;
                        canvas.DrawRect(SKRect.Inflate(rect, -inset, -inset), paint);
                    }
                }
                if (drawn.Axis is { } axis)
                {
                    paint.Style = SKPaintStyle.Stroke;
                    paint.StrokeWidth = pixel;
                    paint.Color = SheetColors.Parse(drawn.Bar.AxisColor, SKColors.Black);
                    using var dashes = SKPathEffect.CreateDash([2 * pixel, pixel], 0);
                    paint.PathEffect = dashes;
                    canvas.DrawLine(X(axis), whole.Top, X(axis), whole.Bottom, paint);
                    paint.PathEffect = null;
                }
                canvas.Restore();
            }
        });

        static SKColor Faded(SKColor color)
        {
            static byte Fade(byte part) => (byte)(255 - (255 - part) / 10);
            return new SKColor(Fade(color.Red), Fade(color.Green), Fade(color.Blue));
        }
    }

    /// <summary>The sparklines: over the fills and lines, under the text.</summary>
    private void DrawSparklines(PageContent page, List<Placed> columns, List<Placed> rows, Dictionary<int, Placed> columnAt)
    {
        var drawn = new List<(SparklineFigures Sparkline, SKRect Whole, SKRect Shown)>();
        foreach (var row in rows)
        {
            foreach (var (cell, figures) in _sparklines[row.Index])
            {
                if (columnAt.TryGetValue(cell.Column, out var column))
                    drawn.Add((figures, CellRect(column, row), CellRect(column, row)));
            }
        }
        foreach (var (merge, figures) in _mergedSparklines)
        {
            if (MergeRect(merge, columns, rows) is { } area)
                drawn.Add((figures, area.Whole, area.Shown));
        }
        if (drawn.Count == 0)
            return;
        page.Draw(canvas =>
        {
            foreach (var (sparkline, whole, shown) in drawn)
            {
                canvas.Save();
                canvas.ClipRect(shown);
                SparklineDrawer.Draw(canvas, sparkline, whole, _scale);
                canvas.Restore();
            }
        });
    }

    /// <summary>An icon's size on a page: 16 pixels beside Excel's 11 point text, growing with it, and never higher than its cell.</summary>
    private float IconSize(CellStyle style, SKRect cell) =>
        (float)Math.Max(0, Math.Min((style.FontSize ?? _book.DefaultFontSize) * 12 / 11 * _scale, Math.Min(cell.Height, cell.Width) - 0.75f * _scale));

    /// <summary>The icons: at the start of their cells, beside the value; an icon alone goes where the value would, if the cell says where.</summary>
    private void DrawIcons(PageContent page, List<(int Top, int Bottom, int Left, int Right)> blocks, List<Placed> columns, List<Placed> rows,
        Dictionary<int, Placed> columnAt, Dictionary<int, Placed> rowAt)
    {
        var icons = new List<(CellIcon Icon, SKRect Box, SKRect Shown)>();
        foreach (var (position, style, icon, whole, shown) in Given(_conditional.Icons, blocks, columns, rows, columnAt, rowAt))
        {
            var size = IconSize(style, whole);
            if (size <= 0 || icon.Set == ConditionalIcons.None)
                continue;
            var gap = Math.Min(CellText.Padding * _scale, Math.Max(0, whole.Width - size) / 2);
            var align = _conditional.WithoutValue.Contains(position) && style.Align is CellAlign.Center or CellAlign.Right ? style.Align : Sheet.RightToLeft ? CellAlign.Right : CellAlign.Left;
            var x = align switch
            {
                CellAlign.Center => whole.MidX - size / 2,
                CellAlign.Right => whole.Right - gap - size,
                _ => whole.Left + gap,
            };
            var y = style.VerticalAlign switch
            {
                CellVerticalAlign.Top => whole.Top + (whole.Height - size > 1.5f * _scale ? 0.75f * _scale : (whole.Height - size) / 2),
                CellVerticalAlign.Center => whole.MidY - size / 2,
                _ => whole.Bottom - size - (whole.Height - size > 1.5f * _scale ? 0.75f * _scale : (whole.Height - size) / 2),
            };
            icons.Add((icon, SKRect.Create(x, y, size, size), shown));
        }
        if (icons.Count == 0)
            return;
        page.Draw(canvas =>
        {
            foreach (var (icon, box, shown) in icons)
            {
                canvas.Save();
                canvas.ClipRect(shown);
                ConditionalIcons.Draw(canvas, icon, box);
                canvas.Restore();
            }
        });
    }

    /// <summary>What an icon leaves of its cell for the value.</summary>
    private SKRect BesideIcon(int row, int column, CellStyle style, SKRect cell)
    {
        if (!_conditional.Icons.TryGetValue((row, column), out var icon) || icon.Set == ConditionalIcons.None)
            return cell;
        var taken = Math.Min(IconSize(style, cell) + CellText.Padding * _scale, cell.Width);
        return Sheet.RightToLeft ? cell with { Right = cell.Right - taken } : cell with { Left = cell.Left + taken };
    }

    /// <summary>A solid fill's colour; a pattern as the mix of its colour and background it looks like from afar.</summary>
    internal static SKColor FillColor(CellStyle style)
    {
        var color = SheetColors.Parse(style.Fill, SKColors.White);
        if (style.FillPattern is not { } pattern)
            return color;
        var density = pattern switch
        {
            "darkGray" => 0.75,
            "mediumGray" => 0.5,
            "lightGray" => 0.25,
            "gray125" => 0.125,
            "gray0625" => 0.0625,
            "darkHorizontal" or "darkVertical" or "darkDown" or "darkUp" or "darkGrid" or "darkTrellis" => 0.5,
            _ => 0.25,
        };
        var background = SheetColors.Parse(style.PatternBackground, SKColors.White);
        byte Mix(byte a, byte b) => (byte)Math.Round(b + (a - b) * density);
        return new SKColor(Mix(color.Red, background.Red), Mix(color.Green, background.Green), Mix(color.Blue, background.Blue));
    }

    // ───────────────────────── Gridlines and borders ─────────────────────────

    private void DrawGridLines(PageContent page, List<Placed> columns, List<Placed> rows, List<(int Top, int Bottom, int Left, int Right)> blocks)
    {
        // The placed columns and rows lie side by side: one line per boundary across the whole grid, broken only
        // where a merged area covers it (merged areas have no gridlines inside).
        var top = rows.Min(r => r.Start);
        var bottom = rows.Max(r => r.End);
        var left = columns.Min(c => c.Start);
        var right = columns.Max(c => c.End);
        var xs = columns.SelectMany(c => new[] { c.Start, c.End }).Distinct().Order().ToArray();
        var ys = rows.SelectMany(r => new[] { r.Start, r.End }).Distinct().Order().ToArray();
        var gapsX = new Dictionary<int, List<(float, float)>>();
        var gapsY = new Dictionary<int, List<(float, float)>>();
        foreach (var merge in blocks.SelectMany(b => _index.Merges(b.Top, b.Bottom, b.Left, b.Right)).Distinct())
        {
            if (MergeRect(merge, columns, rows) is not { } rect)
                continue;
            var m = rect.Shown;
            for (var i = Above(xs, m.Left + 0.01f); i < xs.Length && xs[i] < m.Right - 0.01f; i++)
                Gap(gapsX, i, m.Top, m.Bottom);
            for (var i = Above(ys, m.Top + 0.01f); i < ys.Length && ys[i] < m.Bottom - 0.01f; i++)
                Gap(gapsY, i, m.Left, m.Right);
        }
        var vertical = new List<(float X, float Y0, float Y1)>();
        var horizontal = new List<(float Y, float X0, float X1)>();
        for (var i = 0; i < xs.Length; i++)
        {
            foreach (var (y0, y1) in Pieces(top, bottom, gapsX.GetValueOrDefault(i)))
                vertical.Add((xs[i], y0, y1));
        }
        for (var i = 0; i < ys.Length; i++)
        {
            foreach (var (x0, x1) in Pieces(left, right, gapsY.GetValueOrDefault(i)))
                horizontal.Add((ys[i], x0, x1));
        }
        page.Draw(canvas =>
        {
            using var paint = new SKPaint { Color = SKColors.Black, StrokeWidth = 0.4f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            foreach (var (gx, y0, y1) in vertical)
                canvas.DrawLine(gx, y0, gx, y1, paint);
            foreach (var (gy, x0, x1) in horizontal)
                canvas.DrawLine(x0, gy, x1, gy, paint);
        });
    }

    /// <summary>The position of the first value above <paramref name="value"/> in an ascending array.</summary>
    private static int Above(float[] values, float value)
    {
        int low = 0, high = values.Length;
        while (low < high)
        {
            var mid = (low + high) >>> 1;
            if (values[mid] <= value)
                low = mid + 1;
            else
                high = mid;
        }
        return low;
    }

    private static void Gap(Dictionary<int, List<(float, float)>> gaps, int line, float from, float to)
    {
        if (!gaps.TryGetValue(line, out var list))
            gaps[line] = list = [];
        list.Add((from, to));
    }

    /// <summary>The parts of <paramref name="from"/>..<paramref name="to"/> outside the gaps.</summary>
    private static List<(float, float)> Pieces(float from, float to, List<(float From, float To)>? gaps)
    {
        if (gaps is null)
            return [(from, to)];
        var pieces = new List<(float, float)>();
        var at = from;
        foreach (var (start, end) in gaps.OrderBy(g => g.From))
        {
            if (start > at + 0.01f)
                pieces.Add((at, Math.Min(start, to)));
            at = Math.Max(at, end);
            if (at >= to)
                break;
        }
        if (at < to - 0.01f)
            pieces.Add((at, to));
        return pieces;
    }

    private void DrawBorders(PageContent page, List<(int Top, int Bottom, int Left, int Right)> blocks, List<Placed> columns, List<Placed> rows,
        Dictionary<int, Placed> columnAt, Dictionary<int, Placed> rowAt)
    {
        var lines = new List<(CellBorder Border, SKPoint From, SKPoint To)>();
        var rtl = Sheet.RightToLeft;
        foreach (var (top, bottom, left, right) in blocks)
        {
            // Every cell of the block that has borders, and the edges of the block where a neighbour off the page has one.
            var positions = new HashSet<(int, int)>();
            foreach (var (row, column, _) in _index.Cells(top, bottom, left, right))
                positions.Add((row, column));
            foreach (var (row, column, _) in _index.Cells(top, bottom, left - 1, left - 1))
                positions.Add((row, left));
            foreach (var (row, column, _) in _index.Cells(top, bottom, right + 1, right + 1))
                positions.Add((row, right));
            foreach (var (row, column, _) in _index.Cells(top - 1, top - 1, left, right))
                positions.Add((top, column));
            foreach (var (row, column, _) in _index.Cells(bottom + 1, bottom + 1, left, right))
                positions.Add((bottom, column));
            foreach (var (row, column, _) in Blanks(top, bottom, left, right))
                positions.Add((row, column));
            foreach (var (row, column) in positions)
            {
                if (!columnAt.TryGetValue(column, out var c) || !rowAt.TryGetValue(row, out var r))
                    continue;
                var style = StyleAt(row, column, _index.Get(row, column));
                var merge = _index.Merge(row, column);
                var rect = CellRect(c, r);
                var (leftX, rightX) = rtl ? (rect.Right, rect.Left) : (rect.Left, rect.Right);
                // A side inside a merged area isn't drawn; the neighbour's border on a shared side counts.
                if (merge is not { } m || column == m.Left)
                    Add(lines, Pick(style.Left, StyleAt(row, column - 1, _index.Get(row, column - 1)).Right), new SKPoint(leftX, rect.Top), new SKPoint(leftX, rect.Bottom));
                if (merge is not { } m2 || column == m2.Right)
                    Add(lines, Pick(style.Right, StyleAt(row, column + 1, _index.Get(row, column + 1)).Left), new SKPoint(rightX, rect.Top), new SKPoint(rightX, rect.Bottom));
                if (merge is not { } m3 || row == m3.Top)
                    Add(lines, Pick(style.Top, StyleAt(row - 1, column, _index.Get(row - 1, column)).Bottom), new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Top));
                if (merge is not { } m4 || row == m4.Bottom)
                    Add(lines, Pick(style.Bottom, StyleAt(row + 1, column, _index.Get(row + 1, column)).Top), new SKPoint(rect.Left, rect.Bottom), new SKPoint(rect.Right, rect.Bottom));
                if (merge is null)
                {
                    Add(lines, style.DiagonalDown, new SKPoint(leftX, rect.Top), new SKPoint(rightX, rect.Bottom));
                    Add(lines, style.DiagonalUp, new SKPoint(leftX, rect.Bottom), new SKPoint(rightX, rect.Top));
                }
            }
            foreach (var merge in _index.Merges(top, bottom, left, right))
            {
                var anchor = StyleAt(merge.Top, merge.Left, _index.Get(merge.Top, merge.Left));
                if ((anchor.DiagonalDown.IsVisible || anchor.DiagonalUp.IsVisible) && MergeRect(merge, columns, rows) is { } area && merge.Top >= top && merge.Left >= left)
                {
                    var (leftX, rightX) = rtl ? (area.Whole.Right, area.Whole.Left) : (area.Whole.Left, area.Whole.Right);
                    Add(lines, anchor.DiagonalDown, new SKPoint(leftX, area.Whole.Top), new SKPoint(rightX, area.Whole.Bottom));
                    Add(lines, anchor.DiagonalUp, new SKPoint(leftX, area.Whole.Bottom), new SKPoint(rightX, area.Whole.Top));
                }
            }
        }
        if (lines.Count == 0)
            return;
        var scale = Math.Max(0.4f, _scale);
        page.Draw(canvas =>
        {
            foreach (var (border, from, to) in lines.Distinct())
                DrawBorder(canvas, border, from, to, scale);
        });
    }

    private static CellBorder Pick(CellBorder own, CellBorder neighbour) => own.IsVisible ? own : neighbour.IsVisible ? neighbour : CellBorder.None;

    private static void Add(List<(CellBorder, SKPoint, SKPoint)> lines, CellBorder border, SKPoint from, SKPoint to)
    {
        if (border.IsVisible)
            lines.Add((border, from, to));
    }

    /// <summary>Excel's border styles: thin 1 px, medium 2 px, thick 3 px, hair, dots, dashes and double lines.</summary>
    internal static void DrawBorder(SKCanvas canvas, CellBorder border, SKPoint from, SKPoint to, float scale)
    {
        var (width, dashes) = border.Style switch
        {
            "hair" => (0.25f, (float[]?)null),
            "medium" => (1.5f, null),
            "thick" => (2.25f, null),
            "dotted" => (0.75f, [0.75f, 0.75f]),
            "dashed" => (0.75f, [2.25f, 0.75f]),
            "mediumDashed" => (1.5f, [6.75f, 2.25f]),
            "dashDot" => (0.75f, [6.75f, 2.25f, 2.25f, 2.25f]),
            "mediumDashDot" or "slantDashDot" => (1.5f, [6.75f, 2.25f, 2.25f, 2.25f]),
            "dashDotDot" => (0.75f, [6.75f, 2.25f, 2.25f, 2.25f, 2.25f, 2.25f]),
            "mediumDashDotDot" => (1.5f, [6.75f, 2.25f, 2.25f, 2.25f, 2.25f, 2.25f]),
            _ => (0.75f, null),
        };
        using var paint = new SKPaint
        {
            Color = SheetColors.Parse(border.Color, SKColors.Black),
            StrokeWidth = width * scale,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
        };
        using var effect = dashes is null ? null : SKPathEffect.CreateDash([.. dashes.Select(d => d * scale)], 0);
        paint.PathEffect = effect;
        if (border.Style == "double")
        {
            // Two lines 1 px wide with 1 px between them.
            paint.StrokeWidth = 0.75f * scale;
            var dx = to.X - from.X;
            var dy = to.Y - from.Y;
            var length = MathF.Max(0.001f, MathF.Sqrt(dx * dx + dy * dy));
            var (nx, ny) = (-dy / length * 0.75f * scale, dx / length * 0.75f * scale);
            canvas.DrawLine(from.X - nx, from.Y - ny, to.X - nx, to.Y - ny, paint);
            canvas.DrawLine(from.X + nx, from.Y + ny, to.X + nx, to.Y + ny, paint);
            return;
        }
        canvas.DrawLine(from, to, paint);
    }

    // ───────────────────────── Text ─────────────────────────

    private void DrawTexts(PageContent page, List<(int Top, int Bottom, int Left, int Right)> blocks, List<Placed> columns, List<Placed> rows,
        Dictionary<int, Placed> columnAt, Dictionary<int, Placed> rowAt, SKRect gridArea)
    {
        var mergesDone = new HashSet<CellRange>();
        foreach (var (top, bottom, left, right) in blocks)
        {
            foreach (var (row, column, stored) in _index.Cells(top, bottom, left, right))
            {
                var cell = _conditional.Cells.GetValueOrDefault((row, column), stored);
                if (cell.Text.Length == 0 || _conditional.WithoutValue.Contains((row, column)) || _index.Merge(row, column) is not null || !columnAt.TryGetValue(column, out var c) || !rowAt.TryGetValue(row, out var r))
                    continue;
                var style = StyleAt(row, column, cell);
                var rect = BesideIcon(row, column, style, CellRect(c, r));
                var (overflowLeft, overflowRight) = Overflow(row, column, left, right, columnAt, style, cell);
                DrawCell(page, cell, style, rect, rect, overflowLeft, overflowRight, gridArea);
            }
            foreach (var merge in _index.Merges(top, bottom, left, right))
            {
                if (!mergesDone.Add(merge) || (_conditional.Cells.GetValueOrDefault((merge.Top, merge.Left)) ?? _index.Get(merge.Top, merge.Left)) is not { Text.Length: > 0 } anchor || _conditional.WithoutValue.Contains((merge.Top, merge.Left))
                    || MergeRect(merge, columns, rows) is not { } area)
                    continue;
                var style = StyleAt(merge.Top, merge.Left, anchor);
                DrawCell(page, anchor, style, BesideIcon(merge.Top, merge.Left, style, area.Whole), area.Shown, area.Whole.Left, area.Whole.Right, gridArea);
            }
        }
    }

    /// <summary>
    /// How far a cell's text may run over its neighbours (Excel's overflow): to the next cell with text, the end of the
    /// block on the page, or a merged area; not for wrapped, rotated, filled, shrunk or numeric text.
    /// </summary>
    private (float Left, float Right) Overflow(int row, int column, int blockLeft, int blockRight,
        Dictionary<int, Placed> columnAt, CellStyle style, SheetCell cell)
    {
        var own = columnAt[column];
        if (cell.IsNumber || CellText.Wraps(style) || style.Rotation != 0 || style.Shrink || style.SpecialAlign == CellSpecialAlign.Fill)
            return (own.Start, own.End);
        var align = Horizontal(style, cell);
        var rtl = Sheet.RightToLeft;
        // In sheet columns: does the text run towards higher columns (right in a left-to-right sheet), lower ones, or both?
        bool towardsHigher = align is CellAlign.Left or CellAlign.Center, towardsLower = align is CellAlign.Right or CellAlign.Center;
        if (rtl)
            (towardsHigher, towardsLower) = (align is CellAlign.Right or CellAlign.Center, align is CellAlign.Left or CellAlign.Center);
        if (style.SpecialAlign == CellSpecialAlign.CenterAcross)
            (towardsHigher, towardsLower) = (true, false);
        var highest = column;
        if (towardsHigher)
        {
            var stop = _index.NextFilled(row, column, 1, blockRight) ?? blockRight + 1;
            for (var c = column + 1; c < stop && c <= blockRight; c++)
            {
                if (_index.Merge(row, c) is not null)
                    break;
                // Centred across: over the empty cells after it that are centred across too.
                if (style.SpecialAlign == CellSpecialAlign.CenterAcross && _index.Get(row, c)?.Style.SpecialAlign != CellSpecialAlign.CenterAcross)
                    break;
                highest = c;
            }
        }
        var lowest = column;
        if (towardsLower)
        {
            var stop = _index.NextFilled(row, column, -1, blockLeft) ?? blockLeft - 1;
            for (var c = column - 1; c > stop && c >= blockLeft; c--)
            {
                if (_index.Merge(row, c) is not null)
                    break;
                lowest = c;
            }
        }
        var a = columnAt.TryGetValue(lowest, out var low) ? low : own;
        var b = columnAt.TryGetValue(highest, out var high) ? high : own;
        return (Math.Min(a.Start, b.Start), Math.Max(a.End, b.End));
    }

    /// <summary>The cell a text centred across is centred in: the cell and the empty ones after it that are centred across.</summary>
    private SKRect AcrossRect(SKRect rect, float overflowLeft, float overflowRight, CellStyle style) =>
        style.SpecialAlign == CellSpecialAlign.CenterAcross ? new SKRect(Math.Min(rect.Left, overflowLeft), rect.Top, Math.Max(rect.Right, overflowRight), rect.Bottom) : rect;

    private static CellAlign Horizontal(CellStyle style, SheetCell cell) => style.SpecialAlign switch
    {
        CellSpecialAlign.CenterAcross => CellAlign.Center,
        _ => style.Align != CellAlign.General ? style.Align
            : cell.IsBoolean || cell.IsError ? CellAlign.Center
            : cell.IsNumber ? CellAlign.Right
            : CellAlign.Left,
    };

    /// <param name="rect">The cell (or merged area, whole).</param>
    /// <param name="shown">What of it shows on the page: text is clipped to it, or to the overflow.</param>
    private void DrawCell(PageContent page, SheetCell cell, CellStyle style, SKRect rect, SKRect shown, float overflowLeft, float overflowRight,
        SKRect gridArea)
    {
        var s = _scale;
        var color = SheetColors.Parse(style.Color, SKColors.Black);
        if (cell.Value is { } value && SheetColors.NumberFormatColor(cell.NumberFormat, value) is { } formatColor && style.Color is null or "#000000")
            color = SheetColors.Parse(formatColor, color);
        rect = AcrossRect(rect, overflowLeft, overflowRight, style);
        var wrap = CellText.Wraps(style);
        var align = Horizontal(style, cell);
        if (Sheet.RightToLeft && style.Align == CellAlign.General && !cell.IsNumber && !cell.IsBoolean && !cell.IsError)
            align = CellAlign.Right;
        var indent = (float)(style.Indent * 3 * _plan.DefaultFont.SpaceWidth * 0.75) * s;
        var padding = CellText.Padding * s;
        var available = Math.Max(1, rect.Width - 2 * padding - indent);
        var text = CellText.Build(_fonts, _book, cell, style, color, wrap);
        if (text.IsEmpty)
            return;
        var textScale = s;

        if (style.Rotation is not (0 or CellStyle.Stacked))
        {
            DrawRotated(page, text, style, rect, Intersect(shown, gridArea), align, s);
            return;
        }

        // Numbers that don't fit: General shows fewer decimals, every other format ####.
        if (cell.IsNumber && !wrap && !style.Shrink && text.SingleLineWidth() * s > available + 0.01f)
        {
            var replacement = ShorterNumber(cell, available / s, style, color);
            text = CellText.Build(_fonts, _book, cell, style, color, false, replacement);
        }
        if (style.Shrink && !wrap)
        {
            var width = text.SingleLineWidth() * s;
            if (width > available)
                textScale = s * available / width;
        }
        if (style.SpecialAlign == CellSpecialAlign.Fill && !wrap)
        {
            // As many copies as fit the cell, but never more text than a cell holds (text of almost no width).
            var one = text.SingleLineWidth();
            var copies = one > 0 && text.Text.Length > 0 ? (int)Math.Min(Math.Floor(available / s / one), MaxFillCharacters / text.Text.Length) : 0;
            if (copies > 1)
                text = CellText.Build(_fonts, _book, cell, style, color, false, string.Concat(Enumerable.Repeat(text.Text, Math.Min(copies, 1000))));
        }

        var lines = style.Rotation == CellStyle.Stacked
            ? StackedLines(text.Text)
            : text.Lines(wrap ? available / textScale : float.MaxValue, wrap);
        var heights = lines.Select(l => text.LineMetrics(l.Start, l.End)).ToList();
        var blockHeight = heights.Sum(h => h.LineHeight) * textScale;
        var vertical = style.VerticalJustify ? CellVerticalAlign.Top : style.VerticalAlign;
        var y = vertical switch
        {
            CellVerticalAlign.Top => rect.Top,
            CellVerticalAlign.Center => (rect.Top + rect.Bottom - blockHeight) / 2,
            _ => rect.Bottom - blockHeight,
        };
        // Lines spread over the cell's height (vertical justify / distributed).
        var gap = style.VerticalJustify && lines.Count > 1 ? Math.Max(0, (rect.Height - blockHeight) / (lines.Count - 1)) : 0;

        var clip = Intersect(new SKRect(Math.Min(overflowLeft, rect.Left), shown.Top, Math.Max(overflowRight, rect.Right), shown.Bottom), gridArea);
        if (wrap || style.Rotation == CellStyle.Stacked)
            clip = Intersect(shown, gridArea);
        for (var i = 0; i < lines.Count; i++)
        {
            var (start, end) = lines[i];
            var (ascent, _, lineHeight) = heights[i];
            var baseline = y + (0.75f + ascent) * textScale;
            var lineWidth = text.Width(start, end) * textScale;
            var spaceExtra = 0f;
            var lineAlign = style.Rotation == CellStyle.Stacked ? CellAlign.Center : align;
            var justify = style.SpecialAlign == CellSpecialAlign.Justify && i < lines.Count - 1 || style.SpecialAlign == CellSpecialAlign.Distributed;
            var spaces = text.Text.AsSpan(start, end - start).Count(' ');
            if (justify && spaces > 0)
            {
                spaceExtra = Math.Max(0, (available - lineWidth) / spaces);
                lineAlign = CellAlign.Left;
            }
            else if (style.SpecialAlign == CellSpecialAlign.Distributed)
            {
                lineAlign = CellAlign.Center;
            }
            var x = lineAlign switch
            {
                CellAlign.Right => rect.Right - padding - (style.Align == CellAlign.Right || style.SpecialAlign == CellSpecialAlign.Distributed ? indent : 0) - lineWidth,
                CellAlign.Center => (rect.Left + rect.Right - lineWidth) / 2,
                _ => rect.Left + padding + indent,
            };
            // Only the characters that show: text clipped by a neighbour isn't in the PDF either.
            foreach (var (from, to, offset) in text.Visible(start, end, x, textScale, spaceExtra, clip.Left, clip.Right))
                text.Draw(page, from, to, x + offset, baseline, textScale, null, spaceExtra, clip);
            y += lineHeight * textScale + gap;
        }
    }

    private static SKRect Intersect(SKRect a, SKRect b)
    {
        var r = a;
        return r.IntersectsWith(b) ? SKRect.Intersect(a, b) : new SKRect(a.Left, a.Top, a.Left, a.Top);
    }

    /// <summary>Each character on a line of its own (Excel's stacked text).</summary>
    private static List<(int Start, int End)> StackedLines(string text)
    {
        var lines = new List<(int, int)>();
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var start = elements.ElementIndex;
            var element = elements.GetTextElement();
            if (element is "\n" or "\r" or "\r\n")
                continue;
            lines.Add((start, start + element.Length));
        }
        return lines;
    }

    /// <summary>What a number shows when it is wider than its cell: General with fewer decimals (or in E notation), else ####.</summary>
    private string ShorterNumber(SheetCell cell, float available, CellStyle style, SKColor color)
    {
        if (cell.NumberFormat is null && cell.Value is { } value && !cell.IsBoolean)
        {
            for (var decimals = 9; decimals >= 0; decimals--)
            {
                var candidate = Math.Round(value, decimals).ToString(decimals == 0 ? "0" : "0." + new string('#', decimals), CultureInfo.InvariantCulture);
                if (Measure(cell, style, color, candidate) <= available)
                    return candidate;
            }
            for (var digits = 5; digits >= 0; digits--)
            {
                var candidate = value.ToString(digits == 0 ? "0E+00" : "0." + new string('#', digits) + "E+00", CultureInfo.InvariantCulture);
                if (Measure(cell, style, color, candidate) <= available)
                    return candidate;
            }
        }
        var hash = Measure(cell, style, color, "#");
        var count = hash > 0 ? (int)Math.Floor(available / hash) : 0;
        return new string('#', Math.Clamp(count, 1, 255));
    }

    private float Measure(SheetCell cell, CellStyle style, SKColor color, string candidate) =>
        CellText.Build(_fonts, _book, cell, style, color, false, candidate).SingleLineWidth();

    /// <summary>Text turned by its angle around the middle of its box, the box placed in the cell by the alignment.</summary>
    private static void DrawRotated(PageContent page, StyledText text, CellStyle style, SKRect rect, SKRect clip, CellAlign align, float s)
    {
        var lines = text.Lines(float.MaxValue, wrap: false);
        var width = lines.Select(l => text.Width(l.Start, l.End)).DefaultIfEmpty(0).Max() * s;
        var heights = lines.Select(l => text.LineMetrics(l.Start, l.End)).ToList();
        var height = heights.Sum(h => h.LineHeight) * s;
        var angle = style.Rotation * MathF.PI / 180;
        var boxWidth = MathF.Abs(MathF.Cos(angle)) * width + MathF.Abs(MathF.Sin(angle)) * height;
        var boxHeight = MathF.Abs(MathF.Sin(angle)) * width + MathF.Abs(MathF.Cos(angle)) * height;
        var padding = CellText.Padding * s;
        var cx = align switch
        {
            CellAlign.Right => rect.Right - padding - boxWidth / 2,
            CellAlign.Center => rect.MidX,
            _ => rect.Left + padding + boxWidth / 2,
        };
        var cy = style.VerticalAlign switch
        {
            CellVerticalAlign.Top => rect.Top + boxHeight / 2,
            CellVerticalAlign.Center => rect.MidY,
            _ => rect.Bottom - boxHeight / 2,
        };
        // Skia turns clockwise for positive degrees on a y-down page; Excel's angles turn counter-clockwise.
        var matrix = SKMatrix.CreateTranslation(cx, cy).PreConcat(SKMatrix.CreateRotationDegrees(-style.Rotation)).PreConcat(SKMatrix.CreateTranslation(-width / 2, -height / 2));
        var y = 0f;
        for (var i = 0; i < lines.Count; i++)
        {
            var (start, end) = lines[i];
            var lineWidth = text.Width(start, end) * s;
            var x = align switch
            {
                CellAlign.Right => width - lineWidth,
                CellAlign.Center => (width - lineWidth) / 2,
                _ => 0,
            };
            text.Draw(page, start, end, x, y + (0.75f + heights[i].Ascent) * s, s, matrix, 0, clip);
            y += heights[i].LineHeight * s;
        }
    }

    // ───────────────────────── Chart sheets ─────────────────────────

    /// <summary>
    /// Where a chart sheet's chart prints in <paramref name="printable"/>, and how its anchor's space (points) maps onto
    /// the page. The chart fills the page (Excel's "use full page") unless the sheet isn't sized to the window and the
    /// chart's anchor is clearly smaller than the page and inside it: then it prints at its own size and place.
    /// </summary>
    internal (SKRect Box, SKMatrix Place) ChartSheetBox(SKRect printable)
    {
        if (Sheet.ChartAnchor is not { } anchor || !(anchor.Width > 0 && anchor.Height > 0) || !double.IsFinite(anchor.X + anchor.Y + anchor.Width + anchor.Height))
            return (printable, SKMatrix.CreateTranslation(printable.Left, printable.Top));
        const double Slack = 1;
        var own = !Sheet.ChartFillsPage && anchor.X + anchor.Width <= printable.Width + Slack && anchor.Y + anchor.Height <= printable.Height + Slack
            && (anchor.Width < printable.Width * 0.95 || anchor.Height < printable.Height * 0.95);
        if (own)
        {
            var box = SKRect.Create(printable.Left + (float)anchor.X, printable.Top + (float)anchor.Y, (float)anchor.Width, (float)anchor.Height);
            return (box, SKMatrix.CreateTranslation(printable.Left, printable.Top));
        }
        var (sx, sy) = ((float)(printable.Width / anchor.Width), (float)(printable.Height / anchor.Height));
        // The anchor's corner goes to the printable area's, its size to the area's.
        var place = SKMatrix.CreateTranslation((float)-anchor.X, (float)-anchor.Y).PostConcat(SKMatrix.CreateScale(sx, sy))
            .PostConcat(SKMatrix.CreateTranslation(printable.Left, printable.Top));
        return (printable, place);
    }

    /// <summary>The pictures and shapes over a chart sheet's chart (its drawing's other anchors and the chart's userShapes).</summary>
    private void DrawOverChart(PageContent page, SKMatrix place, SKRect printable)
    {
        var placed = new List<(SheetDrawing, SKImage?, SKRect)>();
        foreach (var (drawing, image) in _drawings)
        {
            if (drawing is SheetChart || drawing.To is not null || !(drawing.Width >= 0 && drawing.Height >= 0))
                continue;
            var rect = place.MapRect(SKRect.Create((float)drawing.OffsetX, (float)drawing.OffsetY, (float)drawing.Width, (float)drawing.Height));
            if (!float.IsFinite(rect.Width) || !float.IsFinite(rect.Height) || drawing is SheetPicture && (rect.Width <= 0 || rect.Height <= 0))
                continue;
            if (drawing.Part is { } part)
                rect = new SKRect(rect.Left + (float)part.Left * rect.Width, rect.Top + (float)part.Top * rect.Height,
                    rect.Left + (float)part.Right * rect.Width, rect.Top + (float)part.Bottom * rect.Height);
            placed.Add((drawing, image, rect));
        }
        if (placed.Count > 0)
            DrawPlaced(page, placed, printable, (place.ScaleX + place.ScaleY) / 2);
    }

    // ───────────────────────── Pictures in cells ─────────────────────────

    /// <summary>The pictures that are cells' values, each in its cell or merged area, a pixel off the gridlines.</summary>
    private void DrawCellPictures(PageContent page, List<(int Top, int Bottom, int Left, int Right)> blocks, List<Placed> columns, List<Placed> rows,
        Dictionary<int, Placed> columnAt, Dictionary<int, Placed> rowAt)
    {
        const float Pixel = 0.75f;
        var pictures = new List<(SKImage Image, SKRect Box, SKRect Shown)>();
        void Add(CellPicture picture, CellStyle style, SKRect whole, SKRect shown)
        {
            var inset = Math.Min(Pixel * _scale, Math.Min(whole.Width, whole.Height) / 4);
            var inner = SKRect.Inflate(whole, -inset, -inset);
            if (inner.Width <= 0 || inner.Height <= 0 || _cellPicture(picture) is not { } image)
                return;
            var box = picture.Place(inner.Width, inner.Height, style, _scale);
            box.Offset(inner.Left, inner.Top);
            var clip = SKRect.Intersect(inner, shown);
            if (!clip.IsEmpty)
                pictures.Add((image, box, clip));
        }
        var mergesDone = new HashSet<CellRange>();
        foreach (var (top, bottom, left, right) in blocks)
        {
            foreach (var (row, column, cell) in _index.Cells(top, bottom, left, right))
            {
                if (cell.Picture is { } picture && _index.Merge(row, column) is null && columnAt.TryGetValue(column, out var c) && rowAt.TryGetValue(row, out var r))
                    Add(picture, StyleAt(row, column, cell), CellRect(c, r), CellRect(c, r));
            }
            foreach (var merge in _index.Merges(top, bottom, left, right))
            {
                if (_index.Get(merge.Top, merge.Left) is { Picture: { } picture } anchor && mergesDone.Add(merge) && MergeRect(merge, columns, rows) is { } area)
                    Add(picture, StyleAt(merge.Top, merge.Left, anchor), area.Whole, area.Shown);
            }
        }
        if (pictures.Count == 0)
            return;
        page.Draw(canvas =>
        {
            using var paint = new SKPaint { IsAntialias = true };
            foreach (var (image, box, shown) in pictures)
            {
                canvas.Save();
                canvas.ClipRect(shown);
                canvas.DrawImage(image, box, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
                canvas.Restore();
            }
        });
    }

    // ───────────────────────── Pictures and shapes ─────────────────────────

    private void DrawDrawings(PageContent page, List<Placed> columns, List<Placed> rows, SKRect area)
    {
        var shownNotes = Sheet.PageSetup.Comments == SheetCommentsPrint.AsDisplayed && Sheet.Comments.Any(c => c.Shown);
        if (_drawings.Count == 0 && !shownNotes)
            return;
        var s = _scale;
        var first = columns.MinBy(c => c.Index);
        var top = rows.MinBy(r => r.Index);
        var placed = new List<(SheetDrawing, SKImage?, SKRect)>();
        foreach (var (drawing, image) in _drawings)
        {
            if (Place(drawing, first, top, area) is { } rect)
                placed.Add((drawing, image, rect));
        }
        // Shown notes over everything else, each with a line from its box to its cell's corner.
        var callouts = new List<(SKPoint From, SKPoint To)>();
        if (shownNotes)
        {
            foreach (var comment in Sheet.Comments.Where(c => c.Shown))
            {
                var box = comment.Box ?? SheetComments.DefaultBox(comment);
                box = box with { Text = box.Text ?? SheetComments.BoxText(comment) };
                if (Place(box, first, top, area, onlyShown: false) is not { } rect)
                    continue;
                var cornerX = (float)(Grid.ColumnSpan(first.Index, comment.Column + 1) * s);
                var corner = new SKPoint(Sheet.RightToLeft ? first.End - cornerX : first.Start + cornerX, top.Start + (float)(Grid.RowSpan(top.Index, comment.Row) * s));
                var reach = SKRect.Union(rect, SKRect.Create(corner.X, corner.Y, 0, 0));
                if (!reach.IntersectsWith(area))
                    continue;
                if (!rect.Contains(corner))
                    callouts.Add((corner, new SKPoint(Math.Clamp(corner.X, rect.Left, rect.Right), Math.Clamp(corner.Y, rect.Top, rect.Bottom))));
                placed.Add((box, null, rect));
            }
        }
        if (callouts.Count > 0)
        {
            page.Draw(canvas =>
            {
                canvas.Save();
                canvas.ClipRect(area);
                using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = SKColors.Black, StrokeWidth = 0.75f * s };
                foreach (var (from, to) in callouts)
                    canvas.DrawLine(from, to, paint);
                canvas.Restore();
            });
        }
        if (placed.Count > 0)
            DrawPlaced(page, placed, area, s);
    }

    /// <summary>
    /// Where a drawing lies on the page, placed from the page's first column and row (drawings over print titles are
    /// left out); null when it can't be placed or, with <paramref name="onlyShown"/>, lies off the page.
    /// </summary>
    private SKRect? Place(SheetDrawing drawing, Placed first, Placed top, SKRect area, bool onlyShown = true)
    {
        var s = _scale;
        var dx = (float)((Grid.ColumnSpan(first.Index, drawing.Column) + drawing.OffsetX) * s);
        var dy = (float)((Grid.RowSpan(top.Index, drawing.Row) + drawing.OffsetY) * s);
        var w = (float)((drawing.To is { } to ? Grid.ColumnSpan(drawing.Column, to.Column) + to.OffsetX - drawing.OffsetX : drawing.Width) * s);
        var h = (float)((drawing.To is { } end ? Grid.RowSpan(drawing.Row, end.Row) + end.OffsetY - drawing.OffsetY : drawing.Height) * s);
        // A line is a shape without width or height; a picture needs both.
        if (!float.IsFinite(w) || !float.IsFinite(h) || w < 0 || h < 0 || drawing is SheetPicture && (w == 0 || h == 0))
            return null;
        var x = Sheet.RightToLeft ? first.End - dx - w : first.Start + dx;
        var rect = new SKRect(x, top.Start + dy, x + w, top.Start + dy + h);
        if (drawing.Part is { } part)
            rect = new SKRect(rect.Left + (float)part.Left * w, rect.Top + (float)part.Top * h, rect.Left + (float)part.Right * w, rect.Top + (float)part.Bottom * h);
        // Turned, the drawing stays within the circle around its box.
        var reach = (float)Math.Sqrt(rect.Width * rect.Width + rect.Height * rect.Height) / 2 + 1;
        return !onlyShown || SKRect.Create(rect.MidX - reach, rect.MidY - reach, 2 * reach, 2 * reach).IntersectsWith(area) ? rect : null;
    }

    /// <summary>Placed pictures, shapes and charts in drawing order, clipped to <paramref name="area"/>.</summary>
    private void DrawPlaced(PageContent page, List<(SheetDrawing, SKImage?, SKRect)> placed, SKRect area, float s)
    {
        // Pictures and shapes in runs between charts, which add their text as text; a shape's text ends its run, so
        // what comes after it is drawn over its text.
        for (var start = 0; start < placed.Count;)
        {
            if (placed[start].Item1 is SheetChart chart)
            {
                _charts ??= new ChartFonts(_fonts.Resolver, _fonts.Shaper);
                ChartDrawer.Draw(page, chart.Chart, placed[start].Item3, _charts, s, null, area);
                start++;
                continue;
            }
            var end = start;
            while (end < placed.Count && placed[end].Item1 is not SheetChart)
            {
                end++;
                if (placed[end - 1].Item1 is SheetShape { Text: not null })
                    break;
            }
            var run = placed.GetRange(start, end - start);
            page.Draw(canvas =>
            {
                canvas.ClipRect(area);
                foreach (var (drawing, image, rect) in run)
                    Draw(canvas, drawing, image, rect, s, _fills);
            });
            if (run[^1] is (SheetShape { Text: { } text } shape, _, var box))
                DrawShapeText(page, shape, text, box, area, s);
            start = end;
        }
    }

    /// <summary>A laid line of a shape's text: where it starts (points from the frame's left), its pitch, and the bullet before it.</summary>
    private readonly record struct ShapeLine(StyledText Text, int Start, int End, float Width, float Ascent, float Height, float Pitch,
        CellAlign Align, float Left, StyledText? Bullet, float BulletBack);

    /// <summary>
    /// A shape's text inside its text area (the preset's or freeform outline's text rectangle, else the box) less the
    /// insets, turned with the shape: each paragraph aligned on its own, after its left margin and first-line indent,
    /// with its bullet or number, lines broken at the width when the text wraps and spaced by the paragraph's line
    /// spacing, the block placed by its anchor. Vertical text is laid out across a frame as long as the area is high,
    /// then turned into the area (VerticalText), CJK characters (or, stacked, all) standing upright.
    /// </summary>
    private void DrawShapeText(PageContent page, SheetShape shape, ShapeText text, SKRect anchor, SKRect area, float s)
    {
        var (w, h) = (anchor.Width, anchor.Height);
        if (shape.Part is null && AnchoredTurned(shape, w, h))
            (w, h) = (h, w);
        var inner = new SKRect(0, 0, w, h);
        if (w > 0 && h > 0 && TextArea(shape, w / s, h / s) is { Width: > 0, Height: > 0 } textArea)
            inner = new SKRect(textArea.Left * s, textArea.Top * s, textArea.Right * s, textArea.Bottom * s);
        var (insetLeft, insetTop, insetRight, insetBottom) = text.Insets;
        inner = new SKRect(inner.Left + (float)insetLeft * s, inner.Top + (float)insetTop * s, inner.Right - (float)insetRight * s, inner.Bottom - (float)insetBottom * s);
        var vertical = text.Flow != ShapeTextFlow.Across;
        // Vertical text: lines as long as the area is high, the block as thick as it is wide.
        var frame = vertical ? new SKRect(0, 0, Math.Max(0, inner.Height), Math.Max(0, inner.Width)) : inner;
        var width = Math.Max(1, frame.Width / s);
        var laid = new List<ShapeLine>();
        foreach (var paragraph in text.Paragraphs.Take(1000))
        {
            var content = string.Concat(paragraph.Runs.Select(r => r.Text));
            var styled = CellText.Build(_fonts, _book, new SheetCell(content, text.Font) { Runs = paragraph.Runs.Count > 0 ? paragraph.Runs : null }, text.Font,
                SheetColors.Parse(text.Font.Color, SKColors.Black), wrap: true);
            float Pitch(float lineHeight) => paragraph.LineHeight is { } exact ? (float)exact : lineHeight * (float)paragraph.LineSpacing;
            if (styled.IsEmpty)
            {
                // An empty paragraph keeps its line.
                var metrics = _fonts.Pixels(text.Font.FontName ?? _book.DefaultFontName, text.Font.FontSize ?? _book.DefaultFontSize);
                var empty = metrics.LineHeight * 0.75f;
                laid.Add(new ShapeLine(styled, 0, 0, 0, 0, empty, Pitch(empty), paragraph.Align, 0, null, 0));
                continue;
            }
            // The bullet hangs at the first line's indent; the text starts at the left margin when the bullet fits in
            // the hanging indent, else just after the bullet.
            var left = (float)Math.Min(paragraph.Left, width - 1);
            var first = (float)Math.Clamp(paragraph.Left + paragraph.Indent, 0, width - 1);
            StyledText? bullet = null;
            var textFirst = first;
            if (paragraph.Bullet is { } mark)
            {
                bullet = CellText.Build(_fonts, _book, new SheetCell(mark.Text, text.Font) { Runs = [mark] }, text.Font,
                    SheetColors.Parse(text.Font.Color, SKColors.Black), wrap: false);
                var after = bullet.Width(0, bullet.Text.Length);
                var gap = (float)(mark.FontSize ?? 11) * 0.25f;
                textFirst = paragraph.Indent < 0 && first + after + gap <= left ? left : Math.Min(first + after + gap, width - 1);
            }
            var lines = styled.Lines(text.Wrap ? width - left : float.MaxValue, wrap: true, text.Wrap ? width - textFirst : float.MaxValue);
            for (var i = 0; i < lines.Count; i++)
            {
                var (start, end) = lines[i];
                var (ascent, _, lineHeight) = styled.LineMetrics(start, end);
                laid.Add(new ShapeLine(styled, start, end, styled.Width(start, end), ascent, lineHeight, Pitch(lineHeight), paragraph.Align,
                    i == 0 ? textFirst : left, i == 0 ? bullet : null, textFirst - first));
            }
        }
        var total = laid.Sum(l => l.Pitch) * s;
        var y = text.Anchor switch
        {
            CellVerticalAlign.Top => frame.Top,
            CellVerticalAlign.Bottom => frame.Bottom - total,
            _ => (frame.Top + frame.Bottom - total) / 2,
        };
        // The box's own coordinates, turned about its centre as the shape is (mirroring leaves text readable).
        var matrix = SKMatrix.CreateTranslation(anchor.MidX, anchor.MidY).PreConcat(SKMatrix.CreateRotationDegrees((float)shape.Rotation))
            .PreConcat(SKMatrix.CreateTranslation(-w / 2, -h / 2));
        var clip = shape.Rotation == 0 ? SKRect.Intersect(area, anchor) : area;
        if (clip.IsEmpty)
            return;
        // Across text of an unturned shape is drawn in page coordinates; the rest in the box's, through the matrix.
        var direct = !vertical && shape.Rotation == 0;
        var target = vertical ? new PageContent(page.Width, page.Height) : page;
        foreach (var line in laid)
        {
            if (line.End > line.Start)
            {
                var x = line.Align switch
                {
                    CellAlign.Right => frame.Right - line.Width * s,
                    CellAlign.Center => (frame.Left + line.Left * s + frame.Right - line.Width * s) / 2,
                    _ => frame.Left + line.Left * s,
                };
                // Less room than the line's own height takes it from above the text.
                var baseline = y + line.Pitch * s - (line.Height - 0.75f - line.Ascent) * s;
                var (dx, dy) = direct ? (anchor.Left, anchor.Top) : (0f, 0f);
                SKMatrix? transform = direct || vertical ? null : matrix;
                SKRect? lineClip = vertical ? null : clip;
                line.Bullet?.Draw(target, 0, line.Bullet.Text.Length, dx + x - line.BulletBack * s, dy + baseline, s, transform, 0, lineClip);
                line.Text.Draw(target, line.Start, line.End, dx + x, dy + baseline, s, transform, 0, lineClip);
            }
            y += line.Pitch * s;
        }
        if (!vertical)
            return;
        var upward = text.Flow == ShapeTextFlow.Up;
        var upright = text.Flow switch
        {
            ShapeTextFlow.EastAsian => Typesetting.UprightGlyphs.EastAsian,
            ShapeTextFlow.Stacked => Typesetting.UprightGlyphs.All,
            _ => Typesetting.UprightGlyphs.None,
        };
        var turn = matrix.PreConcat(Typesetting.VerticalText.Place(upward, inner));
        foreach (var item in Typesetting.VerticalText.Stand(target, upright, _fonts.Shaper).Items)
        {
            switch (item)
            {
                case GlyphItem glyphs:
                    page.DrawGlyphs(glyphs.Run with { Transform = glyphs.Run.Transform is { } own ? turn.PreConcat(own) : turn, Clip = clip });
                    break;
                case DrawingItem drawing:
                    page.Draw(canvas =>
                    {
                        canvas.ClipRect(clip);
                        canvas.Concat(in turn);
                        drawing.Drawing(canvas);
                    });
                    break;
            }
        }
    }

    /// <summary>
    /// The text rectangle of a shape <paramref name="width"/> by <paramref name="height"/> points: its preset's
    /// (presetShapeDefinitions' a:rect guides: an ellipse's inscribed box, a callout's body) or its own outline's; null
    /// when it has none (the whole box).
    /// </summary>
    private static SKRect? TextArea(SheetShape shape, double width, double height)
    {
        GeometryResult geometry;
        if (shape.Geometry is { } outline)
        {
            geometry = outline(width, height);
        }
        else if (PresetShapes.Find(shape.Preset) is { } definition)
        {
            const double EmuPerPoint = 12700;
            geometry = ShapeGeometry.Evaluate(definition, width * EmuPerPoint, height * EmuPerPoint, shape.Adjust, 1 / EmuPerPoint);
        }
        else
        {
            return null;
        }
        foreach (var path in geometry.Paths)
            path.Path.Dispose();
        return geometry.TextRect;
    }

    /// <summary>One picture or shape in its anchor's box, turned and mirrored about the box's centre.</summary>
    private static void Draw(SKCanvas canvas, SheetDrawing drawing, SKImage? image, SKRect anchor, float scale, SlideImages fills)
    {
        var (w, h) = (anchor.Width, anchor.Height);
        if (drawing.Part is null && AnchoredTurned(drawing, w, h))
            (w, h) = (h, w);
        canvas.Save();
        canvas.Translate(anchor.MidX, anchor.MidY);
        if (drawing.Rotation != 0)
            canvas.RotateDegrees((float)drawing.Rotation);
        if (drawing.FlipH || drawing.FlipV)
            canvas.Scale(drawing.FlipH ? -1 : 1, drawing.FlipV ? -1 : 1);
        var box = new SKRect(-w / 2, -h / 2, w / 2, h / 2);
        switch (drawing)
        {
            case SheetPicture picture when image is not null:
                DrawPicture(canvas, picture, image, box);
                break;
            case SheetShape shape:
                DrawShape(canvas, shape, box, scale, fills);
                break;
        }
        canvas.Restore();
    }

    /// <summary>
    /// Whether the anchor is the box a quarter-turned drawing covers (Excel anchors a drawing turned by 45° to 135°, or
    /// 225° to 315°, that way), so the unturned box is as wide as the anchor is high. The unturned proportions, when
    /// the file gives them, decide: the anchor's own proportions match them one way round or the other.
    /// </summary>
    internal static bool AnchoredTurned(SheetDrawing drawing, float width, float height)
    {
        var rotation = drawing.Rotation;
        if (rotation is < 45 or (>= 135 and < 225) or >= 315)
            return false;
        if (drawing.Size is { } size && width > 0 && height > 0 && size.Width > 0 && size.Height > 0)
        {
            var anchor = Math.Log(width / height);
            var unturned = Math.Log(size.Width / size.Height);
            if (Math.Abs(unturned) > 0.01)
                return Math.Abs(anchor + unturned) < Math.Abs(anchor - unturned);
        }
        return true;
    }

    /// <summary>A picture in <paramref name="box"/>, without what its crop cuts off (empty where the crop adds space).</summary>
    private static void DrawPicture(SKCanvas canvas, SheetPicture picture, SKImage image, SKRect box)
    {
        var (left, top, right, bottom) = picture.Crop;
        var source = new SKRect((float)(left * image.Width), (float)(top * image.Height), (float)((1 - right) * image.Width), (float)((1 - bottom) * image.Height));
        if (source.Width <= 0 || source.Height <= 0)
            return;
        var shown = SKRect.Intersect(source, new SKRect(0, 0, image.Width, image.Height));
        if (shown.IsEmpty)
            return;
        var (sx, sy) = (box.Width / source.Width, box.Height / source.Height);
        var target = new SKRect(box.Left + (shown.Left - source.Left) * sx, box.Top + (shown.Top - source.Top) * sy,
            box.Left + (shown.Right - source.Left) * sx, box.Top + (shown.Bottom - source.Top) * sy);
        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawImage(image, shown, target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
    }

    /// <summary>
    /// The picture that fills <paramref name="shape"/>, cut to its outline, as a PNG for a box of the given size in
    /// points (transparent outside the outline), for documents that place pictures but not shapes; null when there is
    /// nothing to draw.
    /// </summary>
    /// <param name="maxPixels">Pixels of the PNG at most; a larger box gets fewer per point (3 otherwise).</param>
    public static byte[]? FillPicture(SheetShape shape, double width, double height, double maxPixels)
    {
        if (shape.Picture is null || !(width > 0 && height > 0))
            return null;
        var scale = Math.Min(3, Math.Sqrt(maxPixels / (width * height)));
        var (w, h) = ((int)Math.Clamp(Math.Round(width * scale), 1, 20_000), (int)Math.Clamp(Math.Round(height * scale), 1, 20_000));
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surface is null)
            return null;
        using var fills = new SlideImages();
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale((float)(w / width), (float)(h / height));
        DrawShape(surface.Canvas, shape with { Line = null, Rotation = 0, FlipH = false, FlipV = false }, new SKRect(0, 0, (float)width, (float)height), 1, fills);
        using var image = surface.Snapshot();
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png?.ToArray();
    }

    /// <summary>
    /// A shape's picture fill, cut to <paramref name="path"/>, on a canvas already turned and mirrored with the shape
    /// about the middle of its box (0, 0, <paramref name="width"/>, <paramref name="height"/>).
    /// </summary>
    private static void FillWithPicture(SKCanvas canvas, SheetShape shape, PictureFill picture, SKPath path, float width, float height, float scale, SlideImages fills)
    {
        canvas.Save();
        canvas.ClipPath(path, antialias: true);
        var box = new SKRect(0, 0, width, height);
        if (shape.PictureUpright && (shape.Rotation != 0 || shape.FlipH || shape.FlipV))
        {
            // Back upright, over the box the turned shape covers.
            var (sin, cos) = Math.SinCos(shape.Rotation * Math.PI / 180);
            var (w, h) = ((float)(Math.Abs(width * cos) + Math.Abs(height * sin)), (float)(Math.Abs(width * sin) + Math.Abs(height * cos)));
            canvas.Translate(width / 2, height / 2);
            if (shape.FlipH || shape.FlipV)
                canvas.Scale(shape.FlipH ? -1 : 1, shape.FlipV ? -1 : 1);
            canvas.RotateDegrees((float)-shape.Rotation);
            box = new SKRect(-w / 2, -h / 2, w / 2, h / 2);
        }
        // Tiles and their offsets are in points: scaled with the page.
        canvas.Scale(scale);
        SlidePaint.Picture(canvas, picture, new SKRect(box.Left / scale, box.Top / scale, box.Right / scale, box.Bottom / scale), fills);
        canvas.Restore();
    }

    /// <summary>A preset or freeform shape in <paramref name="box"/> (page points), filled and outlined.</summary>
    private static void DrawShape(SKCanvas canvas, SheetShape shape, SKRect box, float scale, SlideImages fills)
    {
        if (shape.Fill is null && shape.Line is null && shape.Picture is null)
            return;
        GeometryResult geometry;
        if (shape.Geometry is { } outline)
        {
            // The outline at the shape's size in points, then scaled with the page.
            geometry = outline(box.Width / scale, box.Height / scale);
            foreach (var path in geometry.Paths)
                path.Path.Transform(SKMatrix.CreateScale(scale, scale));
        }
        else if (PresetShapes.Find(shape.Preset) is { } definition)
        {
            // The definitions' formulas work in EMU.
            const double EmuPerPoint = 12700;
            geometry = ShapeGeometry.Evaluate(definition, box.Width / scale * EmuPerPoint, box.Height / scale * EmuPerPoint, shape.Adjust,
                scale / EmuPerPoint);
        }
        else
        {
            return;
        }
        try
        {
            canvas.Translate(box.Left, box.Top);
            if (shape.Picture is { } picture)
            {
                foreach (var path in geometry.Paths.Where(p => p.Fill != PathFill.None))
                {
                    FillWithPicture(canvas, shape, picture, path.Path, box.Width, box.Height, scale, fills);
                    SlideRenderer.Veil(canvas, path);
                }
            }
            else if (shape.Gradient is { } gradient)
            {
                foreach (var path in geometry.Paths.Where(p => p.Fill != PathFill.None))
                    SlidePaint.Fill(canvas, path.Path, gradient, new SKRect(0, 0, box.Width, box.Height), fills);
            }
            else if (shape.Fill is { } color)
            {
                using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
                foreach (var path in geometry.Paths.Where(p => p.Fill != PathFill.None))
                {
                    fill.Color = path.Fill switch
                    {
                        PathFill.Lighten => Mix(color, SKColors.White, 0.4f),
                        PathFill.LightenLess => Mix(color, SKColors.White, 0.2f),
                        PathFill.Darken => Mix(color, SKColors.Black, 0.4f),
                        PathFill.DarkenLess => Mix(color, SKColors.Black, 0.2f),
                        _ => color,
                    };
                    canvas.DrawPath(path.Path, fill);
                }
            }
            if (shape.Line is { } line)
            {
                var width = Math.Max((float)shape.LineWidth * scale, 0.1f);
                using var dash = shape.Dash is { Length: >= 2 } pattern
                    ? SKPathEffect.CreateDash([.. (pattern.Length % 2 == 0 ? pattern : [.. pattern, .. pattern]).Select(d => Math.Max(0.01f, d * width))], 0)
                    : null;
                using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = line, StrokeWidth = width, PathEffect = dash };
                foreach (var path in geometry.Paths.Where(p => p.Stroke))
                    canvas.DrawPath(path.Path, stroke);
            }
        }
        finally
        {
            foreach (var path in geometry.Paths)
                path.Path.Dispose();
        }
    }

    private static SKColor Mix(SKColor color, SKColor with, float amount) =>
        new((byte)(color.Red + (with.Red - color.Red) * amount), (byte)(color.Green + (with.Green - color.Green) * amount),
            (byte)(color.Blue + (with.Blue - color.Blue) * amount), color.Alpha);

    // ───────────────────────── Headings ─────────────────────────

    private void DrawHeadings(PageContent page, List<Placed> columns, List<Placed> rows, float gridLeft, float gridTop, float width, float height)
    {
        var s = _scale;
        var style = new CellStyle { Align = CellAlign.Center, VerticalAlign = CellVerticalAlign.Center };
        var boxes = new List<SKRect>();
        foreach (var column in columns)
        {
            var rect = new SKRect(column.Start, gridTop - height, column.End, gridTop);
            boxes.Add(rect);
            if (column.Size >= MinHeadingLabel)
                Label(page, ColumnName(column.Index), rect, style, s);
        }
        var x0 = Sheet.RightToLeft ? gridLeft + columns.Sum(c => c.Size) : gridLeft - width;
        foreach (var row in rows)
        {
            var rect = new SKRect(x0, row.Start, x0 + width, row.End);
            boxes.Add(rect);
            if (row.Size >= MinHeadingLabel)
                Label(page, (row.Index + 1).ToString(CultureInfo.InvariantCulture), rect, style, s);
        }
        boxes.Add(new SKRect(x0, gridTop - height, x0 + width, gridTop));
        page.Draw(canvas =>
        {
            using var paint = new SKPaint { Color = SKColors.Black, StrokeWidth = 0.4f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            foreach (var box in boxes)
                canvas.DrawRect(box, paint);
        });
    }

    private void Label(PageContent page, string label, SKRect rect, CellStyle style, float s)
    {
        var text = CellText.Build(_fonts, _book, new SheetCell(label, style), style, SKColors.Black, false);
        if (text.IsEmpty)
            return;
        var (ascent, _, lineHeight) = text.LineMetrics(0, label.Length);
        var width = text.Width(0, label.Length) * s;
        var y = (rect.Top + rect.Bottom - lineHeight * s) / 2;
        text.Draw(page, 0, label.Length, (rect.Left + rect.Right - width) / 2, y + (0.75f + ascent) * s, s, null, 0, rect);
    }

    /// <summary>0 → "A", 26 → "AA".</summary>
    internal static string ColumnName(int column)
    {
        var name = "";
        for (var c = column + 1; c > 0; c = (c - 1) / 26)
            name = (char)('A' + (c - 1) % 26) + name;
        return name;
    }

    // ───────────────────────── Notes at the end ─────────────────────────

    /// <summary>A page of the list of notes printed after the sheet: its lines at their places, with the header and footer.</summary>
    public PageContent DrawCommentPage(IReadOnlyList<SheetCommentList.Line> lines, PageFields fields)
    {
        var (width, height) = Sheet.PageSetup.PageSize;
        var content = new PageContent((float)width, (float)height);
        DrawHeaderFooter(content, fields, (float)width, (float)height, header: true);
        var area = new SKRect(0, 0, (float)width, (float)height);
        foreach (var line in lines)
            line.Text.Draw(content, line.Start, line.End, line.X, line.Baseline, 1, null, 0, area);
        DrawHeaderFooter(content, fields, (float)width, (float)height, header: false);
        return content;
    }

    // ───────────────────────── Header and footer ─────────────────────────

    private void DrawHeaderFooter(PageContent page, PageFields fields, float width, float height, bool header)
    {
        var hf = Sheet.PageSetup.HeaderFooter;
        if (hf.IsEmpty)
            return;
        var setup = Sheet.PageSetup;
        var first = hf.DifferentFirst && fields.Number == FirstPageNumber;
        var even = !first && hf.DifferentOddEven && fields.Number % 2 == 0;
        var (headerCode, footerCode, suffix) = first ? (hf.FirstHeader, hf.FirstFooter, "FIRST") : even ? (hf.EvenHeader, hf.EvenFooter, "EVEN") : (hf.OddHeader, hf.OddFooter, "");
        var scale = hf.ScaleWithDocument ? _scale : 1f;
        var left = hf.AlignWithMargins ? (float)setup.LeftMargin : 0.3f * 72;
        var right = width - (hf.AlignWithMargins ? (float)setup.RightMargin : 0.3f * 72);
        var sections = HeaderFooterText.Parse(header ? headerCode : footerCode);
        if (sections.IsEmpty)
            return;
        var key = header ? "H" : "F";
        DrawSection(page, sections.Left, fields, "L" + key + suffix, CellAlign.Left, left, right, header, width, height, scale);
        DrawSection(page, sections.Center, fields, "C" + key + suffix, CellAlign.Center, left, right, header, width, height, scale);
        DrawSection(page, sections.Right, fields, "R" + key + suffix, CellAlign.Right, left, right, header, width, height, scale);
    }

    /// <summary>The number of the sheet's first page (a page with it gets the first-page header).</summary>
    public int FirstPageNumber { get; set; } = 1;

    private void DrawSection(PageContent page, IReadOnlyList<HeaderPiece> pieces, PageFields fields, string pictureKey, CellAlign align,
        float left, float right, bool header, float pageWidth, float pageHeight, float scale)
    {
        if (pieces.Count == 0)
            return;
        // Lines of styled text (a picture field is a line of its own).
        var lines = new List<List<(string Text, TextStyle Style)>> { new() };
        var pictures = new Dictionary<int, (SKImage Image, double Width, double Height)>();
        foreach (var piece in pieces)
        {
            var style = new TextStyle(piece.Font ?? _book.DefaultFontName, piece.Size ?? _book.DefaultFontSize, piece.Bold, piece.Italic,
                piece.Underline, piece.DoubleUnderline, piece.Strike, piece.Script)
            {
                Color = SheetColors.Parse(piece.Color, SKColors.Black),
            };
            if (piece.Field == HeaderField.Picture)
            {
                if (fields.Pictures.TryGetValue(pictureKey, out var picture) || pictureKey.Length > 2 && fields.Pictures.TryGetValue(pictureKey[..2], out picture))
                {
                    pictures[lines.Count - 1] = picture;
                    lines.Add([]);
                }
                continue;
            }
            var value = piece.Field switch
            {
                HeaderField.Page => (fields.Number + piece.Offset).ToString(CultureInfo.CurrentCulture),
                HeaderField.Pages => fields.Total.ToString(CultureInfo.CurrentCulture),
                HeaderField.Date => fields.Now.ToString("d", CultureInfo.CurrentCulture),
                HeaderField.Time => fields.Now.ToString("t", CultureInfo.CurrentCulture),
                HeaderField.FileName => fields.FileName,
                HeaderField.Path => fields.Folder,
                HeaderField.SheetName => fields.SheetName,
                _ => piece.Text,
            };
            var parts = value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                    lines.Add([]);
                if (parts[i].Length > 0)
                    lines[^1].Add((parts[i], style));
            }
        }

        // Measure every line; the header grows down from its margin, the footer up from its margin.
        var laid = new List<(StyledText? Text, float Height, float Ascent, (SKImage Image, double Width, double Height)? Picture)>();
        for (var i = 0; i < lines.Count; i++)
        {
            StyledText? text = null;
            float lineHeight = 0, ascent = 0;
            if (lines[i].Count > 0)
            {
                var content = string.Concat(lines[i].Select(p => p.Text));
                var spans = new List<(int, int, TextStyle)>();
                var at = 0;
                foreach (var (part, style) in lines[i])
                {
                    spans.Add((at, part.Length, style));
                    at += part.Length;
                }
                text = new StyledText(_fonts, content, spans);
                var metrics = text.LineMetrics(0, content.Length);
                (lineHeight, ascent) = (metrics.LineHeight * scale, metrics.Ascent * scale);
            }
            else if (!pictures.ContainsKey(i) && i < lines.Count - 1)
            {
                var metrics = _fonts.Pixels(_book.DefaultFontName, _book.DefaultFontSize);
                lineHeight = metrics.LineHeight * 0.75f * scale;
            }
            laid.Add((text, lineHeight, ascent, null));
            if (pictures.TryGetValue(i, out var picture))
                laid.Add((null, (float)picture.Height, 0, picture));
        }
        var total = laid.Sum(l => l.Height);
        var y = header ? (float)Sheet.PageSetup.HeaderMargin : pageHeight - (float)Sheet.PageSetup.FooterMargin - total;
        var area = new SKRect(0, 0, pageWidth, pageHeight);
        foreach (var (text, lineHeight, ascent, picture) in laid)
        {
            if (picture is { } p)
            {
                var w = (float)p.Width;
                var x = align switch { CellAlign.Right => right - w, CellAlign.Center => (pageWidth - w) / 2, _ => left };
                var rect = new SKRect(x, y, x + w, y + (float)p.Height);
                var image = p.Image;
                page.Draw(canvas => canvas.DrawImage(image, rect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)));
            }
            else if (text is not null)
            {
                var lineWidth = text.Width(0, text.Text.Length) * scale;
                var x = align switch { CellAlign.Right => right - lineWidth, CellAlign.Center => (pageWidth - lineWidth) / 2, _ => left };
                text.Draw(page, 0, text.Text.Length, x, y + 0.75f * scale + ascent, scale, null, 0, area);
            }
            y += lineHeight;
        }
    }
}
