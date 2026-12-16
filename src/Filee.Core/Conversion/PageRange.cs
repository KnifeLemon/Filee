// Parses user page selections such as "1-3, 5, 8-" into zero-based page indices.

namespace Filee.Core.Conversion;

/// <summary>Page range parsing.</summary>
public static class PageRange
{
    /// <summary>
    /// Parses a 1-based page range expression. Empty or whitespace means every page.
    /// Supported forms: <c>"3"</c>, <c>"2-5"</c>, <c>"7-"</c> (to the end), <c>"-4"</c> (from the start), comma separated,
    /// and the words <c>odd</c> and <c>even</c> (alone: those pages of the document; after a span, <c>"1-10 odd"</c>: of the span)
    /// and <c>reverse</c> (see <see cref="Ordered"/>).
    /// Invalid parts are ignored; out-of-range pages are clamped away.
    /// </summary>
    /// <returns>Sorted, distinct zero-based page indices.</returns>
    public static IReadOnlyList<int> Parse(string? expression, int pageCount) => Select(expression, pageCount, out _);

    /// <summary>
    /// <see cref="Parse"/>, in the order the pages go into one document: last page first when the range says
    /// <c>reverse</c> (#2298). For outputs that are one document (a PDF, sheets, slides), not files named by page.
    /// </summary>
    public static IReadOnlyList<int> Ordered(string? expression, int pageCount)
    {
        var pages = Select(expression, pageCount, out var reverse);
        return reverse ? [.. pages.Reverse()] : pages;
    }

    /// <summary>
    /// Whether the range uses <c>odd</c>, <c>even</c> or <c>reverse</c>, which a Filee before 2.7.0 reads as every page.
    /// </summary>
    public static bool UsesWords(string? expression) =>
        !string.IsNullOrEmpty(expression) && Words.IsMatch(expression);

    /// <summary>The words a range takes besides numbers, the same in every language (#2298).</summary>
    public const string Odd = "odd", Even = "even", Reverse = "reverse";

    private static readonly System.Text.RegularExpressions.Regex Words = new(@"\p{L}+", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The words of one comma-separated part: false when one isn't odd, even or reverse.</summary>
    private static bool ReadWords(string part, out bool odd, out bool even, out bool reverse, out string rest)
    {
        odd = even = reverse = false;
        foreach (System.Text.RegularExpressions.Match word in Words.Matches(part))
        {
            switch (word.Value.ToLowerInvariant())
            {
                case Odd: odd = true; break;
                case Even: even = true; break;
                case Reverse: reverse = true; break;
                default: rest = part; return false;
            }
        }
        rest = Words.Replace(part, "").Trim();
        return true;
    }

    private static IReadOnlyList<int> Select(string? expression, int pageCount, out bool reverse)
    {
        reverse = false;
        if (pageCount <= 0)
            return [];
        if (string.IsNullOrWhiteSpace(expression))
            return Enumerable.Range(0, pageCount).ToList();

        reverse = IsReversed(expression);
        var pages = new SortedSet<int>();
        foreach (var span in Spans(expression, pageCount))
            pages.UnionWith(span.Pages());

        return pages.Count == 0 ? Enumerable.Range(0, pageCount).ToList() : pages.ToList();
    }

    /// <summary>
    /// The pages of each part of the expression between commas, in the order typed, read as <see cref="Parse"/> reads
    /// them (a reversed span counts up, pages past the end are clamped away, invalid parts are ignored): a page may be in
    /// two parts. A part with no page in the PDF is left out; when no part has one, or the expression is empty, the
    /// result is one part of every page. Split PDF "one file per range" (#1832) makes a file of each.
    /// </summary>
    /// <returns>
    /// Zero-based page indices, ascending within each part; descending when the range says <c>reverse</c>, which turns
    /// every part, as it turns the one document of <see cref="Ordered"/>.
    /// </returns>
    public static IReadOnlyList<IReadOnlyList<int>> Parts(string? expression, int pageCount)
    {
        if (pageCount <= 0)
            return [];
        var blank = string.IsNullOrWhiteSpace(expression);
        List<IReadOnlyList<int>> parts = blank ? [] : [.. Spans(expression!, pageCount).Select(span => span.Pages())];
        if (parts.Count == 0)
            parts = [[.. Enumerable.Range(0, pageCount)]];
        return !blank && IsReversed(expression!) ? [.. parts.Select(part => (IReadOnlyList<int>)[.. part.Reverse()])] : parts;
    }

    // Normalized here because a preset keeps the range as typed, and Check accepts other digits, dashes and commas.
    private static string[] Split(string expression) =>
        Normalize(expression).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IsReversed(string expression) =>
        Split(expression).Any(part => ReadWords(part, out _, out _, out var reverse, out _) && reverse);

    /// <summary>Pages <see cref="First"/> to <see cref="Last"/> (zero-based), every one or every second one.</summary>
    private readonly record struct Span(int First, int Last, int Step)
    {
        public IReadOnlyList<int> Pages()
        {
            var (first, step) = (First, Step);
            return [.. Enumerable.Range(0, (Last - First) / Step + 1).Select(i => first + i * step)];
        }
    }

    /// <summary>
    /// Each part of the expression that has a page in the PDF, in the order typed: what <see cref="Parse"/> and
    /// <see cref="Parts"/> read, without listing a page.
    /// </summary>
    private static IEnumerable<Span> Spans(string expression, int pageCount)
    {
        foreach (var part in Split(expression))
        {
            if (!ReadWords(part, out var odd, out var even, out _, out var raw))
                continue;
            var dash = raw.IndexOf('-');
            int start, end;
            if (raw.Length == 0)
            {
                // "odd" or "even" alone: those pages of the whole document; "reverse" alone picks nothing
                if (odd == even)
                    continue;
                (start, end) = (1, pageCount);
            }
            else if (dash < 0)
            {
                if (!int.TryParse(raw, out start))
                    continue;
                end = start;
            }
            else
            {
                var left = raw[..dash].Trim();
                var right = raw[(dash + 1)..].Trim();
                start = left.Length == 0 ? 1 : int.TryParse(left, out var l) ? l : -1;
                end = right.Length == 0 ? pageCount : int.TryParse(right, out var r) ? r : -1;
                if (start < 0 || end < 0)
                    continue;
            }

            if (start > end)
                (start, end) = (end, start);
            var first = Math.Max(1, start);
            var last = Math.Min(pageCount, end);
            // "1-10 odd": only the odd pages of the span (both words: every page of it)
            var step = odd == even ? 1 : 2;
            if (step == 2 && (first % 2 == 1) != odd)
                first++;
            if (first <= last)
                yield return new(first - 1, last - 1, step);
        }
    }

    /// <summary>
    /// Checks a range typed by hand (the "Choose pages" window, <c>filee convert --pages</c>), which
    /// <see cref="Parse"/> would quietly make the best of: every part must be a page number or a span of them, from 1,
    /// and none past the last page when <paramref name="pageCount"/> is known. What a keyboard in another language
    /// types is read too: other digits (Devanagari, Arabic-Indic, Thai, full-width), en, em and full-width dashes,
    /// full-width, ideographic and Arabic commas. <c>odd</c>, <c>even</c> and <c>reverse</c> are read in any letter case,
    /// in every UI language; any other word is invalid. Empty means every page.
    /// </summary>
    public static PageRangeCheck Check(string? expression, int? pageCount)
    {
        var text = Normalize(expression ?? "").Trim();
        if (text.Length == 0)
            return new(PageRangeProblem.None, "", pageCount);

        var last = 0;
        foreach (var piece in text.Split(','))
        {
            if (!ReadWords(piece.Trim(), out _, out _, out _, out var part))
                return new(PageRangeProblem.Invalid, text, null);
            if (part.Length == 0)
                continue;
            var dash = part.IndexOf('-');
            var left = dash < 0 ? part : part[..dash].Trim();
            var right = dash < 0 ? part : part[(dash + 1)..].Trim();
            if (dash >= 0 && left.Length == 0 && right.Length == 0)
                return new(PageRangeProblem.Invalid, text, null);
            if (!Page(left, out var start) || !Page(right, out var end))
                return new(PageRangeProblem.Invalid, text, null);
            last = Math.Max(last, Math.Max(start, end));
        }
        if (last == 0 && !text.Contains('-') && !Words.IsMatch(text)) // a word alone ("odd") picks pages too
            return new(PageRangeProblem.Invalid, text, null);
        if (pageCount is { } count && last > count)
            return new(PageRangeProblem.PastTheEnd, text, null);
        return new(PageRangeProblem.None, text, pageCount is { } total ? Parse(text, total).Count : null);

        // A side left empty ("7-", "-4") is open; anything else must be a whole number from 1.
        static bool Page(string side, out int page)
        {
            page = 0;
            if (side.Length == 0)
                return true;
            return side.All(char.IsAsciiDigit) && int.TryParse(side, System.Globalization.CultureInfo.InvariantCulture, out page) && page >= 1;
        }
    }

    /// <summary>The range in ASCII digits, hyphens and commas.</summary>
    private static string Normalize(string expression) =>
        string.Create(expression.Length, expression, (chars, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var c = source[i];
                chars[i] = c switch
                {
                    '\u2013' or '\u2014' or '\u2212' or '\uFF0D' => '-', // en, em, minus and full-width dashes
                    '\uFF0C' or '\u3001' or '\u060C' => ',', // full-width, ideographic and Arabic commas
                    _ when !char.IsAsciiDigit(c) && char.IsDigit(c) => (char)('0' + (int)char.GetNumericValue(c)),
                    _ => c,
                };
            }
        });
}

/// <summary>What is wrong with a range typed by hand (<see cref="PageRange.Check"/>).</summary>
public enum PageRangeProblem
{
    None,
    /// <summary>A part that is not a page number or a span of them ("abc", "3-x", "0").</summary>
    Invalid,
    /// <summary>A page after the last one of the PDF.</summary>
    PastTheEnd,
}

/// <summary>
/// The result of <see cref="PageRange.Check"/>: <see cref="Text"/> is the range as it is used (dashes made hyphens,
/// trimmed); <see cref="Pages"/> how many pages it takes, when the page count is known and the range is fine.
/// </summary>
public readonly record struct PageRangeCheck(PageRangeProblem Problem, string Text, int? Pages)
{
    public bool IsValid => Problem == PageRangeProblem.None;
}
