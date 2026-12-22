// HDocument → plain text: paragraphs separated by an empty line, list markers and numbers written out, table rows
// as tab-separated cells, text boxes on lines of their own and footnotes collected at the end. Used for e-books.
// WriteLines is a word processor's "plain text" instead (RTF, Word and ODT → TXT): a line per paragraph, an empty
// paragraph an empty line, and the text's own spaces and tabs as they are. WriteHwp is that for HWP / HWPX → TXT as
// 2.x wrote it (#2384): a table starts after an empty line, and a cell keeps a line for each of its paragraphs but
// the empty ones at its start and end, which made blank lines between the rows.
//
// Both write a list number or bullet followed by a tab, as Word and LibreOffice save a list as plain text (a Word list
// level that asks for a space or nothing after its number gets that). A page number or page count field writes the
// number the source showed when it was saved (Word's field result, ODT's text, RTF's \fldrslt), else the number counted
// from the page breaks and sections: plain text has no pages to lay out, and an empty field lost the number.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Hwp.Hwpx;

internal static class PlainTextWriter
{
    /// <summary>The text of a document, its paragraphs separated by an empty line.</summary>
    public static string Write(HDocument document) => Write(document, lines: false);

    /// <summary>
    /// The text of a document as a word processor saves it as plain text: a line per paragraph and per line break, an
    /// empty paragraph an empty line, leading spaces, runs of spaces and tabs kept, no indentation added.
    /// </summary>
    public static string WriteLines(HDocument document) => Write(document, lines: true);

    /// <summary>
    /// The text of an HWP or HWPX document: <see cref="WriteLines"/>, with an empty line before each table and the
    /// paragraphs of a cell on lines of their own, those empty at the cell's start and end left out.
    /// </summary>
    public static string WriteHwp(HDocument document) => Write(document, lines: true, hwp: true);

    /// <summary>What the text collects on the way: the notes, and the page it is on for the page number fields.</summary>
    private sealed class State
    {
        public List<string> Notes { get; } = [];

        /// <summary>The page the text is on, counted from the sections and the page breaks.</summary>
        public int Page { get; set; } = 1;

        /// <summary>The pages of the document, counted so.</summary>
        public int Pages { get; init; } = 1;
    }

    private static string Write(HDocument document, bool lines, bool hwp = false)
    {
        Nesting.Limit(document);
        var sb = new StringBuilder();
        var state = new State { Pages = document.Sections.Sum(s => 1 + s.Blocks.Count(BreaksPage)) };
        var numbers = new ListNumbers();
        for (var i = 0; i < document.Sections.Count; i++)
        {
            var section = document.Sections[i];
            state.Page = section.StartPageNumber ?? (i == 0 ? 1 : state.Page + 1);
            if (lines)
                Lines(section.Blocks, sb, state, numbers, hwp);
            else
                Blocks(section.Blocks, sb, state, numbers);
        }
        if (state.Notes.Count > 0)
        {
            sb.AppendLine().AppendLine("----");
            for (var i = 0; i < state.Notes.Count; i++)
                sb.AppendLine($"[{i + 1}] {state.Notes[i]}");
        }
        // Line by line, only the empty paragraphs at the end go: the last line keeps its own spaces. An HWP's text
        // starts with its first line of text too (a section's first paragraph often holds only its settings).
        var text = lines ? sb.ToString().TrimEnd('\r', '\n') : sb.ToString().TrimEnd();
        if (hwp)
            text = text.TrimStart('\r', '\n');
        return text + Environment.NewLine;
    }

    private static bool BreaksPage(HBlock block) => block is HParagraph { PageBreakBefore: true } or HTable { PageBreakBefore: true };

    /// <summary>The blocks for <see cref="WriteLines"/>: every paragraph and table row ends with a line end.</summary>
    private static void Lines(List<HBlock> blocks, StringBuilder sb, State state, ListNumbers numbers, bool hwp = false)
    {
        foreach (var block in blocks)
        {
            if (BreaksPage(block))
                state.Page++;
            // A paragraph that held only its page break is an empty line, as Word and LibreOffice write it: the reader
            // left it out, as the layout does.
            for (var i = 0; i < block.BreakParagraphsBefore; i++)
                sb.AppendLine();
            switch (block)
            {
                case HParagraph paragraph:
                    {
                        var text = Inlines(paragraph.Inlines, state, trim: false);
                        if (paragraph.Inlines.Count > 0 && paragraph.Inlines[^1] is HTextBox)
                            text = text.TrimEnd('\n'); // the box's own line end, not an empty line
                        if (paragraph.Inlines.Any(i => i is HShape { Kind: HShapeKind.Line }) && text.Trim().Length == 0)
                            text = "* * *";
                        if (paragraph.List is { } list)
                        {
                            var marker = Marker(list, numbers);
                            var indent = new string(' ', list.Level * 4);
                            sb.Append(indent).Append(marker)
                              .Append(text.Replace("\n", Environment.NewLine + indent + Under(marker)));
                        }
                        else
                        {
                            sb.Append(text.Replace("\n", Environment.NewLine));
                        }
                        sb.AppendLine();
                        break;
                    }
                case HTable table when hwp:
                    // Its caption first, as in the other text; then the table after an empty line.
                    Lines(table.Caption, sb, state, numbers, hwp);
                    if (table.Rows.Count == 0)
                        break;
                    if (sb.Length > 0)
                        sb.AppendLine();
                    foreach (var row in table.Rows)
                        sb.AppendJoin('\t', row.Cells.Select(c => CellLines(c, state))).AppendLine();
                    break;
                case HTable { Rows.Count: > 0 } table:
                    foreach (var row in table.Rows)
                        sb.AppendJoin('\t', row.Cells.Select(c => Cell(c, state))).AppendLine();
                    break;
            }
        }
    }

    /// <summary>
    /// A cell's text for <see cref="WriteHwp"/>: a line for each paragraph (and each line break in one), a table nested
    /// in it on one line (<see cref="NestedTable"/>), and no empty lines at its start or end.
    /// </summary>
    private static string CellLines(HCell cell, State state)
    {
        var lines = new List<string>();
        foreach (var block in cell.Blocks)
        {
            switch (block)
            {
                case HParagraph paragraph:
                    lines.AddRange(Inlines(paragraph.Inlines, state).Replace('\t', ' ').Split('\n'));
                    break;
                case HTable table:
                    lines.Add(NestedTable(table, state));
                    break;
            }
        }
        var first = lines.FindIndex(l => l.Trim().Length > 0);
        if (first < 0)
            return "";
        var last = lines.FindLastIndex(l => l.Trim().Length > 0);
        return string.Join(Environment.NewLine, lines.Skip(first).Take(last - first + 1));
    }

    private static void Blocks(List<HBlock> blocks, StringBuilder sb, State state, ListNumbers numbers)
    {
        HBlock? previous = null;
        foreach (var block in blocks)
        {
            if (BreaksPage(block))
                state.Page++;
            switch (block)
            {
                case HParagraph paragraph:
                    {
                        var text = Inlines(paragraph.Inlines, state);
                        if (paragraph.Inlines.Any(i => i is HShape { Kind: HShapeKind.Line }) && text.Length == 0)
                            text = "* * *";
                        if (text.Trim().Length == 0 && paragraph.List is null)
                            break; // spacing paragraphs: the empty line between paragraphs already separates them
                        // List items and code lines stay together; everything else is separated by an empty line.
                        var together = previous is HParagraph before
                                       && ((before.List is not null && paragraph.List is not null) || (IsCode(before) && IsCode(paragraph)));
                        if (sb.Length > 0)
                            sb.AppendLine();
                        if (sb.Length > 0 && !together)
                            sb.AppendLine();
                        var indent = Math.Max(0, paragraph.Format.Left ?? 0) / 1000;
                        if (paragraph.List is { } list)
                        {
                            var marker = Marker(list, numbers);
                            var start = new string(' ', list.Level * 4 + indent);
                            sb.Append(start).Append(marker)
                              .Append(text.Replace("\n", Environment.NewLine + start + Under(marker)));
                        }
                        else
                        {
                            sb.Append(new string(' ', indent)).Append(text.Replace("\n", Environment.NewLine + new string(' ', indent)));
                        }
                        previous = paragraph;
                        break;
                    }
                case HTable table:
                    // A table's caption (an HTML <caption>, an HWPX table caption) comes before it, as in the HTML output.
                    Blocks(table.Caption, sb, state, numbers);
                    if (table.Rows.Count == 0)
                        break;
                    if (sb.Length > 0)
                        sb.AppendLine().AppendLine();
                    sb.AppendJoin(Environment.NewLine, table.Rows.Select(row => string.Join('\t', row.Cells.Select(c => Cell(c, state)))));
                    previous = table;
                    break;
            }
        }
    }

    /// <summary>
    /// The number or bullet of a list item and what follows it: a tab, or the space or nothing its Word list level asks
    /// for; nothing for the paragraphs that continue an item.
    /// </summary>
    private static string Marker(HListRef list, ListNumbers numbers)
    {
        if (!list.Numbered)
            return "";
        var levels = list.Numbering.Levels;
        var suffix = levels.Count == 0 ? null : levels[Math.Min(list.Level, levels.Count - 1)].Suffix;
        return numbers.Next(list) + suffix switch
        {
            HNumberSuffix.Space => " ",
            HNumberSuffix.Nothing => "",
            _ => "\t",
        };
    }

    /// <summary>What goes under a marker on the lines after a line break: a space for each character, and its tab.</summary>
    private static string Under(string marker) => string.Concat(marker.Select(c => c == '\t' ? '\t' : ' '));

    private static bool IsCode(HParagraph paragraph) =>
        paragraph.Inlines.Count > 0 && paragraph.Inlines.All(i => i is HText { Format.Shade: HtmlReader.CodeShade });

    /// <summary>
    /// A cell's text on one line: its paragraphs separated by a space. A table nested in the cell keeps its text in
    /// reading order: its cells separated by a space and its rows by " / ", since a tab or a line break would break the
    /// outer table's row.
    /// </summary>
    private static string Cell(HCell cell, State state) => string.Join(" ", CellTexts(cell.Blocks, state));

    /// <summary>A table nested in a cell or a text box on one line: cells by a space, rows by " / ".</summary>
    private static string NestedTable(HTable table, State state) =>
        string.Join(" / ", table.Rows
            .Select(row => string.Join(" ", row.Cells.SelectMany(c => CellTexts(c.Blocks, state))))
            .Where(t => t.Length > 0));

    private static IEnumerable<string> CellTexts(List<HBlock> blocks, State state)
    {
        foreach (var block in blocks)
        {
            IEnumerable<string> texts = block switch
            {
                HParagraph p => [Inlines(p.Inlines, state).Replace('\n', ' ').Replace('\t', ' ')],
                // A table in the cell (Word, ODT and RTF nest them); Nesting.Limit bounds how deep this goes.
                HTable table => [NestedTable(table, state)],
                _ => [],
            };
            foreach (var text in texts)
            {
                if (text.Length > 0)
                    yield return text;
            }
        }
    }

    /// <summary>
    /// The text of inlines, lines separated by '\n' (the callers write the line ends), without the white space at the
    /// end unless <paramref name="trim"/> is false.
    /// </summary>
    private static string Inlines(List<HInline> inlines, State state, bool trim = true)
    {
        var sb = new StringBuilder();
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case HText text:
                    sb.Append(text.Text);
                    break;
                case HLineBreak:
                    sb.Append('\n');
                    break;
                case HTab:
                    sb.Append('\t');
                    break;
                case HField field:
                    sb.Append(field.Shown
                              ?? ListNumbers.Format(field.Kind == HFieldKind.TotalPages ? state.Pages : state.Page, field.NumberFormat ?? "DIGIT"));
                    break;
                case HLink link:
                    sb.Append(Inlines(link.Content, state));
                    break;
                case HNote note:
                    {
                        var content = new StringBuilder();
                        Blocks(note.Blocks, content, state, new ListNumbers());
                        state.Notes.Add(content.ToString().Trim().Replace(Environment.NewLine + Environment.NewLine, " "));
                        sb.Append('[').Append(state.Notes.Count).Append(']');
                        break;
                    }
                case HTextBox box:
                    {
                        // A text box is text of its own: on its own lines, apart from the paragraph it is anchored in.
                        // A table in the box keeps its text the way a table nested in a cell does (NestedTable).
                        var lines = box.Blocks.Where(b => b is HParagraph or HTable)
                            .Select(b => b is HParagraph p ? Inlines(p.Inlines, state) : NestedTable((HTable)b, state))
                            .Where(t => t.Length > 0).ToList();
                        if (lines.Count == 0)
                            break;
                        if (sb.Length > 0 && sb[^1] != '\n')
                            sb.Append('\n');
                        sb.AppendJoin('\n', lines).Append('\n');
                        break;
                    }
            }
        }
        return trim ? sb.ToString().TrimEnd() : sb.ToString();
    }
}

/// <summary>Counts list items and formats their numbers like 한글 does ("1.", "가.", "iv)", "●").</summary>
internal sealed class ListNumbers
{
    private readonly Dictionary<HNumbering, int[]> _counters = new(ReferenceEqualityComparer.Instance);

    /// <summary>The marker of the next numbered item of a list.</summary>
    public string Next(HListRef item)
    {
        if (item.Numbering.Levels.Count == 0)
            return "•";
        var level = Math.Min(item.Level, item.Numbering.Levels.Count - 1);
        var definition = item.Numbering.Levels[level];
        if (definition.Bullet)
            return definition.Text.Length > 0 ? definition.Text : "•";

        if (!_counters.TryGetValue(item.Numbering, out var counters))
            _counters[item.Numbering] = counters = new int[Math.Max(10, item.Numbering.Levels.Count)];
        counters[level] = counters[level] == 0 ? definition.Start : counters[level] + 1;
        for (var deeper = level + 1; deeper < counters.Length; deeper++)
            counters[deeper] = 0;

        var text = definition.Text;
        for (var l = Math.Min(9, item.Numbering.Levels.Count); l >= 1; l--)
        {
            var value = counters[l - 1] == 0 ? item.Numbering.Levels[l - 1].Start : counters[l - 1];
            text = text.Replace($"^{l}", Format(value, item.Numbering.Levels[l - 1].Format), StringComparison.Ordinal);
        }
        return text;
    }

    /// <summary>The counters as they are now, to go back to (<see cref="Restore"/>) before laying something out again.</summary>
    public IReadOnlyDictionary<HNumbering, int[]> Save() =>
        _counters.ToDictionary(p => p.Key, p => (int[])p.Value.Clone(), (IEqualityComparer<HNumbering>)ReferenceEqualityComparer.Instance);

    /// <summary>Puts the counters back as <see cref="Save"/> found them.</summary>
    public void Restore(IReadOnlyDictionary<HNumbering, int[]> saved)
    {
        _counters.Clear();
        foreach (var (numbering, counters) in saved)
            _counters[numbering] = (int[])counters.Clone();
    }

    /// <summary>The marker <see cref="Next"/> would give, without counting the item (to measure it ahead).</summary>
    public string Peek(HListRef item)
    {
        var saved = _counters.TryGetValue(item.Numbering, out var counters) ? (int[])counters.Clone() : null;
        var text = Next(item);
        if (saved is null)
            _counters.Remove(item.Numbering);
        else
            _counters[item.Numbering] = saved;
        return text;
    }

    /// <summary>A number in an OWPML number format.</summary>
    public static string Format(int value, string format) => format switch
    {
        "LATIN_SMALL" => Letters(value, 'a'),
        "LATIN_CAPITAL" => Letters(value, 'A'),
        "ROMAN_SMALL" => Roman(value).ToLowerInvariant(),
        "ROMAN_CAPITAL" => Roman(value),
        "HANGUL_SYLLABLE" => value is >= 1 and <= 14 ? "가나다라마바사아자차카타파하"[value - 1].ToString() : value.ToString(CultureInfo.InvariantCulture),
        "CIRCLED_DIGIT" => value is >= 1 and <= 20 ? ((char)('①' + value - 1)).ToString() : value.ToString(CultureInfo.InvariantCulture),
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    private static string Letters(int value, char first)
    {
        if (value < 1)
            return value.ToString(CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        for (; value > 0; value = (value - 1) / 26)
            sb.Insert(0, (char)(first + (value - 1) % 26));
        return sb.ToString();
    }

    private static string Roman(int value)
    {
        if (value is < 1 or > 3999)
            return value.ToString(CultureInfo.InvariantCulture);
        (int Value, string Text)[] numerals = [(1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")];
        var sb = new StringBuilder();
        foreach (var (number, text) in numerals)
            for (; value >= number; value -= number)
                sb.Append(text);
        return sb.ToString();
    }
}
