// Page layout analysis for PdfDocumentReader: words → lines (split at column gutters) → paragraphs → reading order.
//
// Reading order handles the usual layouts: one column; two or three columns, with titles, figures or footers that span
// the columns in between. A gutter is a vertical strip that no narrow paragraph crosses while text sits next to it on
// both sides; paragraphs wider than a column (or crossing a gutter) separate the page into bands read one after the
// other, and inside a band the columns are read left to right.

using System.Text.RegularExpressions;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Pdf;

internal sealed partial class PdfDocumentReader
{
    /// <summary>Line starts that begin a new paragraph: bullets and "1." / "a)" / "(3)" numbers.</summary>
    private static readonly Regex ListStart = new(
        "^([•◦▪▫●○■□‣⁃∙·\\-–—*]|\\(?\\d{1,3}[.)]|\\(?[a-zA-Z][.)]|[ivxIVX]{1,4}[.)]|[①-⑳]|[가-하][.)])$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The same for a number with Chinese or Japanese text right behind it, which is one word with it ("1.委托方").</summary>
    private static readonly Regex HanListStart = new(
        "^(\\(?\\d{1,2}[.)]|\\d{1,2}、|（\\d{1,2}）|[一二三四五六七八九十]{1,3}、|[①-⑳])[\\u3040-\\u30FF\\u3400-\\u9FFF“《【]",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// A bullet, or a list number as right-to-left text draws it, read from the left: ".1", "۔1", ")1(" (also "(1" and
    /// ")1") or "-1" for "1.", "1۔", "(1)", "1)" and "1-".
    /// </summary>
    private static readonly Regex DrawnListMarker = new(
        "^([•◦▪▫●○■□‣⁃∙·\\-–—*]|[.۔()\\-]\\d{1,3}|[()]\\d{1,3}[()])$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Gives the items of a right-to-left list their tab where the bullet or number stands too close to its text for
    /// <see cref="Lines"/> to split the row. A marker in line with another one, text included, needs less of a gap: "10."
    /// leaves little of the tab. A full line right above, flush with the marker, makes it a sentence that wraps before
    /// "3.", unless the marker is in such a list and the sentence does not go on below it.
    /// </summary>
    private static void MarkRightToLeftItems(List<TextLine> lines)
    {
        if (!lines.Any(l => l.Words.Any(w => ComplexScripts.Direction(w.Text) < 0)))
            return;
        var markers = lines.Where(l => l.EndsWithDrawnMarker).ToList();
        var rows = lines.ToLookup(l => l.Row);
        // Whether each word reads from the right without any marks.
        var fromRight = new Dictionary<TextWord, bool>();
        if (markers.Count > 0)
        {
            foreach (var item in Grouped(lines))
            {
                var right = item.RightToLeft;
                foreach (var word in item.Lines.SelectMany(l => l.Words))
                    fromRight[word] = right;
            }
        }
        var pagePitch = markers.Count > 0 ? DominantPitch(lines) : 0;
        var known = new Dictionary<TextLine, bool>(); // whether a number is an amount, judged once for its whole run
        // Asked again for each pair of markers: a page can have thousands of lines.
        var (goesOn, amountBelow) = (new Dictionary<TextLine, bool>(), new Dictionary<TextLine, bool>());
        // Split from its text, each one starts an item: joined to one tall paragraph, the numbers would look like a column.
        foreach (var marker in markers.Where(l => l.Words.Count == 1))
        {
            var text = TextBeside(marker);
            marker.RightToLeftMarker = text is not null && new TextLine([.. text.Words, .. marker.Words]).LooksMarked && !IsAmount(marker)
                && !Unclear(marker, text.Words);
        }
        foreach (var line in markers.Where(l => l.Words.Count > 1 && l.Tabs.Count == 0))
        {
            var inList = markers.Any(o => o != line && Math.Abs(o.Right - line.Right) <= 1 && Numbered(o) == Numbered(line)
                && Math.Abs(TextRight(o) - line.Words[^2].Right) <= 1 && !GoesOn(o));
            // Text right below that starts under the marker: a sentence, or an item typed with a space instead of a tab.
            var textBelow = lines.Any(l => !l.EndsWithDrawnMarker && Math.Abs(l.Right - line.Right) <= 0.5 * line.Size
                && RightAbove(line, l));
            var confirmed = inList && !textBelow;
            line.RightToLeftMarker = !IsAmount(line) && (line.LooksMarked
                ? confirmed || !GoesOn(line)
                : confirmed && line.RightToLeft && line.GapBeforeLastWord(0.4))
                && !Unclear(line, line.Words.GetRange(0, line.Words.Count - 1));
            if (line.RightToLeftMarker)
                line.Tabs.Add(line.Words.Count - 1);
        }
        // Beside a marked item the other lines may be grouped otherwise, but they read as they would without the marks.
        if (markers.Any(l => l.RightToLeftMarker))
        {
            foreach (var line in lines.Where(l => !l.RightToLeftMarker && ReadsOtherwise(l.Words, _ => true)))
                line.FromRight = fromRight[line.Words[0]];
        }

        bool RightAbove(TextLine line, TextLine below) => line.Baseline > below.Baseline
            && line.Baseline - below.Baseline < Math.Max(2 * below.Size, 1.08 * pagePitch);

        // Whether the item is left unmarked because without the marks its row reads from the left, with Latin text beside or below
        // it: numbers in it would change their order ("Tel: 04 555 7777"), and a dash or dot may belong to an amount ("AED -",
        // with "25.00" on the next line).
        bool Unclear(TextLine marker, List<TextWord> text) => (!Numbered(marker) && !fromRight[text[0]])
            || rows[marker.Row].Where(l => !l.EndsWithDrawnMarker || IsAmount(l)).Select(l => l.Words).Append(text)
                .Any(w => !fromRight[w[0]] && MovesNumbers(w));

        // Whether the line may go on with the text right above it: that one is full and starts at the same place, after its own
        // marker, or is indented as the first line of a paragraph (not as the text of a list item).
        bool GoesOn(TextLine line) => goesOn.TryGetValue(line, out var goes) ? goes : goesOn[line] = lines.Any(l => RightAbove(l, line) && l.Left <= line.Left + line.Size
            && (Math.Abs((l.EndsWithDrawnMarker ? TextRight(l) : l.Right) - line.Right) <= 1
                || (!l.EndsWithDrawnMarker && l.Right < line.Right && l.Right > line.Right - 4 * line.Size
                    && Math.Abs(l.Right - TextRight(line)) > 1 && !markers.Any(m => m.Row == l.Row))));

        // "-25", ".5" and "(25)" are amounts, not list numbers, unless they stand in a run that counts from 1 to 3 or more, and,
        // but for ".5", no plain amount stands right below. "۔" is no decimal point: there one number that follows another will do.
        bool IsAmount(TextLine marker)
        {
            if (!Numbered(marker))
                return false;
            if (known.TryGetValue(marker, out var amount))
                return amount;
            var (word, sign) = (marker.Words[^1], marker.Words[^1].Text[0]);
            var column = markers.Where(o => InLine(o.Words[^1], word) && o.Words[^1].Text[0] == sign
                && TextRight(o) > double.MinValue).OrderByDescending(o => o.Baseline).ToList(); // a page number has no text
            var numbers = column.Where(Numbered).ToList();
            if (sign == '۔')
                return numbers.Count > 1 && !numbers.Zip(numbers.Skip(1)).Any(o => Number(o.Second) == Number(o.First) + 1);
            var first = numbers.IndexOf(marker);
            if (first < 0)
                return true; // a glyph without width
            var last = first;
            while (first > 0 && Follows(numbers[first - 1], numbers[first]))
                first--;
            while (last < numbers.Count - 1 && Follows(numbers[last], numbers[last + 1]))
                last++;
            var amounts = Number(numbers[first]) != 1 || Number(numbers[last]) < 3
                || numbers[first..(last + 1)].Any(o => char.GetNumericValue(o.Words[^1].Text[1]) == 0) // ".03"
                || (sign != '.' && column.Any(AmountBelow)); // the section number "2.2" may stand below "3."
            foreach (var number in numbers[first..(last + 1)])
                known[number] = amounts;
            return amounts;
        }

        // Whether the number goes on with the list of the one before it: it lines up with that one exactly (the cells of a table
        // right below mostly only nearly do; the right edge tells less, as "2" and "3" differ in width), its text starts at about
        // the same place, and only the rest of the item above stands in between, line by line. A heading, a price or a gap ends the
        // list, and so does a number that touches its text: a price may look like that too.
        bool Follows(TextLine above, TextLine below)
        {
            var (word, next) = (above.Words[^1], below.Words[^1]);
            if (Number(below) != Number(above) + 1 || Math.Abs(TextRight(above) - TextRight(below)) > 0.5 * below.Size
                || (Math.Abs(word.Left - next.Left) > 0.1 && (word.Text.Length == next.Text.Length || Math.Abs(word.Right - next.Right) > 0.1)))
                return false;
            var starts = new List<double> { TextRight(above) }; // of the item and of the lists inside it
            var last = above;
            foreach (var row in lines.Where(l => l.Baseline < above.Baseline && l.Baseline > below.Baseline
                && l.Row != above.Row && l.Row != below.Row).GroupBy(l => l.Row).OrderByDescending(r => r.Max(l => l.Baseline)))
            {
                var line = row.MaxBy(l => l.Right)!;
                if (row.Any(l => l.Words.Any(w => InLine(w, next)))
                    || (!line.EndsWithDrawnMarker && !(starts.Any(s => Math.Abs(s - line.Right) <= 0.5 * line.Size) && Wraps(last, line))))
                    return false;
                if (line.EndsWithDrawnMarker)
                    starts.Add(TextRight(line));
                if (!RightAbove(last, line))
                    return false;
                last = line;
            }
            return RightAbove(last, below);
        }

        // Whether the text of the row above goes on in the line: in the same style, and its first word did not fit up there. A
        // heading looks like that too, but the row above it mostly ends early.
        bool Wraps(TextLine above, TextLine line)
        {
            var (end, start) = ((above.Words.Count == 1 ? TextBeside(above) ?? above : above).Words[0], line.Words[^1]);
            return end.Format.Bold == start.Format.Bold && Math.Abs(end.Size - start.Size) < 0.5 && !FitsAbove(lines, end.Left, line);
        }

        // Whether the row right below has an amount in line with the marker, maybe with a currency, and a gap away from other
        // text.
        bool AmountBelow(TextLine marker) => amountBelow.TryGetValue(marker, out var amount) ? amount : amountBelow[marker] = lines.Where(l => RightAbove(marker, l)).GroupBy(l => l.Row).Any(row =>
        {
            var words = row.SelectMany(l => l.Words).OrderBy(w => w.Left).ToList();
            var start = words.FindIndex(w => InLine(w, marker.Words[^1]));
            if (start < 0 || row.Any(l => l.EndsWithDrawnMarker && l.Words[^1] == words[start]))
                return false;
            var end = start;
            while (start > 0 && !Apart(start))
                start--;
            while (end < words.Count - 1 && !Apart(end + 1))
                end++;
            return start > 0 && end - start < 3 && words[start..(end + 1)].Any(w => w.Text.Any(char.IsDigit));

            bool Apart(int i) => words[i].Left - words[i - 1].Right > 0.8 * words[i].Size;
        });

        static bool InLine(TextWord a, TextWord b) => a.Left < b.Right && a.Right > b.Left;

        static bool Numbered(TextLine line) => line.Words[^1].Text.Any(char.IsDigit);

        static int Number(TextLine line) => line.Words[^1].Text.Where(char.IsDigit).Aggregate(0, (n, c) => n * 10 + (int)char.GetNumericValue(c));

        TextLine? TextBeside(TextLine marker) => rows[marker.Row].Where(l => l.Right < marker.Left).MaxBy(l => l.Right);

        // Where the text of a marker's row starts, also when the marker was split from it; far off for a lone page number.
        double TextRight(TextLine marker) => marker.Words.Count > 1
            ? marker.Words[^2].Right
            : TextBeside(marker)?.Right ?? double.MinValue;
    }

    private static bool StartsList(TextWord word) => ListStart.IsMatch(word.Text) || HanListStart.IsMatch(word.Text);

    /// <summary>
    /// A word that holds the dot leader of a table-of-contents entry: "Title.........12" is one word for PdfPig. The
    /// title before the dots and the page number after them are optional.
    /// </summary>
    private static readonly Regex LeaderWord = new(
        "^(?<title>.*?)(?<dots>[.…·．]{8,})(?<page>\\d{1,4})?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex PageDigits = new("^\\d{1,4}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Index of the word of <paramref name="words"/> that is the dot leader of a table-of-contents entry (the line
    /// ends with a page number, in the same word or in the word after the dots), or -1.
    /// </summary>
    private static int FindLeader(List<TextWord> words)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var match = LeaderWord.Match(words[i].Text);
            if (!match.Success)
                continue;
            if (match.Groups["page"].Success || (i == words.Count - 2 && PageDigits.IsMatch(words[^1].Text)))
                return i;
        }
        return -1;
    }

    // ───────────────────────── Lines ─────────────────────────

    /// <summary>
    /// Groups words on a common baseline into lines, top to bottom, and splits a line where the gap between two words
    /// is much wider than a space (a column gutter or a tab stop far away).
    /// </summary>
    private static List<TextLine> Lines(List<TextWord> words)
    {
        var rows = new List<List<TextWord>>();
        foreach (var word in words.OrderByDescending(w => w.Baseline).ThenBy(w => w.Left))
        {
            // Words belong to a recent row whose baseline is close; smaller superscripts sit a little higher.
            List<TextWord>? row = null;
            for (var r = rows.Count - 1; r >= Math.Max(0, rows.Count - 3) && row is null; r--)
            {
                var first = rows[r][0];
                var tolerance = 0.5 * Math.Min(first.Size, word.Size);
                if (Math.Abs(first.Baseline - word.Baseline) <= tolerance || (word.Bottom < first.Top && word.Top > first.Baseline && word.Size < first.Size * 0.8))
                    row = rows[r];
            }
            if (row is null)
                rows.Add(row = []);
            row.Add(word);
        }

        // A space is about a quarter of the font size; the median gap between words of a line tells the page's spacing.
        var gaps = new List<double>();
        foreach (var row in rows)
        {
            row.Sort((a, b) => a.Left.CompareTo(b.Left));
            for (var i = 1; i < row.Count; i++)
                gaps.Add(row[i].Left - row[i - 1].Right);
        }
        var space = gaps.Count > 0 ? Math.Max(0.5, Median(gaps.Where(g => g > 0))) : 3;

        var parts = rows.ConvertAll(FormParts);
        var lines = new List<TextLine>();
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            if (parts[r].Count >= 2)
            {
                var tabbed = new TextLine(row, r);
                tabbed.Tabs.AddRange(parts[r]);
                lines.Add(tabbed);
                continue;
            }
            var current = new List<TextWord> { row[0] };
            for (var i = 1; i < row.Count; i++)
            {
                var gap = row[i].Left - row[i - 1].Right;
                var size = Math.Min(row[i].Size, row[i - 1].Size);
                if (gap > Math.Max(5 * space, 1.5 * size))
                {
                    lines.Add(new TextLine(current, r));
                    current = [];
                }
                current.Add(row[i]);
            }
            lines.Add(new TextLine(current, r));
        }
        return lines;
    }

    /// <summary>
    /// Where the parts of a row of a Chinese or Japanese form start (the first left out): the words after a gap wider
    /// than 1.5 em. Such text has no spaces, so the gaps between a form's labels and values are most of its page's gaps
    /// and pass for spaces; two rows of fields then became one paragraph (issue #1311). The row's first word is read
    /// for any Han character: a label with its number glued on ("保险单号：E0000000000") is one word whose last
    /// character is a digit, but it is a form row all the same. Two wide gaps on a Han row are enough — justified Han
    /// text stretches its letters far less than 1.5 em — and a row on its own gets its tabs too (a lone "保险单号：…
    /// 申报单编号：… 申报日期：…" under the title of a form).
    /// </summary>
    private static List<int> FormParts(List<TextWord> row)
    {
        var parts = new List<int>();
        for (var i = 1; i < row.Count; i++)
        {
            if (row[i].Left - row[i - 1].Right > 1.5 * Math.Min(row[i].Size, row[i - 1].Size))
                parts.Add(i);
        }
        return parts.Count >= 2 && row[0].Text.Any(IsCjk) && !SpacedOut() ? parts : [];

        // A title set wide ("合　同　书"): every part is one character.
        bool SpacedOut() => Enumerable.Range(0, parts.Count + 1).All(p =>
        {
            var (start, end) = (p == 0 ? 0 : parts[p - 1], p == parts.Count ? row.Count : parts[p]);
            return end - start == 1 && row[start].Text.Length == 1;
        });
    }

    /// <summary>
    /// Joins the parts of a split row again, with a tab between them, where no column gutter lies between the parts
    /// and the gap is a tab: after a list number ("1."), wider than a column gutter with a ragged line end (6 em), or
    /// at the same place as a tab in a row right above or below (the value column of a form, whatever the label's
    /// length). "1.  RFP Published   08/14/2026" stays one row instead of three paragraphs. The bullet or number of a
    /// right-to-left list stands on the right of its text; its tab says nothing about the rows around it. Null when no row
    /// changes.
    /// </summary>
    private static List<TextLine>? JoinTabbedRows(List<TextLine> lines, List<Item> items)
    {
        var rows = lines.GroupBy(l => l.Row).Select(g => g.ToList()).ToList();
        if (items.Count == 0 || rows.All(r => r.Count == 1))
            return null;
        var gutters = Gutters(items, items.Min(i => i.Left), items.Max(i => i.Right));

        // Gaps that may be tabs: (row, index of the part after the gap, where that part starts).
        var candidates = new List<(int Row, int Part, double X)>();
        var tabs = new HashSet<(int Row, int Part)>();
        var markers = new HashSet<(int Row, int Part)>(); // tabs before the bullet or number of a right-to-left list
        foreach (var row in rows)
        {
            for (var p = 1; p < row.Count; p++)
            {
                var (before, after) = (row[p - 1], row[p]);
                if (gutters.Any(g => g.Start >= before.Right - 2 && g.End <= after.Left + 2))
                    continue;
                if (after.Words.Count == 1 && after.RightToLeftMarker)
                    markers.Add((before.Row, p));
                candidates.Add((before.Row, p, after.Left));
                var number = before.Words.Count == 1 && ListStart.IsMatch(before.Words[0].Text);
                if (number || after.Left - before.Right > 6 * Math.Max(before.Size, after.Size))
                    tabs.Add((before.Row, p));
            }
        }
        if (tabs.Count == 0 && markers.Count == 0)
            return null;
        for (var grown = true; grown;)
        {
            grown = false;
            foreach (var (row, part, x) in candidates)
            {
                if (!tabs.Contains((row, part)) && candidates.Any(c => tabs.Contains((c.Row, c.Part)) && Math.Abs(c.Row - row) <= 2 && Math.Abs(c.X - x) <= 1.5))
                    grown |= tabs.Add((row, part));
            }
        }

        var result = new List<TextLine>();
        foreach (var row in rows)
        {
            var current = row[0];
            for (var p = 1; p < row.Count; p++)
            {
                if (tabs.Contains((current.Row, p)) || markers.Contains((current.Row, p)))
                {
                    var joined = new TextLine([.. current.Words, .. row[p].Words], current.Row);
                    joined.Tabs.AddRange(current.Tabs);
                    joined.Tabs.Add(current.Words.Count);
                    joined.Tabs.AddRange(row[p].Tabs.Select(t => t + current.Words.Count));
                    joined.RightToLeftMarker = row[p].RightToLeftMarker;
                    joined.FromRight = current.FromRight ?? row[p].FromRight;
                    current = joined;
                }
                else
                {
                    result.Add(current);
                    current = row[p];
                }
            }
            result.Add(current);
        }
        return result;
    }

    /// <summary>
    /// Whether the first word of a right-to-left line would have fitted after the line above it, which ends at
    /// <paramref name="end"/>. The text of the page, or at least 15 em, tells how far that one could go; with another column
    /// beside it, only the text that starts at the same place.
    /// </summary>
    private static bool FitsAbove(List<TextLine> lines, double end, TextLine line)
    {
        var column = lines.Where(l => l.Row != line.Row && Math.Abs(l.Right - line.Right) <= 0.5 * line.Size && l.Words.Any(w => w.Text.Any(char.IsLetter))).ToList();
        var left = column.Select(l => l.Left).Append(line.Left).Min();
        var beside = lines.Where(l => l.Right < left).ToList();
        if (!beside.Any(l => column.Any(c => Math.Abs(l.Baseline - c.Baseline) < c.Size)))
            left = Math.Min(line.Right - 15 * line.Size, lines.Where(l => l.Left < line.Right && l.Right > line.Left).Append(line).Min(l => l.Left));
        return end - 0.3 * line.Size - line.Words[^1].Start > left + 0.5 * line.Size;
    }

    // ───────────────────────── Paragraphs ─────────────────────────

    /// <summary>
    /// Stacks lines into paragraphs. A line continues the paragraph right above it when it is close below (at most
    /// about one line pitch), overlaps it horizontally and has a similar size, unless it starts a new paragraph: a
    /// bullet or number, a first-line indent, or a previous line that ended early (its next word would have fit).
    /// </summary>
    private static List<Item> Paragraphs(List<TextLine> lines)
    {
        var items = new List<Item>();
        var pagePitch = DominantPitch(lines);
        foreach (var line in lines)
        {
            Item? best = null;
            var bestDistance = double.MaxValue;
            foreach (var item in items)
            {
                if (line.Tabs.Count > 0)
                    break; // a tabbed row starts its own paragraph
                var last = item.Lines[^1];
                // Table-of-contents entries (title, dot leader, page number) are one paragraph each.
                if (line.LeaderIndex >= 0 || item.Lines[0].LeaderIndex >= 0)
                    continue;
                // A tabbed row continues only with text under its last part (the wrapped text of "1.  Text …").
                var head = item.Lines[0];
                if (head.Tabs.Count > 0 && Math.Abs(head.RightToLeftMarker
                        ? line.Right - head.Words[head.Tabs[^1] - 1].Right
                        : line.Left - head.Words[head.Tabs[^1]].Left) > 0.5 * line.Size)
                    continue;
                var distance = last.Baseline - line.Baseline;
                var size = Math.Max(last.Size, line.Size);
                // A fixed line spacing (23 pt for 12 pt text is 1.92 em) is no paragraph gap: the page's usual pitch stays inside.
                var spaced = pagePitch > 0 && Math.Abs(distance - pagePitch) <= 0.08 * pagePitch;
                // Sizes must match closely: a 14 pt heading under 12 pt text is a paragraph of its own. The size of a line is
                // the one most of its characters have, so a single larger word (12 pt in 10.5 pt text) does not split the paragraph.
                var mainSize = Math.Max(last.MainSize, line.MainSize);
                if (distance <= 0 || (distance > 1.9 * size && !spaced) || Math.Abs(last.MainSize - line.MainSize) > Math.Max(1.0, 0.08 * mainSize))
                    continue;
                if (item.Lines.Count >= 2 && distance > 1.3 * Pitch(item))
                    continue; // more space than between the lines so far: a new paragraph
                var overlap = Math.Min(item.Right, line.Right) - Math.Max(item.Left, line.Left);
                if (overlap < 0.3 * Math.Min(item.Width, line.Right - line.Left))
                    continue;
                if (item.FromRight is { } side && line.FromRight == !side)
                    continue; // it would read otherwise
                // A heading with a number of its own under the text of a right-to-left item is no wrapped text.
                if (head.Tabs.Count > 0 && head.RightToLeftMarker && lines.Any(l => l.Row == line.Row && l.Left > line.Right && l.Left < head.Right))
                    continue;
                if (distance < bestDistance)
                    (best, bestDistance) = (item, distance);
            }

            if (best is not null && !StartsParagraph(best, line))
            {
                best.Lines.Add(line);
            }
            else
            {
                var item = new Item();
                item.Lines.Add(line);
                items.Add(item);
            }
        }
        return items;
    }

    /// <summary>
    /// The line pitch (baseline to baseline, in points) most lines of the page have to the line right below them
    /// (same size, overlapping horizontally, between 1 and 2.6 em); 0 when fewer than three pairs agree.
    /// </summary>
    private static double DominantPitch(List<TextLine> lines)
    {
        var pitches = new List<double>();
        foreach (var line in lines)
        {
            var nearest = double.MaxValue;
            foreach (var other in lines)
            {
                var distance = line.Baseline - other.Baseline;
                if (distance < 0.8 * line.Size || distance >= nearest || Math.Abs(line.Size - other.Size) > 0.5)
                    continue;
                var overlap = Math.Min(line.Right, other.Right) - Math.Max(line.Left, other.Left);
                if (overlap < 0.3 * Math.Min(line.Right - line.Left, other.Right - other.Left))
                    continue;
                nearest = distance;
            }
            if (nearest >= line.Size && nearest <= 2.6 * line.Size)
                pitches.Add(Math.Round(nearest * 2) / 2);
        }

        var bestPitch = 0.0;
        var bestCount = 0;
        foreach (var candidate in pitches.Distinct())
        {
            var count = pitches.Count(p => Math.Abs(p - candidate) <= 0.5);
            if (count > bestCount || (count == bestCount && candidate < bestPitch))
                (bestPitch, bestCount) = (candidate, count);
        }
        return bestCount >= 3 ? bestPitch : 0;
    }

    private static bool StartsParagraph(Item item, TextLine line)
    {
        var last = item.Lines[^1];
        var em = line.Size;
        if (StartsList(line.First) || (line.Words.Count == 1 && line.RightToLeftMarker))
            return true;
        var listItem = StartsList(item.Lines[0].First) || item.Lines[0].Tabs.Count > 0;
        var firstWord = line.First.Start;
        if (line.RightToLeft && last.RightToLeft)
        {
            // The same, mirrored: right-to-left lines start at the right.
            var bodyRight = item.Lines.Count > 1 ? item.Lines.Skip(1).Max(l => l.Right) : last.Right;
            if (line.Right < bodyRight - 0.8 * em && !listItem && (item.Lines.Count > 1 || line.Right < last.Right - 0.8 * em))
                return true;
            var start = Math.Min(item.Left, line.Left);
            return last.Left - 0.3 * em - firstWord > start + 0.5 * em && item.Right - start > 10 * em;
        }

        // First-line indent: this line starts further right than the paragraph's other lines.
        var bodyLeft = item.Lines.Count > 1 ? item.Lines.Skip(1).Min(l => l.Left) : last.Left;
        if (line.Left > bodyLeft + 0.8 * em && !listItem && (item.Lines.Count > 1 || line.Left > last.Left + 0.8 * em))
            return true;

        // The previous line ended although the next word would have fitted: the paragraph ended there. The lines of a
        // right-to-left item end at the left, and on the right its marker stands out.
        if (item.Lines[0] is { RightToLeftMarker: true, Tabs.Count: > 0 })
            return false;
        var right = Math.Max(item.Right, line.Right);
        return last.Right + 0.3 * em + firstWord < right - 0.5 * em && right - item.Left > 10 * em;
    }

    // ───────────────────────── Reading order ─────────────────────────

    /// <summary>Orders a page's paragraphs and pictures for reading and sets the column each one sits in.</summary>
    private static List<Item> ReadingOrder(List<Item> items)
    {
        if (items.Count == 0)
            return items;
        var areaLeft = items.Min(i => i.Left);
        var areaRight = items.Max(i => i.Right);
        foreach (var item in items)
            (item.ContainerLeft, item.ContainerRight) = (areaLeft, areaRight);

        var gutters = Gutters(items, areaLeft, areaRight);
        if (gutters.Count == 0)
            return [.. items.OrderByDescending(i => i.ReadingTop).ThenBy(i => i.Left)];

        // Column bounds between the gutters.
        var edges = new List<double> { areaLeft };
        foreach (var (start, end) in gutters)
            edges.AddRange([start, end]);
        edges.Add(areaRight);
        int ColumnOf(Item item)
        {
            var center = (item.Left + item.Right) / 2;
            for (var c = 0; c < edges.Count / 2; c++)
            {
                if (center <= edges[2 * c + 1] + 1)
                    return c;
            }
            return edges.Count / 2 - 1;
        }
        bool Spans(Item item) => gutters.Any(g => item.Left < g.Start - 1 && item.Right > g.End + 1);

        var columnItems = items.Where(i => !Spans(i)).ToList();
        foreach (var item in columnItems)
        {
            var column = ColumnOf(item);
            var members = columnItems.Where(i => ColumnOf(i) == column).ToList();
            (item.ContainerLeft, item.ContainerRight) = (members.Min(i => i.Left), members.Max(i => i.Right));
        }

        // Spanning items split the page into bands; each band is read column by column.
        var result = new List<Item>();
        var remaining = columnItems.ToList();
        foreach (var separator in items.Where(Spans).OrderByDescending(i => i.ReadingTop))
        {
            var above = remaining.Where(i => i.ReadingTop > separator.ReadingTop).ToList();
            result.AddRange(above.OrderBy(ColumnOf).ThenByDescending(i => i.ReadingTop));
            remaining.RemoveAll(above.Contains);
            result.Add(separator);
        }
        result.AddRange(remaining.OrderBy(ColumnOf).ThenByDescending(i => i.ReadingTop));
        return result;
    }

    /// <summary>
    /// Vertical strips between columns: no narrow item crosses them, text lies on both sides next to each other over
    /// several lines, and the strip is at least a few points wide.
    /// </summary>
    private static List<(double Start, double End)> Gutters(List<Item> items, double left, double right)
    {
        var width = right - left;
        var narrow = items.Where(i => i.Width < width * 0.6).ToList();
        if (narrow.Count < 2 || width < 100)
            return [];

        const double Bin = 2;
        var bins = (int)Math.Ceiling(width / Bin);
        var covered = new bool[bins];
        foreach (var item in narrow)
        {
            for (var b = Math.Max(0, (int)((item.Left - left) / Bin)); b < Math.Min(bins, (int)Math.Ceiling((item.Right - left) / Bin)); b++)
                covered[b] = true;
        }

        var gutters = new List<(double, double)>();
        for (var b = 0; b < bins;)
        {
            if (covered[b])
            {
                b++;
                continue;
            }
            var start = b;
            while (b < bins && !covered[b])
                b++;
            var (gapLeft, gapRight) = (left + start * Bin, left + b * Bin);
            if (start == 0 || b >= bins || gapRight - gapLeft < 6)
                continue;

            // Real columns: both sides hold a good share of the page's text height (a heading and a date on one line
            // do not), with text next to each other over a few lines.
            var leftSide = narrow.Where(i => i.Right <= gapLeft + 1).ToList();
            var rightSide = narrow.Where(i => i.Left >= gapRight - 1).ToList();
            var textHeight = Math.Max(1, (items.Max(i => i.Top) - items.Min(i => i.Bottom)) * 0.2);
            static double Height(List<Item> side) => side.Sum(i => i.Top - i.Bottom);
            static int Lines(List<Item> side) => side.Sum(i => Math.Max(1, i.Lines.Count));
            var overlapping = leftSide.Any(l => rightSide.Any(r => Math.Min(l.Top, r.Top) - Math.Max(l.Bottom, r.Bottom) > 2 * Math.Max(l.Size, r.Size)));
            if (Height(leftSide) >= textHeight && Height(rightSide) >= textHeight && Lines(leftSide) >= 3 && Lines(rightSide) >= 3 && overlapping)
                gutters.Add((gapLeft, gapRight));
        }
        return gutters;
    }
}
