// Text of scripts that need shaping (Arabic, Hebrew, the Indic scripts, Thai, ...) for PdfDocumentReader.
//
// A PDF holds glyphs, not characters: a shaped cluster (a conjunct, a vowel sign drawn before its consonant, a letter
// with its marks) is one or several glyphs whose ToUnicode entries can't say the cluster's characters, and the glyphs of
// right-to-left text are drawn left to right. So:
//  * /ActualText of marked content (LibreOffice writes it for every cluster whose glyphs don't map one to one) replaces
//    the glyphs it covers, on every page.
//  * On a page with such text, words are built from the glyphs in content-stream order, not by their positions:
//    combining marks sit on or before their letter (zero width, overlapping), so sorting by position mixes them up, and
//    rhwp's PDFs (made by Filee before it routed these documents to LibreOffice) place them anywhere. Marks join the
//    letter before them in the stream; a vowel sign that is drawn before its consonant in the stream (Word's PDFs)
//    joins the consonant after it.
//    Nastaleeq draws the letters of a word at different heights: they go back to their line first (OnTheirLines).
//    Pieces that touch on a line join again unless a space glyph that draws nothing belongs to their boundary.
//  * A right-to-left word is read from right to left (its clusters by position), with numbers and Latin words in it
//    kept left to right; the words of a right-to-left line likewise (Runs), and such a paragraph is marked right to left.
//    Punctuation at the edges of those numbers and Latin words goes to the side the text around them puts it on
//    (MoveEdgeNeutrals: ")1(" → "(1)"); a matched trailing group in a Latin run keeps its own direction.
//  * An engine without right-to-left layout (rhwp) draws such text left to right in reading order, its letters unjoined.
//    Read from the right it would come out backwards, so the words themselves tell: letters that only end a word
//    standing first, and short common words backwards (ReadsBackwards), make the page read from the left.
// Not recovered: PDFs that draw a cluster as one glyph whose ToUnicode entry is wrong and give no ActualText.

using System.Globalization;
using System.Text;
using Filee.Engines.Infrastructure;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace Filee.Engines.Pdf;

internal sealed partial class PdfDocumentReader
{
    /// <summary>
    /// A word of a page before it gets its position relative to the crop box and its formatting.
    /// <paramref name="DrawnForward"/>: the page draws right-to-left text left to right in reading order.
    /// </summary>
    private sealed record PageWord(string Text, PdfRectangle Box, IReadOnlyList<Letter> Letters, Letter Lead, bool DrawnForward = false);

    /// <summary>An ActualText that covers more glyphs or lines than this is a label for a passage, not a cluster's text.</summary>
    private const int MaxActualTextLetters = 64;

    // ───────────────────────── ActualText ─────────────────────────

    /// <summary>
    /// The page's letters in content-stream order, the glyphs of each /ActualText span replaced by one letter with its
    /// text (over their joint box). Glyphs that stand for no text keep their place with an empty value (words still
    /// span them): control characters, and the dotted circles an engine draws before marks it can't attach (rhwp maps
    /// them to U+0002 or to a vowel sign, and draws them wider than any mark).
    /// </summary>
    private static List<Letter> ContentLetters(Page page)
    {
        var spans = ActualTextSpans(page);
        var letters = page.Letters;
        var result = new List<Letter>(letters.Count);
        var done = new HashSet<MarkedContentElement>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < letters.Count; i++)
        {
            var letter = letters[i];
            if (spans is not null && spans.TryGetValue(letter, out var span))
            {
                if (done.Add(span.Element) && span.Text.Length > 0)
                    result.Add(Merged(span.Text, span.Letters));
                continue;
            }
            var value = letter.Value;
            var beforeMark = i + 1 < letters.Count && IsMark(letters[i + 1].Value) && OnSameBaseline(letter, letters[i + 1]);
            if ((value.Length > 0 && value.All(char.IsControl))
                || (beforeMark && (value == "◌" || (IsMark(value) && Math.Abs(letter.Width) >= 0.5 * Math.Max(1, LetterSize(letter))))))
            {
                result.Add(Blank(letter));
                continue;
            }
            result.Add(letter);
        }
        return result;
    }

    /// <summary>The glyph's place without its text.</summary>
    private static Letter Blank(Letter letter) =>
        new(string.Empty, letter.BoundingBox, letter.BoundingBox, letter.StartBaseLine, letter.EndBaseLine, letter.Width, letter.FontSize,
            letter.FontDetails, letter.RenderingMode, letter.StrokeColor, letter.FillColor, letter.PointSize, letter.TextSequence);

    /// <summary>Letters covered by an ActualText span (the outermost one) → the span; null when the page has none.</summary>
    private static Dictionary<Letter, (MarkedContentElement Element, string Text, List<Letter> Letters)>? ActualTextSpans(Page page)
    {
        IReadOnlyList<MarkedContentElement> marked;
        try
        {
            marked = page.GetMarkedContents();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NullReferenceException)
        {
            return null; // broken marked content: the glyphs are read as they are
        }
        Dictionary<Letter, (MarkedContentElement, string, List<Letter>)>? spans = null;
        void Walk(IEnumerable<MarkedContentElement> elements, int depth)
        {
            foreach (var element in elements)
            {
                if (element.ActualText is { } text)
                {
                    var letters = new List<Letter>();
                    Collect(element, letters, 0);
                    if (letters.Count > 0 && letters.Count <= MaxActualTextLetters && OnOneLine(letters, ComplexScripts.Direction(text) < 0))
                    {
                        spans ??= new Dictionary<Letter, (MarkedContentElement, string, List<Letter>)>(ReferenceEqualityComparer.Instance);
                        // A space stays a space (a word boundary); other text loses the spaces around it.
                        var clean = text.Replace("\0", "", StringComparison.Ordinal);
                        clean = string.IsNullOrWhiteSpace(clean) ? (clean.Length > 0 ? " " : "") : clean.Trim();
                        foreach (var letter in letters)
                            spans.TryAdd(letter, (element, clean, letters));
                        continue;
                    }
                }
                if (depth < 32)
                    Walk(element.Children, depth + 1);
            }
        }
        Walk(marked, 0);
        return spans;

        static void Collect(MarkedContentElement element, List<Letter> letters, int depth)
        {
            letters.AddRange(element.Letters);
            if (depth < 32)
                foreach (var child in element.Children)
                    Collect(child, letters, depth + 1);
        }

        // Dots and marks without a width may be drawn far off the line: Nastaleeq places them up to 1.6 em above it.
        static bool OnOneLine(List<Letter> letters, bool rightToLeft)
        {
            var line = rightToLeft ? Base(letters) : letters[0];
            var size = Math.Max(1, letters.Max(LetterSize));
            return letters.All(l => Math.Abs(l.StartBaseLine.Y - line.StartBaseLine.Y) <= (rightToLeft && l.Width == 0 && line.Width != 0 ? 2 : 0.5) * size);
        }
    }

    /// <summary>The letter the others sit on: the first with a width, which dots and marks do not have.</summary>
    private static Letter Base(List<Letter> letters) => letters.Find(l => l.Width != 0) ?? letters[0];

    /// <summary>One letter standing for <paramref name="letters"/>: their joint box, the font and colour of the first.</summary>
    private static Letter Merged(string text, List<Letter> letters)
    {
        var first = letters[0];
        var box = new PdfRectangle(letters.Min(l => l.BoundingBox.Left), letters.Min(l => l.BoundingBox.Bottom),
            letters.Max(l => l.BoundingBox.Right), letters.Max(l => l.BoundingBox.Top));
        var y = (ComplexScripts.Direction(text) < 0 ? Base(letters) : first).StartBaseLine.Y;
        var start = new PdfPoint(letters.Min(l => Math.Min(l.StartBaseLine.X, l.EndBaseLine.X)), y);
        var end = new PdfPoint(letters.Max(l => Math.Max(l.StartBaseLine.X, l.EndBaseLine.X)), y);
        return new Letter(text, box, box, start, end, end.X - start.X, first.FontSize, first.FontDetails, first.RenderingMode,
            first.StrokeColor, first.FillColor, first.PointSize, first.TextSequence);
    }

    private static double LetterSize(Letter letter) => letter.PointSize > 0 ? letter.PointSize : letter.FontSize;

    // ───────────────────────── Words in content order ─────────────────────────

    /// <summary>A letter with the marks that belong to it.</summary>
    private sealed class Cluster(Letter lead)
    {
        public Letter Lead { get; } = lead;
        public List<Letter> Letters { get; } = [lead];
        public StringBuilder Text { get; } = new(lead.Value);
        public double Size { get; } = Math.Max(1, LetterSize(lead));
        public double Start => Lead.StartBaseLine.X;
        public double End { get; private set; } = lead.EndBaseLine.X;
        public double Center => (Lead.StartBaseLine.X + Lead.EndBaseLine.X) / 2;
        public double Baseline => Lead.StartBaseLine.Y;
        public bool IsSpace => string.IsNullOrWhiteSpace(Lead.Value);

        public void Add(Letter mark)
        {
            Letters.Add(mark);
            Text.Append(mark.Value);
            End = Math.Max(End, mark.EndBaseLine.X);
        }
    }

    /// <summary>True if any of <paramref name="letters"/> is of a script that needs shaping.</summary>
    private static bool HasComplexText(List<Letter> letters) => letters.Any(l => ComplexScripts.Contains(l.Value));

    /// <summary>
    /// <paramref name="letters"/> with the raised ones of words in Arabic script set down on their line. In Nastaleeq a word
    /// slopes down to the line, so its first letters are drawn above it. The last letter of a word, its leftmost, sits on
    /// the line; the others are the letters drawn right behind it, closer than a space. Marks go with their letter.
    /// </summary>
    private static List<Letter> OnTheirLines(List<Letter> letters)
    {
        var result = new List<Letter>(letters.Count);
        Letter? previous = null; // the word's letter before this one in the stream, drawn to the left of it
        double line = 0, raised = 0;
        for (var i = 0; i < letters.Count; i++)
        {
            var letter = letters[i];
            if (letter.Width != 0)
            {
                var size = Math.Max(1, LetterSize(letter));
                var (x, y) = (letter.StartBaseLine.X, letter.StartBaseLine.Y);
                if (previous is null || Math.Abs(LetterSize(previous) - LetterSize(letter)) > 0.1
                    || x < previous.StartBaseLine.X - 0.1 * size || x > previous.EndBaseLine.X + 0.1 * size
                    || Math.Abs(y - previous.StartBaseLine.Y) > 0.8 * size || (raised == 0 && y - line > 0.3 * size && StartsLabel(previous, i)))
                    line = y;
                raised = y - line > 0.05 * size ? y - line : 0; // less is rounding, not a slope
                previous = letter;
                if (!IsArabic(letter.Value))
                    (previous, raised) = (null, 0);
            }
            var moves = letter.Width != 0 || (IsMark(letter.Value) && IsArabic(letter.Value) && previous is not null && OnSameBaseline(previous, letter));
            result.Add(raised > 0 && moves ? Lowered(letter, raised) : letter);
        }
        return result;

        // A label that starts above the end of another one, not a word that slopes: its ink is all above that letter, or
        // there is a gap before it, or its next letter is as high. A letter that joins the one before it mostly draws up to
        // its start; some of Gulzar's do not, so words with wide letter spacing can still split.
        bool StartsLabel(Letter before, int i) => letters[i].BoundingBox.Bottom > before.BoundingBox.Top
            || (letters[i].BoundingBox.Left > letters[i].StartBaseLine.X
                && letters[i].BoundingBox.Left > before.BoundingBox.Right + 0.01 * LetterSize(before))
            || (letters.Skip(i + 1).FirstOrDefault(l => l.Width != 0) is { } next && IsArabic(next.Value)
                && Math.Abs(next.StartBaseLine.Y - letters[i].StartBaseLine.Y) < 0.01);
    }

    private static bool IsArabic(string text) => text.Any(c => !char.IsDigit(c) && ComplexScripts.ScriptOf(c) == "Arabic");

    private static Letter Lowered(Letter letter, double by) =>
        new(letter.Value, letter.BoundingBox, letter.GlyphRectangleLoose, new PdfPoint(letter.StartBaseLine.X, letter.StartBaseLine.Y - by),
            new PdfPoint(letter.EndBaseLine.X, letter.EndBaseLine.Y - by), letter.Width, letter.FontSize, letter.FontDetails, letter.RenderingMode,
            letter.StrokeColor, letter.FillColor, letter.PointSize, letter.TextSequence);

    /// <summary>
    /// The words of a page with text that needs shaping, from its letters in content-stream order (see the top of this
    /// file): marks joined to their letters, words split at spaces, line changes and gaps, and pieces that touch on
    /// a line (a full stop drawn by another text run) joined again unless a space marks their boundary.
    /// </summary>
    private static List<PageWord> ComplexWords(List<Letter> letters)
    {
        var drawn = letters.Where(l => l.TextOrientation == TextOrientation.Horizontal).ToList();
        var horizontal = OnTheirLines(drawn);
        var sloped = !horizontal.SequenceEqual(drawn); // compares references: true when a letter was moved

        // Letters → clusters.
        var clusters = new List<Cluster>();
        Letter? pendingPreBase = null;
        for (var i = 0; i < horizontal.Count; i++)
        {
            var letter = horizontal[i];
            if (letter.Value.Length == 0)
            {
                // A glyph without text (a dotted circle): part of the word it is drawn in.
                if (clusters.Count > 0 && !clusters[^1].IsSpace && OnSameBaseline(clusters[^1].Lead, letter))
                    clusters[^1].Add(letter);
                continue;
            }
            if (IsMark(letter.Value))
            {
                // Drawn before the letter that follows it (Word's PDFs keep the visual order of a vowel sign written
                // before its consonant): it belongs to that letter.
                if (IsPreBase(letter.Value) && i + 1 < horizontal.Count && !IsMark(horizontal[i + 1].Value)
                    && OnSameBaseline(letter, horizontal[i + 1]) && horizontal[i + 1].StartBaseLine.X >= letter.EndBaseLine.X - 0.15 * Math.Max(1, LetterSize(letter)))
                {
                    pendingPreBase = letter;
                    continue;
                }
                if (clusters.Count > 0 && OnSameBaseline(clusters[^1].Lead, letter) && !clusters[^1].IsSpace)
                {
                    clusters[^1].Add(letter);
                    continue;
                }
            }
            var cluster = new Cluster(letter);
            if (pendingPreBase is not null)
            {
                cluster.Add(pendingPreBase);
                pendingPreBase = null;
            }
            clusters.Add(cluster);
        }

        // Clusters → words, in stream order.
        var words = new List<List<Cluster>>();
        List<Cluster>? current = null;
        foreach (var cluster in clusters)
        {
            if (cluster.IsSpace)
            {
                current = null;
                continue;
            }
            if (current is not null)
            {
                var previous = current[^1];
                var size = Math.Min(cluster.Size, previous.Size);
                if (!OnSameBaseline(previous.Lead, cluster.Lead) || cluster.Start > previous.End + 0.25 * size || cluster.Start < previous.Start - 0.1 * size)
                    current = null;
            }
            if (current is null)
                words.Add(current = []);
            current.Add(cluster);
        }

        // Pieces of one word drawn apart in the stream (a run per direction, a full stop in another font) join again
        // where they touch, unless a space glyph that draws nothing stands between them, even one without a width.
        var rows = new List<(List<List<Cluster>> Words, List<Cluster> Spaces)>();
        foreach (var word in words)
        {
            var row = rows.FindIndex(r => OnSameBaseline(r.Words[0][0].Lead, word[0].Lead));
            if (row < 0)
                rows.Add(([word], []));
            else
                rows[row].Words.Add(word);
        }
        foreach (var space in clusters.Where(c => c.IsSpace && !DrawsInk(c.Lead)))
        {
            var row = rows.FindIndex(r => OnSameBaseline(r.Words[0][0].Lead, space.Lead));
            if (row >= 0)
                rows[row].Spaces.Add(space);
        }

        var result = new List<List<Cluster>>(words.Count);
        var touching = new List<List<Cluster>>(words.Count); // the words as if no space stood between touching ones
        foreach (var (row, spaces) in rows)
        {
            row.Sort((a, b) => a.Min(c => c.Start).CompareTo(b.Min(c => c.Start)));
            // Without the marks: a wide one would move the boundary.
            var edges = row.Select(word => (Left: word.Min(c => c.Start), Right: word.Max(c => c.Lead.EndBaseLine.X))).ToList();
            // How far right the pieces up to each one reach: with it a space only looks at the boundaries near it.
            var reach = new double[row.Count];
            for (var w = 0; w < row.Count; w++)
                reach[w] = w == 0 ? edges[0].Right : Math.Max(reach[w - 1], edges[w].Right);
            var rowRight = reach[^1];
            var near = 0.1 * row.Max(word => word.Max(c => c.Size)); // no boundary's Touching is more
            var separated = new bool[row.Count];
            foreach (var space in spaces)
            {
                if (space.Center <= edges[0].Left || space.Center >= rowRight)
                    continue; // at the end of the line, between no two pieces
                // Nastaleeq overhangs can put a space near two boundaries: it belongs to the nearer one. One drawn
                // under a sign with a gap beside it (Word does that under a full stop) stands for that gap.
                var nearest = 0;
                var distance = (Outside: double.PositiveInfinity, Middle: 0.0);
                var first = Array.BinarySearch(reach, space.Center - near);
                if (first < 0)
                    first = ~first;
                while (first > 0 && reach[first - 1] >= space.Center - near)
                    first--;
                for (var w = Math.Max(1, first); w < row.Count && edges[w - 1].Left <= space.Center + near; w++)
                {
                    var right = edges[w - 1].Right;
                    var left = edges[w].Left;
                    var outside = Math.Max(0, Math.Max(Math.Min(left, right) - space.Center, space.Center - Math.Max(left, right)));
                    if (outside > Touching(w))
                        continue;
                    var offset = (outside, Math.Abs(space.Center - (left + right) / 2));
                    if (offset.CompareTo(distance) < 0)
                        (nearest, distance) = (w, offset);
                }
                if (nearest > 0 && !(UnderSign(nearest - 1) && Gap(nearest - 1)) && !(UnderSign(nearest) && Gap(nearest + 1)))
                    separated[nearest] = true;

                bool UnderSign(int piece) => !row[piece].Any(c => c.Text.ToString().Any(char.IsLetterOrDigit))
                    && edges[piece].Left >= space.Start - 0.02 * space.Size && edges[piece].Right <= space.End + 0.02 * space.Size;
            }

            double Touching(int w) => 0.1 * Math.Min(row[w - 1][^1].Size, row[w][0].Size);
            bool Gap(int w) => w == 0 || w == row.Count || edges[w].Left - edges[w - 1].Right >= Touching(w);

            result.AddRange(Joined(row, separated));
            touching.AddRange(Joined(row, new bool[row.Count]));
        }
        // Short words that a space sets free would mislead ReadsBackwards: رد reads در from the other side.
        // Letters that slope are shaped, so the page's Arabic script is not drawn in reading order.
        bool IsShaped(List<Cluster> word) => sloped && word.Any(c => IsArabic(c.Lead.Value));
        var drawnForward = ReadsBackwards(touching.Where(word => !IsShaped(word)).Select(word => Word(word, drawnForward: false)).ToList());
        return result.Select(word => Word(word, drawnForward && !IsShaped(word))).ToList();
    }

    /// <summary>The pieces of a row, from the left, with those that touch joined unless they are <paramref name="separated"/> from the one before.</summary>
    private static List<List<Cluster>> Joined(List<List<Cluster>> row, bool[] separated)
    {
        var result = new List<List<Cluster>>(row.Count);
        var right = 0.0;
        for (var w = 0; w < row.Count; w++)
        {
            if (w > 0 && !separated[w]
                && row[w].Min(c => c.Start) - right < 0.1 * Math.Min(result[^1][^1].Size, row[w][0].Size))
            {
                result[^1].AddRange(row[w]);
                right = Math.Max(right, row[w].Max(c => c.End));
                continue;
            }
            result.Add([.. row[w]]);
            right = row[w].Max(c => c.End);
        }
        return result;
    }

    /// <summary>
    /// Whether a glyph named a space draws something: Word names glyphs without a character of their own (a joining
    /// stroke, a hamza or vowel sign) U+0020, also inside a word. A real space has no height; one whose box is not
    /// its own (a font without glyph boxes, ActualText) tells nothing.
    /// </summary>
    private static bool DrawsInk(Letter space) =>
        space.BoundingBox.Height > 0 && space.BoundingBox.Height < space.GlyphRectangleLoose.Height;

    /// <summary>A word of clusters: its characters in logical order and its box.</summary>
    private static PageWord Word(List<Cluster> clusters, bool drawnForward)
    {
        var rtl = !drawnForward && ComplexScripts.Direction(string.Concat(clusters.Select(c => c.Text.ToString()))) < 0;
        IEnumerable<Cluster> ordered = rtl
            ? LogicalOrder(clusters.OrderByDescending(c => c.Center).ToList(), c => ComplexScripts.Direction(c.Text.ToString()), rightToLeft: true)
            : clusters.OrderBy(c => c.Start);
        var text = string.Concat(ordered.Select(c => c.Text.ToString()));
        var letters = clusters.SelectMany(c => c.Letters).ToList();
        var box = new PdfRectangle(letters.Min(l => l.BoundingBox.Left), letters.Min(l => l.BoundingBox.Bottom),
            letters.Max(l => l.BoundingBox.Right), letters.Max(l => l.BoundingBox.Top));
        return new PageWord(text, box, letters, clusters.OrderBy(c => c.Start).First().Lead, drawnForward);
    }

    /// <summary>Letters that only ever end a word: Arabic ة and ى, Urdu ے and ں, the final forms of Hebrew.</summary>
    private const string WordEndLetters = "ةىےںךםןףץ";

    /// <summary>Short words common in Arabic, Persian and Urdu, and how each reads backwards.</summary>
    private static readonly HashSet<string> CommonWords = ["في", "من", "على", "إلى", "عن", "أن", "در", "از", "به", "که", "را", "با", "این", "تھا"];
    private static readonly HashSet<string> CommonWordsBackwards = [.. CommonWords.Select(w => new string([.. w.Reverse()]))];

    /// <summary>Letters of Urdu that Arabic and Persian do not use.</summary>
    private const string UrduLetters = "ٹڈڑںےہھ";
    /// <summary>Words that are another common word backwards, one in Urdu and one in Persian or Arabic.</summary>
    private static readonly HashSet<string> BothWayWords = ["اب", "با", "نیا", "این", "رد", "در", "نم", "من"];

    /// <summary>
    /// Whether the right-to-left words of a page, read from the right, come out backwards: there is more that only fits
    /// the other way round (a word starting with a letter that ends words, a common word backwards) than fits this way.
    /// </summary>
    private static bool ReadsBackwards(List<PageWord> words)
    {
        // On a page with Urdu letters, a word like اب can read as a Persian word from the other side.
        var hasUrdu = words.Any(word => CleanText(word.Text).AsSpan().IndexOfAny(UrduLetters) >= 0);
        int backwards = 0, forwards = 0;
        foreach (var word in words)
        {
            var text = new string([.. CleanText(word.Text).Where(char.IsLetter)]);
            if (text.Length < 2 || ComplexScripts.Direction(text) >= 0 || (hasUrdu && BothWayWords.Contains(text)))
                continue;
            if (WordEndLetters.Contains(text[0]) || CommonWordsBackwards.Contains(text))
                backwards++;
            if (WordEndLetters.Contains(text[^1]) || text.StartsWith("ال", StringComparison.Ordinal) || CommonWords.Contains(text)
                || text == "کام") // common in Urdu; not counted backwards, ماک is a word too
                forwards++;
        }
        return backwards > forwards;
    }

    private static bool OnSameBaseline(Letter a, Letter b) =>
        Math.Abs(a.StartBaseLine.Y - b.StartBaseLine.Y) <= 0.3 * Math.Max(1, Math.Min(LetterSize(a), LetterSize(b)));

    /// <summary>Combining marks only (vowel signs, viramas, nuktas, Arabic harakat, Thai tone marks, joiners).</summary>
    private static bool IsMark(string value) =>
        value.Length > 0 && value.All(c => c is '\u200C' or '\u200D'
            || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);

    /// <summary>Vowel signs written after their consonant but drawn before it.</summary>
    private static bool IsPreBase(string value) => value.Length == 1 && value[0] is '\u093F' or '\u094E' or '\u09BF' or '\u09C7' or '\u09C8'
        or '\u0A3F' or '\u0ABF' or '\u0B47' or '\u0BC6' or '\u0BC7' or '\u0BC8' or '\u0D46' or '\u0D47' or '\u0D48' or '\u0DD9' or '\u0DDA'
        or '\u0DDB' or '\u1031' or '\u17C1' or '\u17C2' or '\u17C3';

    // ───────────────────────── Direction ─────────────────────────

    /// <summary>
    /// Items read in their visual order (left to right, or right to left for <paramref name="rightToLeft"/>) put in
    /// logical order: runs of the other direction (Latin words and numbers in Arabic text, Arabic words in English text)
    /// are turned around, also over neutral items between them ("10, 20").
    /// </summary>
    private static List<T> LogicalOrder<T>(List<T> visual, Func<T, int> direction, bool rightToLeft)
    {
        var other = rightToLeft ? 1 : -1;
        var result = new List<T>(visual);
        for (var i = 0; i < result.Count;)
        {
            if (direction(result[i]) != other)
            {
                i++;
                continue;
            }
            var end = i;
            for (var j = i + 1; j < result.Count; j++)
            {
                var d = direction(result[j]);
                if (d == other)
                    end = j;
                else if (d != 0)
                    break;
            }
            result.Reverse(i, end - i + 1);
            i = end + 1;
        }
        return result;
    }
}
