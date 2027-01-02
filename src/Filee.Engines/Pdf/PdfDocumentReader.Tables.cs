// Ruled tables for PdfDocumentReader: tables drawn with lines become real tables (PDF → DOCX, HWPX, ...).
//
// The page's vector paths give the rules: stroked straight lines and rectangle edges, and thin filled rectangles
// (thick rules are often drawn that way). Rules on one line are joined, rules that touch each other form a grid,
// and the grid's lines are the column and row edges. A unit of the grid without a rule between it and its neighbour
// is merged with it (a spanned cell). Words go into the cell under their centre; a word that runs on past its cell's
// right rule stays in the cell where it starts (spreadsheets clip long text, and some PDFs measure emoji as two
// glyphs, #1311). Each cell's text is read like the
// page (lines, paragraphs, alignment within the cell), and cell borders, shading and row heights come from the PDF.
// Pictures lying in a cell go into it too (#1082), between its paragraphs from top to bottom as in the PDF, shrunk to
// the cell's width when they are wider.
//
// Conservative on purpose: a grid needs 2 rows and 2 columns, merged cells must be rectangles, text must sit in the
// cells (a rule through a word means a chart or a strike-through, not a table) and at least two cells hold text.
// Anything else stays text in reading order as before. Tables without vertical rules (aligned by white space and
// optional horizontal rules) are detected conservatively by PdfDocumentReader.BorderlessTables; a table running over
// several pages becomes one table per page.

using Filee.Engines.Hwp.Hwpx;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Operations;

namespace Filee.Engines.Pdf;

internal sealed partial class PdfDocumentReader
{
    /// <summary>Thickest line (points) still taken for a rule; thicker filled rectangles are shading.</summary>
    private const double MaxRuleThickness = 4;

    /// <summary>Shortest rule (points): shorter strokes are glyph parts, ticks and bullets.</summary>
    private const double MinRuleLength = 4;

    /// <summary>Rules this close (points) across their direction lie on one line.</summary>
    private const double SameLine = 1.5;

    /// <summary>Gap (points) along a line that still joins two rules, and the reach of a rule to one it touches.</summary>
    private const double RuleGap = 2.5;

    /// <summary>Grid lines this close (points) are one edge (double rules, a frame drawn twice).</summary>
    private const double EdgeTolerance = 3;

    /// <summary>Pages with more line segments than this are drawings (maps, charts), not forms.</summary>
    private const int MaxSegments = 5000;

    /// <summary>A straight rule: horizontal (Position is y, Start..End is x) or vertical (Position is x, Start..End is y).
    /// An <see cref="Extended"/> rule was closed or prolonged by <see cref="Enrich"/> or by the L-repair of
    /// <see cref="Table"/>: it shapes the grid but draws no border, for the PDF drew none there.</summary>
    internal sealed record Rule(bool Horizontal, double Position, double Start, double End, double Thickness, string Color, bool Dashed, bool Extended = false)
    {
        public double Length => End - Start;
    }

    /// <summary>A cell of a ruled table: its place in the grid, its box (points) and the words and pictures in it.</summary>
    private sealed class RuledCell(int row, int column, int rowSpan, int columnSpan, PdfRectangle bounds)
    {
        public int Row { get; } = row;
        public int Column { get; } = column;
        public int RowSpan { get; } = rowSpan;
        public int ColumnSpan { get; } = columnSpan;
        public PdfRectangle Bounds { get; set; } = bounds;
        public List<TextWord> Words { get; } = [];

        /// <summary>Picture items (<see cref="Item.IsPicture"/>) that lie in the cell (<see cref="PlacePictures"/>).</summary>
        public List<Item> Pictures { get; } = [];

        public HBorders Borders { get; set; } = HBorders.Empty;
        public string? Fill { get; set; }
    }

    /// <summary>A table found from the rules of a page.</summary>
    private sealed class RuledTable(PdfRectangle bounds, double[] columns, double[] rows, List<RuledCell> cells)
    {
        public PdfRectangle Bounds { get; } = bounds;

        /// <summary>Column edges left to right (one more than columns).</summary>
        public double[] Columns { get; } = columns;

        /// <summary>Row edges top to bottom (one more than rows).</summary>
        public double[] Rows { get; } = rows;

        public List<RuledCell> Cells { get; } = cells;

        /// <summary>Distance from a cell's left edge to its text in left-aligned cells (the PDF's cell padding).</summary>
        public double Padding { get; set; }

        /// <summary>Borderless rows have no drawn boundaries, so Word should size their height to the text.</summary>
        public bool AutoRowHeight { get; init; }

        public string Text => string.Join(' ', Cells.SelectMany(c => c.Words).Select(w => w.Text));
    }

    // ───────────────────────── Rules ─────────────────────────

    /// <summary>
    /// The rules of a page (stroked lines and edges, thin filled rectangles) and the larger filled rectangles that
    /// may be cell shading, placed like the words. Invisible (white, clipping) paths are left out.
    /// </summary>
    private static (List<Rule> Rules, List<(PdfRectangle Bounds, string Color)> Shades) PageRules(IEnumerable<PdfPath> paths)
    {
        var rules = new List<Rule>();
        var shades = new List<(PdfRectangle, string)>();
        var segments = 0;
        foreach (var path in paths)
        {
            if (path.IsClipping || (!path.IsFilled && !path.IsStroked))
                continue;
            var stroke = path.IsStroked ? Color(path.StrokeColor) ?? "#000000" : null;
            var fill = path.IsFilled ? Color(path.FillColor) ?? "#000000" : null;
            var dashed = path.LineDashPattern is { Array.Count: > 0 };
            foreach (var subpath in path)
            {
                var lines = new List<(PdfPoint From, PdfPoint To)>();
                var curved = false;
                PdfPoint? start = null, current = null;
                foreach (var command in subpath.Commands)
                {
                    switch (command)
                    {
                        case PdfSubpath.Move move:
                            start = current = move.Location;
                            break;
                        case PdfSubpath.Line line:
                            lines.Add((line.From, line.To));
                            start ??= line.From;
                            current = line.To;
                            break;
                        case PdfSubpath.BezierCurve curve:
                            curved = true;
                            current = curve.EndPoint;
                            break;
                        case PdfSubpath.Close when start is { } first && current is { } last:
                            lines.Add((last, first));
                            current = first;
                            break;
                    }
                }
                segments += lines.Count;
                if (segments > MaxSegments)
                    return ([], []);

                if (stroke is not null && !IsWhite(stroke))
                {
                    var thickness = Math.Max(0.25, path.LineWidth);
                    foreach (var (from, to) in lines)
                    {
                        if (Math.Abs(from.Y - to.Y) <= 0.5 && Math.Abs(from.X - to.X) >= MinRuleLength)
                            rules.Add(new Rule(true, (from.Y + to.Y) / 2, Math.Min(from.X, to.X), Math.Max(from.X, to.X), thickness, stroke, dashed));
                        else if (Math.Abs(from.X - to.X) <= 0.5 && Math.Abs(from.Y - to.Y) >= MinRuleLength)
                            rules.Add(new Rule(false, (from.X + to.X) / 2, Math.Min(from.Y, to.Y), Math.Max(from.Y, to.Y), thickness, stroke, dashed));
                    }
                }

                // A filled shape of straight, upright edges: a thin one is a rule, a larger one may shade a cell.
                if (fill is null || curved || lines.Count < 3 || IsWhite(fill)
                    || !lines.All(l => Math.Abs(l.From.X - l.To.X) <= 0.5 || Math.Abs(l.From.Y - l.To.Y) <= 0.5))
                    continue;
                var left = lines.Min(l => Math.Min(l.From.X, l.To.X));
                var right = lines.Max(l => Math.Max(l.From.X, l.To.X));
                var bottom = lines.Min(l => Math.Min(l.From.Y, l.To.Y));
                var top = lines.Max(l => Math.Max(l.From.Y, l.To.Y));
                var (width, height) = (right - left, top - bottom);
                if (height <= MaxRuleThickness && width >= MinRuleLength && width > 2 * height)
                    rules.Add(new Rule(true, (top + bottom) / 2, left, right, Math.Max(0.25, height), fill, false));
                else if (width <= MaxRuleThickness && height >= MinRuleLength && height > 2 * width)
                    rules.Add(new Rule(false, (left + right) / 2, bottom, top, Math.Max(0.25, width), fill, false));
                else if (width > MaxRuleThickness && height > MaxRuleThickness)
                    shades.Add((new PdfRectangle(left, bottom, right, top), fill));
            }
        }
        return (JoinRules(rules), shades);
    }

    /// <summary>
    /// What light text of a page can lie on: its pictures and its filled shapes of any form that aren't light
    /// themselves. The whole page when it paints a gradient, which has no bounds of its own.
    /// </summary>
    private static List<PdfRectangle> Backgrounds(Page page)
    {
        if (page.Operations.OfType<PaintShading>().Any())
            return [new PdfRectangle(double.MinValue, double.MinValue, double.MaxValue, double.MaxValue)];
        var backgrounds = page.GetImages().Select(i => i.BoundingBox).ToList();
        foreach (var path in page.Paths)
        {
            if (path.IsClipping || !path.IsFilled || (Color(path.FillColor) is { } fill && Luminance(fill) >= LightText))
                continue;
            foreach (var subpath in path)
            {
                if (subpath.GetBoundingRectangle() is { } box && box.Height > MaxRuleThickness && box.Width > MaxRuleThickness)
                    backgrounds.Add(box);
            }
        }
        return backgrounds;
    }

    private static bool IsWhite(string color) =>
        Convert.ToInt32(color[1..3], 16) >= 242 && Convert.ToInt32(color[3..5], 16) >= 242 && Convert.ToInt32(color[5..7], 16) >= 242;

    /// <summary>Rules on one line that overlap or nearly touch become one rule (cells drawn one by one share edges).</summary>
    private static List<Rule> JoinRules(List<Rule> rules)
    {
        var result = new List<Rule>();
        foreach (var direction in rules.GroupBy(r => r.Horizontal))
        {
            var sorted = direction.OrderBy(r => r.Position).ToList();
            for (var i = 0; i < sorted.Count;)
            {
                var j = i + 1;
                while (j < sorted.Count && sorted[j].Position - sorted[j - 1].Position <= SameLine)
                    j++;
                Rule? current = null;
                foreach (var rule in sorted[i..j].OrderBy(r => r.Start))
                {
                    if (current is not null && rule.Start <= current.End + RuleGap)
                    {
                        current = current with
                        {
                            End = Math.Max(current.End, rule.End),
                            Thickness = Math.Max(current.Thickness, rule.Thickness),
                            // The longer piece decides where the line is and how it looks.
                            Position = rule.Length > current.Length ? rule.Position : current.Position,
                            Color = rule.Length > current.Length ? rule.Color : current.Color,
                            Dashed = current.Dashed && rule.Dashed,
                        };
                    }
                    else
                    {
                        if (current is not null)
                            result.Add(current);
                        current = rule;
                    }
                }
                result.Add(current!);
                i = j;
            }
        }
        return result;
    }

    // ───────────────────────── Grids ─────────────────────────

    /// <summary>
    /// Ruled tables of a page, from the <paramref name="rules"/> and <paramref name="shades"/> of
    /// <see cref="PageRules"/>; the words in them are taken out of <paramref name="words"/>. Grids are tried largest
    /// first, and a grid inside a table already found (a table in a cell) stays part of that cell.
    /// </summary>
    private static List<RuledTable> RuledTables(List<Rule> rules, List<(PdfRectangle Bounds, string Color)> shades, List<TextWord> words)
    {
        var tables = new List<RuledTable>();
        foreach (var group in Grids(rules).OrderByDescending(g => Area(Extent(g))))
        {
            var extent = Extent(group);
            if (tables.Any(t => Overlaps(t.Bounds, extent)))
                continue;
            var table = Table(group, words, shades);
            if (table is null && Enrich(group, rules, tables, words) is { } enriched)
            {
                extent = Extent(enriched);
                if (!tables.Any(t => Overlaps(t.Bounds, extent)))
                    table = Table(enriched, words, shades);
            }
            if (table is null)
                continue;
            tables.Add(table);
            var taken = table.Cells.SelectMany(c => c.Words).ToHashSet();
            words.RemoveAll(taken.Contains);
        }
        return tables;
    }

    /// <summary>
    /// The column rules of a form often span only its boxed header band and hang in the air above an open body (the
    /// goods area of a bill of lading). When every rule of a grid that ends in the air ends at the same height
    /// and a rule below spans them all, the grid is closed with that rule: an invisible edge at the hanging height
    /// keeps the boxed band a row of its own, and a hanging rule that reaches the closed bottom without running
    /// through a word of the body is extended to it, so the body becomes the cell (or cells) under its header. Rules
    /// whose extension would run through words stay as they are (the body reads across them); they still bound their
    /// header cells. Null when no rule of the grid hangs, the hanging ends disagree, no rule below closes them, or
    /// the closed region would overlap a table already found.
    /// </summary>
    private static List<Rule>? Enrich(List<Rule> group, List<Rule> rules, List<RuledTable> tables, List<TextWord> words)
    {
        var horizontal = group.Where(r => r.Horizontal).ToList();
        var vertical = group.Where(r => !r.Horizontal).ToList();
        bool Meets(Rule h, double position, double x) =>
            Math.Abs(h.Position - position) <= RuleGap && x >= h.Start - RuleGap && x <= h.End + RuleGap;
        var hanging = vertical.Where(v => horizontal.Any(h => Meets(h, v.End, v.Position))
                                       && !horizontal.Any(h => Meets(h, v.Start, v.Position))).ToList();
        if (hanging.Count < 2 || hanging.Any(v => Math.Abs(v.Start - hanging[0].Start) > EdgeTolerance))
            return null;
        var end = hanging[0].Start;
        var bottom = rules.Where(r => r.Horizontal && r.Position < end - RuleGap
                                  && hanging.All(v => v.Position >= r.Start - RuleGap && v.Position <= r.End + RuleGap))
            .OrderByDescending(r => r.Position).FirstOrDefault();
        if (bottom is null || tables.Any(t => Overlaps(t.Bounds, Extent([.. group, bottom]))))
            return null;
        var box = Extent([.. group, bottom]);
        // The original rule stays in the grid, so the borders it drew (across the boxed band) are still written; the
        // extended copy only reaches the closed bottom and draws nothing.
        var result = new List<Rule>(group) { bottom, new Rule(true, end, box.Left, box.Right, 0.25, "#000000", false, true) };
        foreach (var v in hanging)
        {
            var crossed = words.Any(w => v.Position > w.Left + 1 && v.Position < w.Right - 1 && w.Top > bottom.Position && w.Bottom < end);
            if (!crossed)
                result.Add(v with { Start = bottom.Position, Extended = true });
        }
        return result;
    }

    /// <summary>Groups of rules that touch each other (a horizontal and a vertical rule crossing or meeting).</summary>
    private static IEnumerable<List<Rule>> Grids(List<Rule> rules)
    {
        var parent = Enumerable.Range(0, rules.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        for (var a = 0; a < rules.Count; a++)
        {
            if (!rules[a].Horizontal)
                continue;
            for (var b = 0; b < rules.Count; b++)
            {
                if (!rules[b].Horizontal && Touch(rules[a], rules[b]))
                    parent[Find(a)] = Find(b);
            }
        }
        return Enumerable.Range(0, rules.Count).GroupBy(Find).Select(g => g.Select(i => rules[i]).ToList())
            .Where(g => g.Any(r => r.Horizontal) && g.Any(r => !r.Horizontal) && g.Count >= 4);
    }

    private static bool Touch(Rule horizontal, Rule vertical)
    {
        var reach = RuleGap + Math.Max(horizontal.Thickness, vertical.Thickness) / 2;
        return vertical.Position >= horizontal.Start - reach && vertical.Position <= horizontal.End + reach
               && horizontal.Position >= vertical.Start - reach && horizontal.Position <= vertical.End + reach;
    }

    /// <summary>
    /// The box of a grid: its outer vertical and horizontal rules, or further out where most rules of the other
    /// direction reach (a table without side or bottom rules).
    /// </summary>
    private static PdfRectangle Extent(List<Rule> group)
    {
        var horizontal = group.Where(r => r.Horizontal).ToList();
        var vertical = group.Where(r => !r.Horizontal).ToList();
        var left = vertical.Min(r => r.Position);
        var right = vertical.Max(r => r.Position);
        var bottom = horizontal.Min(r => r.Position);
        var top = horizontal.Max(r => r.Position);
        left = Math.Min(left, Median(horizontal.Select(r => r.Start)));
        right = Math.Max(right, Median(horizontal.Select(r => r.End)));
        bottom = Math.Min(bottom, Median(vertical.Select(r => r.Start)));
        top = Math.Max(top, Median(vertical.Select(r => r.End)));
        return new PdfRectangle(left, bottom, right, top);
    }

    private static double Area(PdfRectangle box) => box.Width * box.Height;

    private static bool Overlaps(PdfRectangle a, PdfRectangle b) =>
        Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > EdgeTolerance && Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom) > EdgeTolerance;

    /// <summary>Positions closer than <see cref="EdgeTolerance"/> merged into one (their mean), sorted.</summary>
    private static List<double> Edges(IEnumerable<double> positions)
    {
        var result = new List<List<double>>();
        foreach (var position in positions.Order())
        {
            if (result.Count > 0 && position - result[^1][^1] <= EdgeTolerance)
                result[^1].Add(position);
            else
                result.Add([position]);
        }
        return result.Select(g => g.Average()).ToList();
    }

    /// <summary>
    /// The rule covering most of the segment from <paramref name="from"/> to <paramref name="to"/> on the line at
    /// <paramref name="position"/>, or null when rules cover less than half of it.
    /// </summary>
    private static Rule? Covering(List<Rule> rules, double position, double from, double to)
    {
        var length = to - from;
        if (length <= 0)
            return null;
        var covered = 0.0;
        Rule? best = null;
        var bestOverlap = 0.0;
        foreach (var rule in rules)
        {
            if (Math.Abs(rule.Position - position) > EdgeTolerance + rule.Thickness / 2)
                continue;
            var overlap = Math.Min(to, rule.End) - Math.Max(from, rule.Start);
            if (overlap <= 0)
                continue;
            covered += overlap;
            if (overlap > bestOverlap)
                (best, bestOverlap) = (rule, overlap);
        }
        return covered >= 0.5 * length ? best : null;
    }

    /// <summary>The table a grid of rules draws, with the words in its cells; null when it does not look like one.</summary>
    private static RuledTable? Table(List<Rule> group, List<TextWord> words, List<(PdfRectangle Bounds, string Color)> shades)
    {
        var extent = Extent(group);
        var horizontal = group.Where(r => r.Horizontal).ToList();
        var vertical = group.Where(r => !r.Horizontal).ToList();
        var xs = Edges(vertical.Select(r => r.Position).Where(x => x > extent.Left && x < extent.Right).Append(extent.Left).Append(extent.Right));
        var ys = Edges(horizontal.Select(r => r.Position).Where(y => y > extent.Bottom && y < extent.Top).Append(extent.Bottom).Append(extent.Top));
        ys.Reverse(); // top to bottom

        // Grid lines that separate no two units anywhere (a rule too short to bound a cell) are dropped.
        var horizontalRules = new List<Rule>(horizontal);
        bool VerticalEdge(int c, int r) => Covering(vertical, xs[c], ys[r + 1], ys[r]) is not null;
        bool HorizontalEdge(int r, int c) => Covering(horizontalRules, ys[r], xs[c], xs[c + 1]) is not null;
        while (true)
        {
            var column = Enumerable.Range(1, Math.Max(0, xs.Count - 2)).FirstOrDefault(c => !Enumerable.Range(0, ys.Count - 1).Any(r => VerticalEdge(c, r)));
            if (column > 0)
            {
                xs.RemoveAt(column);
                continue;
            }
            var row = Enumerable.Range(1, Math.Max(0, ys.Count - 2)).FirstOrDefault(r => !Enumerable.Range(0, xs.Count - 1).Any(c => HorizontalEdge(r, c)));
            if (row == 0)
                break;
            ys.RemoveAt(row);
        }
        var (rows, columns) = (ys.Count - 1, xs.Count - 1);
        if (rows < 2 || columns < 2 || rows * columns > 2500)
            return null;

        // Units of the grid joined where no rule separates them; each group must be a rectangle (a cell). A side
        // table open along part of an edge (the rules of its note column stop above an open area) would join
        // into an L: the join across the open edge is closed with an invisible rule, so the ruled part keeps its
        // cells and the open area becomes the cell (or cells) under it. An L that no join crosses stays rejected.
        var groups = new List<List<int>>();
        var owner = new int[rows, columns];
        for (var attempt = 0; ; attempt++)
        {
            var parent = Enumerable.Range(0, rows * columns).ToArray();
            int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < columns; c++)
                {
                    if (c + 1 < columns && !VerticalEdge(c + 1, r))
                        parent[Find(r * columns + c)] = Find(r * columns + c + 1);
                    if (r + 1 < rows && !HorizontalEdge(r + 1, c))
                        parent[Find(r * columns + c)] = Find((r + 1) * columns + c);
                }
            }
            groups = Enumerable.Range(0, rows * columns).GroupBy(Find).Select(g => g.ToList()).ToList();
            var bad = groups.FirstOrDefault(g => (g.Max(u => u / columns) - g.Min(u => u / columns) + 1)
                                               * (g.Max(u => u % columns) - g.Min(u => u % columns) + 1) != g.Count);
            if (bad is null)
                break;
            if (attempt >= 8)
                return null;
            var (left, right) = (bad.Min(u => u % columns), bad.Max(u => u % columns));
            var closed = false;
            for (var b = bad.Min(u => u / columns) + 1; b <= bad.Max(u => u / columns); b++)
                for (var c = left; c <= right && c < columns; c++)
                {
                    if (!bad.Contains((b - 1) * columns + c) || !bad.Contains(b * columns + c) || HorizontalEdge(b, c))
                        continue;
                    horizontalRules.Add(new Rule(true, ys[b], xs[c], xs[c + 1], 0.25, "#000000", false, true));
                    closed = true;
                }
            if (!closed)
                return null;
        }
        var cells = new List<RuledCell>();
        foreach (var unit in groups)
        {
            var (top, bottom) = (unit.Min(u => u / columns), unit.Max(u => u / columns));
            var (left, right) = (unit.Min(u => u % columns), unit.Max(u => u % columns));
            if ((bottom - top + 1) * (right - left + 1) != unit.Count())
                return null; // an L-shaped region: not a table cell
            var cell = new RuledCell(top, left, bottom - top + 1, right - left + 1, new PdfRectangle(xs[left], ys[bottom + 1], xs[right + 1], ys[top]));
            foreach (var u in unit)
                owner[u / columns, u % columns] = cells.Count;
            cells.Add(cell);
        }
        if (cells.Count < 4 && (cells.Select(c => c.Row).Distinct().Count() < 2 || cells.Select(c => c.Column).Distinct().Count() < 2))
            return null;

        // Words by their centre; a rule through the middle of a word means this is no table around text. A word that
        // runs on past its cell's right rule still belongs to the cell it starts in: spreadsheets clip long text at
        // the cell (the PDF only clips the rest), and some PDFs write an emoji as two glyphs so its measured width
        // runs over the following cells (#1311). Text measured wider than its column must not drop the table; text
        // crossing rules in several columns still looks like a chart or a grid around paragraphs and keeps the old
        // small allowance.
        var bounds = new PdfRectangle(xs[0], ys[^1], xs[^1], ys[0]);
        bool Inside(double x, double y) => x > bounds.Left && x < bounds.Right && y > bounds.Bottom && y < bounds.Top;
        var allowance = Math.Max(1, words.Count(w => Inside((w.Left + w.Right) / 2, (w.Top + w.Bottom) / 2)) / 20);
        var overflows = new int[columns]; // words crossing a vertical rule, by the column they start in
        foreach (var word in words)
        {
            var (x, y) = ((word.Left + word.Right) / 2, (word.Top + word.Bottom) / 2);
            if (!Inside(x, y))
                continue;
            var band = (word.Top - word.Bottom) * 0.3;
            if (horizontal.Any(h => h.Position > word.Bottom + band && h.Position < word.Top - band && h.Start < word.Right - 1 && h.End > word.Left + 1))
                return null;
            var through = vertical.Where(v => v.Position > word.Left + 1 && v.Position < word.Right - 1 && v.Start < y && v.End > y).ToList();
            if (through.Count > 0)
            {
                // Halfway to the first rule crossed: a word may start a hair left of its own cell's rule.
                x = (word.Left + through.Min(v => v.Position)) / 2;
                overflows[Math.Clamp(xs.FindLastIndex(e => e <= x), 0, columns - 1)]++;
            }
            var column = Math.Clamp(xs.FindLastIndex(e => e <= x), 0, columns - 1);
            var row = Math.Clamp(ys.FindLastIndex(e => e >= y), 0, rows - 1);
            cells[owner[row, column]].Words.Add(word);
        }
        if (overflows.Sum() - overflows.Max() > allowance)
            return null; // text runs over the rules of more than one column
        if (cells.Count(c => c.Words.Count > 0) < 2)
            return null;

        foreach (var cell in cells)
        {
            var box = cell.Bounds;
            cell.Borders = new HBorders(
                Border(Covering(vertical, box.Left, box.Bottom, box.Top)),
                Border(Covering(vertical, box.Right, box.Bottom, box.Top)),
                Border(Covering(horizontalRules, box.Top, box.Left, box.Right)),
                Border(Covering(horizontalRules, box.Bottom, box.Left, box.Right)));
            // Shading: a filled rectangle inside the table that covers most of the cell.
            cell.Fill = shades.LastOrDefault(s => s.Bounds.Left >= bounds.Left - EdgeTolerance && s.Bounds.Right <= bounds.Right + EdgeTolerance
                                                  && s.Bounds.Bottom >= bounds.Bottom - EdgeTolerance && s.Bounds.Top <= bounds.Top + EdgeTolerance
                                                  && Intersection(s.Bounds, box) >= 0.8 * Area(box)).Color;
        }

        var table = new RuledTable(bounds, [.. xs], [.. ys], cells);
        var paddings = cells.Where(c => c.Words.Count > 0).Select(c => c.Words.Min(w => w.Left) - c.Bounds.Left).ToList();
        table.Padding = Math.Clamp(paddings.Min(), 1, 8);
        return table;
    }

    /// <summary>
    /// Moves each picture that lies in a cell of <paramref name="tables"/> into that cell (#1082): its centre is in the
    /// cell and at least half of it is. Returns the pictures left for the page; a picture behind or across the whole
    /// table stays there.
    /// </summary>
    private static List<Item> PlacePictures(List<RuledTable> tables, IEnumerable<Item> pictures)
    {
        var rest = new List<Item>();
        foreach (var picture in pictures)
        {
            if (picture.Behind)
            {
                rest.Add(picture); // floats behind the page's text; never a cell's picture
                continue;
            }
            var box = picture.PictureBounds!.Value;
            var center = new PdfPoint((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
            var cell = tables.SelectMany(t => t.Cells)
                .FirstOrDefault(c => Inside(c.Bounds, center) && Intersection(c.Bounds, box) >= 0.5 * Area(box));
            if (cell is null)
            {
                // A stamp over the table, or a picture beside it (a sketch alongside a spec sheet), would drop out of
                // the table to the reading order's place - below it. Anchor such pictures at their place on the page.
                var beside = tables.Any(t =>
                {
                    var b = t.Bounds;
                    var vertical = Math.Min(box.Top, b.Top) - Math.Max(box.Bottom, b.Bottom);
                    var gap = Math.Max(0, Math.Max(b.Left - box.Right, box.Left - b.Right));
                    return vertical >= 0.4 * Math.Min(box.Top - box.Bottom, b.Top - b.Bottom) &&
                           gap <= Math.Max(40, 0.25 * (box.Right - box.Left));
                });
                if (beside || tables.Any(t => Inside(t.Bounds, center)))
                    picture.OnTable = true;
                rest.Add(picture);
            }
            else
                cell.Pictures.Add(picture);
        }
        return rest;
    }

    private static HBorder Border(Rule? rule) => rule is null || rule.Extended
        ? HBorder.None
        : new HBorder(rule.Dashed ? HBorderStyle.Dash : HBorderStyle.Solid, Math.Max(0.1, rule.Thickness * 25.4 / 72), rule.Color);

    private static double Intersection(PdfRectangle a, PdfRectangle b) =>
        Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) * Math.Max(0, Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom));

    // ───────────────────────── Building ─────────────────────────

    /// <summary>
    /// The table of a ruled table item: column widths and row heights from the PDF, each cell's text read like a page
    /// (paragraphs, alignment within the cell, fonts), borders and shading per cell.
    /// </summary>
    private static HTable TableBlock(Item item, double lineRatio, bool packed = false)
    {
        var grid = item.Table!;
        var padding = grid.Padding;
        var table = new HTable
        {
            ColumnCount = grid.Columns.Length - 1,
            Borderless = grid.AutoRowHeight,
            ColumnWidths = [.. grid.Columns.Zip(grid.Columns.Skip(1), (a, b) => Hwp(b - a))],
            Borders = HBorders.Empty,
            CellMargin = new HInsets(Hwp(padding), Hwp(padding), Hwp(1), Hwp(1)),
        };
        var containerWidth = item.ContainerRight - item.ContainerLeft;
        var center = (grid.Bounds.Left + grid.Bounds.Right) / 2;
        if (Math.Abs(center - (item.ContainerLeft + item.ContainerRight) / 2) < Math.Max(6, containerWidth * 0.05) && grid.Bounds.Width < containerWidth * 0.9)
            table.Align = HAlign.Center;
        else if (grid.Bounds.Left - item.ContainerLeft > 2)
            table.Indent = Hwp(grid.Bounds.Left - item.ContainerLeft);

        for (var r = 0; r < grid.Rows.Length - 1; r++)
        {
            var height = Hwp(grid.Rows[r] - grid.Rows[r + 1]);
            // A tight PDF row (under 16 pt) grows in Word once a normal line of text and its padding are added; a
            // fixed at-least height would push a dense table onto another page, so let Word size those rows itself.
            table.Rows.Add(new HRow { Height = grid.AutoRowHeight || height < 1600 ? null : height });
        }
        var noHeadings = new Dictionary<double, int>();
        foreach (var cell in grid.Cells.OrderBy(c => c.Row).ThenBy(c => c.Column))
        {
            var hcell = new HCell
            {
                Column = cell.Column,
                RowSpan = cell.RowSpan,
                ColSpan = cell.ColumnSpan,
                Borders = cell.Borders,
                Fill = cell.Fill,
            };
            // Text and pictures from top to bottom as in the PDF; pictures side by side share a paragraph.
            var items = (cell.Words.Count > 0 ? TextItems(cell.Words) : []).Concat(cell.Pictures)
                .OrderByDescending(i => i.Top).ThenBy(i => i.Left).ToList();
            var (innerLeft, innerRight) = (cell.Bounds.Left + padding, cell.Bounds.Right - padding);
            Item? previous = null;
            for (var i = 0; i < items.Count; i++)
            {
                var part = items[i];
                (part.ContainerLeft, part.ContainerRight) = (innerLeft, innerRight);
                if (!part.IsPicture)
                {
                    hcell.Blocks.Add(TextParagraph(part, previous, noHeadings, lineRatio, packed));
                    previous = part;
                    continue;
                }
                var row = new List<Item> { part };
                while (i + 1 < items.Count && items[i + 1].IsPicture && SideBySide(part, items[i + 1]))
                {
                    var next = items[++i];
                    (next.ContainerLeft, next.ContainerRight) = (innerLeft, innerRight);
                    row.Add(next);
                }
                hcell.Blocks.Add(PictureParagraph(row, previous, innerRight - innerLeft));
                previous = row.MinBy(p => p.Bottom);
            }
            if (items.Count > 0)
                hcell.VerticalAlign = VerticalAlign(cell, items);
            table.Rows[cell.Row].Cells.Add(hcell);
        }
        return table;
    }

    /// <summary>Two pictures next to each other: they overlap over at least half the height of the smaller one.</summary>
    private static bool SideBySide(Item a, Item b) =>
        Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom) >= 0.5 * Math.Min(a.Top - a.Bottom, b.Top - b.Bottom);

    /// <summary>Text about as far from the top as from the bottom of a taller cell is centred; text at the bottom stays there.</summary>
    private static HVerticalAlign VerticalAlign(RuledCell cell, List<Item> items)
    {
        var above = cell.Bounds.Top - items.Max(i => i.Top);
        var below = items.Min(i => i.Bottom) - cell.Bounds.Bottom;
        if (above < 0 || below < 0)
            return HVerticalAlign.Top;
        if (Math.Abs(above - below) <= Math.Max(2, 0.25 * (above + below)) && above + below > 4)
            return HVerticalAlign.Center;
        return below < 0.4 * above && above > items[0].Size * 1.5 ? HVerticalAlign.Bottom : HVerticalAlign.Top;
    }
}
