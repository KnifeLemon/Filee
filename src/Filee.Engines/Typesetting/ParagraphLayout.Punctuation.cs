// Punctuation compression in a Word paragraph's lines (Word settings w:characterSpacingControl, issues #2176, #2452):
// full-width punctuation has a blank half (after "，" and "）", before "（"), which Word takes away to make text fit.
//
// - A line that doesn't fit gives up its blanks as far as it has to: first the blank at its end (the "。" ending it stands
//   half over the line's end), then the blanks inside the line, each the same share; when all of them are used up, the
//   auto-spacing between East Asian text and letters or digits, by up to 0.3 of it. A line that fits is left alone.
// - One more character (or word) than fits stays on the line that way when closing the line up for it changes the line
//   less than leaving it out would: by no more than the room left without it, or twice that room where the line is
//   justified and the room would be spread over it. A line whose last mark only stands over the end with its blank
//   half always keeps it.
// - Two marks in a row (")，", "：（", "《“") are set close wherever they are, the blank between them half a character
//   shorter, unless the document says w:doNotUseEastAsianBreakRules ("don't compress compressible characters when using
//   the document grid"). That one sets them close only to make a line fit, like the rest.
// - Without the setting, or with doNotCompress, no punctuation is compressed. From Word 2013's layout on (compatibility
//   mode 15) the auto-spacing shrinks all the same, and so do the spaces of a justified line (#280: "约 2.2 秒" with spaces
//   of 0.19 em instead of 0.25 em, so that one more character fits).
//
// Measured on the PDFs WPS made of the reporters' documents (#2452, #1823: some 60 compressed lines); the amounts above are
// theirs. Japanese kana (compressPunctuationAndJapaneseKana) keep their width: no document to measure them on.
//
// What is blank comes from the glyphs: a mark counts when its glyph is a full character wide and one side of it is
// blank, so curly quotes from a Latin font, half-width fonts and the centred punctuation of Traditional Chinese fonts are
// left as they are. Vertical text isn't compressed.

using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Typesetting;

internal sealed partial class ParagraphLayouter
{
    /// <summary>The blank of a full-width mark that can be taken away, at most, as a share of its size.</summary>
    private const float PunctuationBlank = 0.5f;

    /// <summary>A side counts as blank from this share of the size on: on both sides, the mark is centred and stays.</summary>
    private const float BlankSide = 0.25f;

    /// <summary>The share of its auto-spacing and spaces a line can take away once its punctuation has no blanks left.</summary>
    private const float SpaceRoom = 0.3f;

    /// <summary>How much more than the room left without it a justified line is closed up for the next piece of text.</summary>
    private const float SpreadPull = 2;

    /// <summary>What Word does with full-width punctuation (HDocument.PunctuationCompression).</summary>
    public HPunctuationCompression PunctuationCompression { get; set; }

    /// <summary>Auto-spacing and the spaces of justified lines shrink to make text fit (HDocument.ShrinkSpaces).</summary>
    public bool ShrinkSpaces { get; set; }

    /// <summary>Two marks in a row are set close only to make a line fit (HDocument.LoosePunctuationPairs).</summary>
    public bool LoosePunctuationPairs { get; set; }

    /// <summary>
    /// Punctuation hangs as on PowerPoint's slides (a:pPr hangingPunct): in paragraphs of any alignment, and closing quotes and
    /// brackets too (#2337: "“滕王阁”" keeps its last quote on the line in a box 2 pt too narrow for its ink).
    /// </summary>
    public bool SlidePunctuation { get; set; }

    /// <summary>Punctuation that may hang past the end of a full line.</summary>
    private bool Hangs(char c) => LineBreaker.Hangs(c) || SlidePunctuation && c is '”' or '’' or '）' or '》' or '」' or '』' or '】' or '〉' or '〕';

    /// <summary>What the lines of a paragraph can give up to fit, per UTF-16 index of a cluster's start.</summary>
    /// <param name="Gaps">In the gap after the cluster: the blanks of the marks on either side of it.</param>
    /// <param name="Ends">After the cluster when it ends the line: its own blank.</param>
    /// <param name="Spaces">In the gap after the cluster: its share of the auto-spacing or the space, once the blanks are used up.</param>
    private sealed record Room(float[] Gaps, float[] Ends, float[] Spaces);

    /// <summary>
    /// What the lines of a Word paragraph can give up, or null when that is nothing; the marks set close wherever they are
    /// go into <paramref name="autoSpace"/> as negative spaces.
    /// </summary>
    /// <param name="advances">The clusters' advances, without auto-spacing.</param>
    private Room? CompressionRoom(ParagraphText source, List<Item> items, float[] advances, bool[] starts, bool justify, ref float[]? autoSpace)
    {
        if (!WordLineHeights || TextFlow != HTextFlow.Horizontal)
            return null;
        var text = source.Text;
        var spaces = new float[text.Length];
        var spaced = false;
        for (var i = 0; i < text.Length; i++)
        {
            var space = ShrinkSpaces && justify && text[i] == ' ' ? advances[i]
                : ShrinkSpaces || PunctuationCompression != HPunctuationCompression.None ? Math.Max(0, autoSpace?[i] ?? 0) : 0;
            spaces[i] = space * SpaceRoom;
            spaced |= spaces[i] > 0;
        }

        float[]? before = null, after = null;
        foreach (var item in PunctuationCompression == HPunctuationCompression.None ? [] : items)
        {
            if (item.Kind != ItemKind.Text || item.RightToLeft)
                continue;
            ShapedRun? run = null;
            for (var i = item.Start; i < item.End; i++)
            {
                if (!starts[i] || !(Opens(text[i]) || Closes(text[i])))
                    continue;
                run ??= Shape(text, item, item.Start, item.Length);
                var glyph = Array.IndexOf(run.Clusters, i - item.Start);
                if (glyph < 0)
                    continue;
                var (left, right) = _shaper.Sides(item.Font.Font, run.Glyphs[glyph]);
                float em = run.UnitsPerEm;
                if (run.XAdvances[glyph] < em * 0.9f || left >= em * BlankSide == right >= em * BlankSide)
                    continue;
                var size = item.Style.Size * item.Style.Scale;
                if (Opens(text[i]) && left >= em * BlankSide)
                    (before ??= new float[text.Length])[i] = Math.Min(PunctuationBlank, left / em) * size;
                else if (Closes(text[i]) && right >= em * BlankSide)
                    (after ??= new float[text.Length])[i] = Math.Min(PunctuationBlank, right / em) * size;
            }
        }

        if (before is null && after is null)
            return spaced ? new Room(new float[text.Length], new float[text.Length], spaces) : null;

        var gaps = new float[text.Length];
        after ??= new float[text.Length];
        before ??= new float[text.Length];
        var previous = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (!starts[i])
                continue;
            if (previous >= 0)
            {
                gaps[previous] = after[previous] + before[i];
                // Two marks in a row: the blank between them, or the second's when both open.
                var close = after[previous] > 0 && (Closes(text[i]) || Opens(text[i])) ? after[previous]
                    : Opens(text[previous]) && Opens(text[i]) ? before[i] : 0;
                if (close > 0 && !LoosePunctuationPairs)
                {
                    (autoSpace ??= new float[text.Length])[previous] = -close;
                    gaps[previous] -= close;
                }
            }
            previous = i;
        }
        return new Room(gaps, after, spaces);
    }

    /// <summary>Full-width marks whose blank half is after them.</summary>
    private static bool Closes(char c) => c is '、' or '。' or '，' or '．' or '：' or '；' or '！' or '？' or '）' or '〕' or '］' or '｝' or '〉'
        or '》' or '」' or '』' or '】' or '〗' or '”' or '’';

    /// <summary>Full-width marks whose blank half is before them.</summary>
    private static bool Opens(char c) => c is '（' or '〔' or '［' or '｛' or '〈' or '《' or '「' or '『' or '【' or '〖' or '“' or '‘';

    /// <summary>
    /// Where a line that overflows at <paramref name="overflow"/> ends when it is closed up for the piece of text up to its
    /// next break (see the notes at the top); null when that piece goes to the next line.
    /// </summary>
    /// <param name="lastBreak">The last break before the overflow, or -1.</param>
    /// <param name="x">Where the text before the overflowing cluster ends.</param>
    /// <param name="left">The room left on the line when it ends at the last break.</param>
    /// <param name="give">What the gaps before the overflowing cluster can give up.</param>
    /// <param name="hang">A comma or full stop ending the piece may hang past the line's end instead (Word w:overflowPunct).</param>
    private static (int End, bool Forced)? Pulled(string text, LineBreak[] breaks, float[] advances, bool[] starts, int lastBreak, int overflow,
        float x, float available, float left, bool spread, float[]? autoSpace, Room room, float give, Func<char, bool>? hang)
    {
        var most = lastBreak > 0 ? left * (spread ? SpreadPull : 1) : float.MaxValue;
        var (need, given, before, last) = (0f, 0f, (Need: 0f, Given: 0f), overflow);
        for (var i = overflow; ; i++)
        {
            if (i > overflow && breaks[i] != LineBreak.None)
            {
                var fits = Fits(need, given) || hang is not null && last > overflow && hang(text[last]) && Fits(before.Need, before.Given);
                return fits ? (i, breaks[i] == LineBreak.Mandatory) : null;
            }
            if (!starts[i])
                continue;
            if (KindOf(text[i]) == ItemKind.Tab)
                return null;
            x += advances[i];
            if (IsSpace(text[i]))
            {
                give += room.Gaps[i] + room.Spaces[i];
                continue;
            }
            (before, last) = ((need, given), i);
            (need, given) = (x - (autoSpace?[i] ?? 0) - room.Ends[i] - available, give);
            give += room.Gaps[i] + room.Spaces[i];
        }

        bool Fits(float over, float room) => over <= Epsilon || over <= Math.Min(room, most) + Epsilon;
    }

    /// <summary>
    /// Takes <paramref name="over"/> out of the gaps of a line's clusters, up to the one ending the line: the same share of
    /// each punctuation blank, then of each auto-spacing.
    /// </summary>
    /// <returns>What doesn't go.</returns>
    private static float Compress(Room room, List<int> clusters, int start, float[] gaps, float over)
    {
        foreach (var from in (float[][])[room.Gaps, room.Spaces])
        {
            var sum = 0f;
            for (var k = 0; k + 1 < clusters.Count; k++)
                sum += from[clusters[k]];
            if (sum <= 0 || over <= 0)
                continue;
            var share = Math.Min(1, over / sum);
            for (var k = 0; k + 1 < clusters.Count; k++)
                gaps[clusters[k] - start] -= from[clusters[k]] * share;
            over -= sum * share;
        }
        return over;
    }
}
