// Borderless tables for PdfDocumentReader: tables aligned by white space, with no vertical rules (PDF → DOCX, ...).
//
// A borderless table has no lines to show where its cells are. We only take a group of lines when the columns are
// unmistakable: wide, repeated gaps between words form the same vertical column edges in most lines, each cell holds
// a short run of words, lines have a regular pitch, and left or right edges line up across the rows. Horizontal rules
// (headers, group totals, a double rule under the total) help mark rows and are kept as borders in the Word table.
//
// Conservative on purpose (see #138): PDF has no table structure without rules, and guessing wrong would turn ordinary
// paragraphs into tables. Anything doubtful stays text in reading order.

using Filee.Engines.Hwp.Hwpx;
using UglyToad.PdfPig.Core;

namespace Filee.Engines.Pdf;

internal sealed partial class PdfDocumentReader
{
    /// <summary>Smallest gap (points) between words that can separate two borderless columns.</summary>
    private const double MinColumnGap = 9;

    /// <summary>A gap must also be this many times the line's ordinary word gap to separate columns.</summary>
    private const double ColumnGapFactor = 2.0;

    /// <summary>Gap edges this close (points) from different lines belong to the same column edge.</summary>
    private const double SeparatorTolerance = 5;

    /// <summary>Most words in one cell of a borderless table; more looks like a column of prose.</summary>
    private const int MaxWordsPerCell = 5;

    /// <summary>Borderless tables found from the words left after ruled tables, with horizontal rules as row edges.</summary>


    private static List<RuledTable> BorderlessTables(List<Rule> rules, List<(PdfRectangle Bounds, string Color)> shades,
        List<TextWord> words)
    {

        var lines = new List<List<TextWord>>();
        foreach (var word in words.OrderByDescending(w => w.Baseline).ThenBy(w => w.Left))
        {
            var line = lines.FirstOrDefault(l => Math.Abs(l[0].Baseline - word.Baseline) <= Math.Max(1.5, 0.25 * l[0].Size));
            if (line is null)
                lines.Add([word]);
            else
                line.Add(word);
        }
        foreach (var line in lines)
            line.Sort((a, b) => a.Left.CompareTo(b.Left));

        var horizontal = rules.Where(r => r.Horizontal).ToList();
        var tables = new List<RuledTable>();
        // Longest windows first, so a table with more rows wins over a smaller window inside it.
        for (var length = Math.Min(40, lines.Count); length >= 3; length--)
        {
            for (var start = 0; start + length <= lines.Count; start++)
            {
                var window = lines.GetRange(start, length);
                if (tables.Any(t => window.SelectMany(w => w)
                        .Any(w => Inside(t.Bounds, (w.Left + w.Right) / 2, (w.Top + w.Bottom) / 2))))
                    continue;
                if (BorderlessTable(window, horizontal, shades) is not { } table ||
                    tables.Any(t => Overlaps(t.Bounds, table.Bounds)))
                    continue;
                tables.Add(table);

                var taken = table.Cells.SelectMany(c => c.Words).ToHashSet();
                words.RemoveAll(taken.Contains);
            }
        }
        return tables;
    }

    private static bool Inside(PdfRectangle box, double x, double y) =>
        x > box.Left && x < box.Right && y > box.Bottom && y < box.Top;

    /// <summary>The borderless table in <paramref name="lines"/>, or null when the columns or rows are not clear enough.</summary>
    private static RuledTable? BorderlessTable(List<List<TextWord>> lines, List<Rule> horizontal,
        List<(PdfRectangle Bounds, string Color)> shades)
    {
        var allWords = lines.SelectMany(l => l).ToList();
        var size = Median(allWords.Select(w => w.Size));
        if (size <= 0)
            return null;
        var baselines = lines.Select(l => l[0].Baseline).ToList();
        var pitches = Enumerable.Range(0, lines.Count - 1).Select(i => Math.Abs(baselines[i] - baselines[i + 1])).ToList();
        var pitch = Median(pitches);
        // A header row can sit a little further from the body than the body's own line pitch, but an isolated title
        // or note above or below the table is not part of it.
        if (pitch < size * 0.9 || pitch > size * 4 || pitches.Any(p => p < pitch * 0.5 || p > pitch * 2.0))
            return null;
        if (pitches.Count >= 3 &&
            (pitches[0] > Median(pitches.Skip(1)) * 1.8 ||
             pitches[^1] > Median(pitches.Take(pitches.Count - 1)) * 1.8))
            return null;

        var left = allWords.Min(w => w.Left);
        var right = allWords.Max(w => w.Right);
        if (right - left < 80)
            return null;

        // Gaps between neighbouring words on a line, wide enough and much wider than that line's ordinary word gap.
        var gaps = new List<(double Center, double Left, double Right)>[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            gaps[i] = [];
            if (line.Count < 2)
                continue;
            // Only gaps below the column minimum are ordinary word spaces; wider ones are candidate column edges.
            var wordGaps = Enumerable.Range(0, line.Count - 1)
                .Select(j => line[j + 1].Left - line[j].Right)
                .Where(g => g is > 0 and < MinColumnGap).ToList();
            var ordinary = wordGaps.Count > 0 ? Median(wordGaps) : 0;
            var threshold = Math.Max(MinColumnGap, Math.Max(ordinary * ColumnGapFactor, size * 0.9));
            for (var j = 0; j < line.Count - 1; j++)
            {
                var (from, to) = (line[j].Right, line[j + 1].Left);
                if (to - from >= threshold)
                    gaps[i].Add(((from + to) / 2, from, to));
            }
        }
        if (gaps.All(g => g.Count == 0))
            return null;

        // Overlapping wide gaps from different lines belong to the same column edge. One edge is chosen per group:
        // the consistent start of the column to its right, or (for right-aligned numbers) the consistent end of the
        // column to its left.
        var allGaps = gaps.SelectMany(g => g).OrderBy(g => g.Left).ToList();
        var groups = new List<List<(double Center, double Left, double Right)>>();
        foreach (var gap in allGaps)
        {
            // Join only when the gap overlaps the group's common x-range; chaining through a single wide gap would
            // otherwise fuse two neighbouring columns into one.
            var group = groups.FirstOrDefault(g =>
            {
                var commonLeft = g.Max(x => x.Left);
                var commonRight = g.Min(x => x.Right);
                return commonLeft <= commonRight &&
                       gap.Left <= commonRight + SeparatorTolerance &&
                       gap.Right >= commonLeft - SeparatorTolerance;
            });
            if (group is null)
                groups.Add([gap]);
            else
                group.Add(gap);
        }
        var needed = Math.Max(3, (int)Math.Ceiling(lines.Count * 0.6));
        var separators = new List<double>();
        foreach (var group in groups)
        {
            if (group.Count < needed || group.Count < 3)
                continue;
            // The x-range where the gaps of every line overlap is clear of all words on both sides: its middle is
            // the safest column boundary, including when a header is left-aligned above right-aligned numbers.
            var commonLeft = group.Max(g => g.Left);
            var commonRight = group.Min(g => g.Right);
            double? x = commonRight - commonLeft >= MinColumnGap
                ? (commonLeft + commonRight) / 2
                : TightEdge(group.Select(g => g.Right))
                  ?? TightEdge(group.Select(g => g.Left))
                  ?? (group.Count(g => g.Right - g.Left >= Math.Max(25, 2.5 * size)) >= needed
                      ? Median(group.Select(g => g.Center))
                      : null);
            if (x is { } edge && edge > left + 12 && edge < right - 12)
                separators.Add(edge);
        }
        separators.Sort();
        var merged = new List<double>();
        foreach (var x in separators)
            if (merged.Count == 0 || x - merged[^1] >= MinColumnGap)
                merged.Add(x);
        separators = merged;
        var ruleLines = horizontal.Where(h => h.Start < right && h.End > left).ToList();
        // Without any horizontal rule, two wide columns look like a label/value form rather than a table.
        if (separators.Count is < 1 or > 8 || (ruleLines.Count == 0 && separators.Count < 2))
            return null;

        var xs = new List<double> { left };
        xs.AddRange(separators);
        xs.Add(right);
        var columns = xs.Count - 1;

        // Assign each word to a column; a word straddling a separator means this is not a column boundary.
        var wordColumns = new int[lines.Count][];
        var lineColumns = new HashSet<int>[lines.Count];
        var crossed = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var cs = new int[lines[i].Count];
            var here = new HashSet<int>();
            for (var j = 0; j < lines[i].Count; j++)
            {
                var word = lines[i][j];
                var x = (word.Left + word.Right) / 2;
                var c = xs.FindLastIndex(e => e <= x);
                if (c < 0 || c >= columns)
                    return null;
                if (separators.Any(s => word.Left + 1 < s && word.Right - 1 > s))
                    crossed++;
                cs[j] = c;
                here.Add(c);
            }
            wordColumns[i] = cs;
            lineColumns[i] = here;
        }
        if (crossed > 1)
            return null;

        // A line that fills only a subset of the previous line's columns continues that row (a cell wrapped onto a
        // second text line). Horizontal rules and any line that starts a new column always start a new row.
        var ruleYs = horizontal.Where(h => h.Position <= lines[0].Max(w => w.Top) + 2 &&
                                           h.Position >= lines[^1].Min(w => w.Bottom) - 2 &&
                                           Math.Min(h.End, right) - Math.Max(h.Start, left) >= 0.5 * (right - left))
            .Select(h => h.Position).OrderDescending().ToList();
        double RuleBetween(List<TextWord> above, List<TextWord> below)
        {
            var mid = (above[0].Baseline + below[0].Baseline) / 2;
            return ruleYs.FirstOrDefault(y => Math.Abs(y - mid) <= Math.Max(4, 0.4 * Math.Abs(above[0].Baseline - below[0].Baseline)));
        }
        var rowGroups = new List<List<int>>([[0]]);
        for (var i = 1; i < lines.Count; i++)
        {
            var above = lineColumns[i - 1];
            var here = lineColumns[i];
            var step = Math.Abs(lines[i - 1][0].Baseline - lines[i][0].Baseline);
            var continuation = RuleBetween(lines[i - 1], lines[i]) <= 0 && here.Count > 0 && here.Count < above.Count &&
                               above.Count >= 2 && here.IsSubsetOf(above) && step <= pitch * 1.3;
            if (continuation)
                rowGroups[^1].Add(i);
            else
                rowGroups.Add([i]);
        }
        var rows = rowGroups.Count;
        if (rows < 2)
            return null;
        var ys = new List<double> { lines[rowGroups[0][0]].Max(w => w.Top) + 2 };
        for (var g = 1; g < rows; g++)
        {
            var above = lines[rowGroups[g - 1][^1]];
            var below = lines[rowGroups[g][0]];
            var rule = RuleBetween(above, below);
            ys.Add(rule > 0 ? rule : (above[0].Baseline + below[0].Baseline) / 2);
        }
        ys.Add(lines[rowGroups[^1][^1]].Min(w => w.Bottom) - 2);

        var cells = new RuledCell[rows, columns];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
                cells[r, c] = new RuledCell(r, c, 1, 1, new PdfRectangle(xs[c], ys[r + 1], xs[c + 1], ys[r]));
        var occupied = new int[rows];
        for (var i = 0; i < lines.Count; i++)
        {
            var r = rowGroups.FindIndex(g => g.Contains(i));
            for (var j = 0; j < lines[i].Count; j++)
                cells[r, wordColumns[i][j]].Words.Add(lines[i][j]);
            if (lineColumns[i].Count >= 2)
                occupied[r]++;
        }
        if (occupied.Count(n => n > 0) < Math.Max(3, (int)Math.Ceiling(rows * 0.75)))
            return null;
        var populated = cells.Cast<RuledCell>().Where(c => c.Words.Count > 0).ToList();
        // A short three-line block without rules is only a table when every cell is one short item; multi-word cells
        // there are tab-stops prose (a schedule of numbered rows with labels and dates).
        var maxWords = lines.Count == 3 && ruleLines.Count == 0 ? 1 : MaxWordsPerCell;
        if (populated.Count < 4 || populated.Any(c => c.Words.Count > maxWords))
            return null;
        if (Enumerable.Range(0, columns).Count(c => Enumerable.Range(0, rows).Any(r => cells[r, c].Words.Count > 0)) < 2)
            return null;

        // Columns must be aligned: their words start together (left-aligned) or end together (right-aligned numbers).
        var aligned = 0;
        for (var c = 0; c < columns; c++)
        {
            var columnWords = Enumerable.Range(0, rows).SelectMany(r => cells[r, c].Words).ToList();
            if (columnWords.Count < 2)
                continue;
            var tolerance = Math.Max(2, size * 0.25);
            var leftAligned = Clustered(columnWords.Select(w => w.Left), tolerance);
            var rightAligned = Clustered(columnWords.Select(w => w.Right), tolerance);
            if (leftAligned || rightAligned)
                aligned++;
            // A right-aligned column's cell ends where its numbers end, so the Word table right-aligns them too.
            if (rightAligned && !leftAligned)
                for (var r = 0; r < rows; r++)
                {
                    var box = cells[r, c].Bounds;
                    if (cells[r, c].Words.Count > 0)
                        cells[r, c].Bounds = new PdfRectangle(box.Left, box.Bottom,
                            Math.Min(box.Right, cells[r, c].Words.Max(w => w.Right) + 3), box.Top);
                }
        }
        if (aligned < (ruleLines.Count > 0 ? 1 : 2))
            return null;

        // Keep the horizontal rules that really appear between these rows as cell borders.
        foreach (var cell in cells.Cast<RuledCell>())
        {
            var box = cell.Bounds;
            cell.Borders = new HBorders(
                HBorder.None, HBorder.None,
                Border(RuleAt(ruleLines, ys[cell.Row], box.Left, box.Right)),
                Border(RuleAt(ruleLines, ys[cell.Row + cell.RowSpan], box.Left, box.Right)));
            cell.Fill = shades.LastOrDefault(s => Intersection(s.Bounds, box) >= 0.8 * Area(box)).Color;
        }

        var bounds = new PdfRectangle(xs[0], ys[^1], xs[^1], ys[0]);
        var paddings = populated.Select(c => c.Words.Min(w => w.Left) - c.Bounds.Left).ToList();
        return new RuledTable(bounds, [.. xs], [.. ys], [.. cells.Cast<RuledCell>()])
        {
            Padding = Math.Clamp(paddings.Min(), 1, 8),
            AutoRowHeight = true,
        };
    }

    /// <summary>A horizontal rule covering most of the cell's top or bottom edge, including a double rule.</summary>
    private static Rule? RuleAt(List<Rule> horizontal, double y, double left, double right)
    {
        var near = horizontal.Where(h => Math.Abs(h.Position - y) <= 3 &&
                                         Math.Min(h.End, right) - Math.Max(h.Start, left) >= 0.6 * (right - left)).ToList();
        if (near.Count == 0)
            return null;
        var best = near.MaxBy(h => Math.Min(h.End, right) - Math.Max(h.Start, left))!;
        return near.Count > 1 ? best with { Thickness = Math.Max(best.Thickness, 1.2) } : best;
    }

    /// <summary>The common x of a column edge, when most lines agree within <see cref="SeparatorTolerance"/>.</summary>
    private static double? TightEdge(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        double? best = null;
        var bestCount = 0;
        foreach (var value in sorted)
        {
            var count = sorted.Count(v => Math.Abs(v - value) <= SeparatorTolerance);
            if (count <= bestCount)
                continue;
            (best, bestCount) = (value, count);
        }
        return bestCount >= Math.Max(3, (int)Math.Ceiling(sorted.Count * 0.6)) ? best : null;
    }

    private static bool Clustered(IEnumerable<double> values, double tolerance)
    {
        var sorted = values.Order().ToList();
        var best = 0;
        for (var i = 0; i < sorted.Count; i++)
        {
            var count = sorted.Count(v => v >= sorted[i] - tolerance && v <= sorted[i] + tolerance);
            best = Math.Max(best, count);
        }
        return best >= Math.Max(2, (int)Math.Ceiling(sorted.Count * 0.65));
    }
}
