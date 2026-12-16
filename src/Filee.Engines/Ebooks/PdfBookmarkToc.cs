// Maps PDF bookmarks (carried from PdfTextConverter via PdfPageOutlineSidecar) onto the paragraphs of a plain-text
// HDocument for EPUB export: inserts one bookmark anchor per targeted paragraph (shared when bookmarks land on the
// same paragraph), marks top-level bookmark paragraphs to split chapters, and returns normalized TOC entries.

using System.Text;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Pdf;

namespace Filee.Engines.Ebooks;

/// <summary>Applies PDF bookmark page mappings to a plain-text <see cref="HDocument"/>.</summary>
internal static class PdfBookmarkToc
{
    /// <summary>Maximum normalized characters compared when matching a bookmark title to a paragraph on its page.</summary>
    private const int MatchLength = 40;

    /// <summary>
    /// Attaches bookmark anchors and chapter breaks to <paramref name="document"/> from <paramref name="sidecar"/>,
    /// returning the table of contents entries or <c>null</c> when no bookmark resolves to a paragraph, or the document
    /// doesn't have the paragraphs the PDF was counted into: every entry after the difference would lead to a wrong place.
    /// </summary>
    public static IReadOnlyList<BookTocEntry>? Apply(HDocument document, PdfPageOutlineSidecar sidecar)
    {
        var paragraphs = document.Sections.SelectMany(s => s.Blocks).OfType<HParagraph>().ToList();
        if (paragraphs.Count == 0 || sidecar.Outlines.Count == 0 || sidecar.PageStarts.Count == 0)
            return null;
        if (sidecar.ParagraphCount != paragraphs.Count)
            return null;

        var normalizedCache = new string?[paragraphs.Count];
        string NormalizedParagraph(int index) =>
            normalizedCache[index] ??= Normalize(HDocumentWalker.Text(paragraphs[index].Inlines));

        var mapped = new List<(string Title, int Depth, int ParagraphIndex)>();
        foreach (var entry in sidecar.Outlines)
        {
            var title = entry.Title.Trim();
            if (title.Length == 0)
                continue;
            var paragraphIndex = ResolveParagraph(entry.PageIndex, title, sidecar.PageStarts, paragraphs.Count, NormalizedParagraph);
            if (paragraphIndex < 0 || paragraphIndex >= paragraphs.Count)
                continue;
            mapped.Add((title, Math.Max(1, entry.Depth), paragraphIndex));
        }

        if (mapped.Count == 0)
            return null;

        // Normalize nesting levels with an ancestor stack so skipped levels (e.g. a dropped parent) never turn siblings
        // into children and every level stays within previousLevel + 1. Bookmarks landing on the same paragraph share
        // one anchor so every outline entry stays without adding duplicate ids to the XHTML.
        var depthStack = new Stack<int>();
        var anchors = new Dictionary<int, string>();
        var toc = new List<BookTocEntry>(mapped.Count);
        foreach (var (title, rawDepth, paragraphIndex) in mapped)
        {
            while (depthStack.Count > 0 && depthStack.Peek() >= rawDepth)
                depthStack.Pop();
            depthStack.Push(rawDepth);
            var level = depthStack.Count;

            var paragraph = paragraphs[paragraphIndex];
            if (!anchors.TryGetValue(paragraphIndex, out var bookmarkName))
            {
                bookmarkName = $"_toc{anchors.Count + 1}";
                anchors[paragraphIndex] = bookmarkName;
                paragraph.Inlines.Insert(0, new HBookmark(bookmarkName));
            }
            if (level == 1 && paragraphIndex > 0)
                paragraph.PageBreakBefore = true;
            toc.Add(new BookTocEntry(level, title, bookmarkName));
        }

        return toc;
    }

    private static int ResolveParagraph(
        int targetPage,
        string title,
        IReadOnlyList<int> pageStarts,
        int paragraphCount,
        Func<int, string> normalizedParagraph)
    {
        if (targetPage < 0 || targetPage >= pageStarts.Count)
            return -1;

        var pageStart = pageStarts[targetPage];
        if (pageStart < 0)
        {
            // Target page emitted no text (blank or image-only): jump to the first paragraph of the next page with text,
            // or drop if the target page lies beyond all text in the document.
            for (var q = targetPage + 1; q < pageStarts.Count; q++)
            {
                if (pageStarts[q] >= 0)
                    return pageStarts[q] < paragraphCount ? pageStarts[q] : -1;
            }
            return -1;
        }

        if (pageStart >= paragraphCount)
            return -1;

        var pageEnd = paragraphCount;
        for (var q = targetPage + 1; q < pageStarts.Count; q++)
        {
            if (pageStarts[q] >= 0)
            {
                pageEnd = Math.Min(pageStarts[q], paragraphCount);
                break;
            }
        }

        // Prefer a paragraph on the target page whose opening text matches the bookmark title (case/space-insensitive).
        var normTitle = Normalize(title);
        if (normTitle.Length > 0 && pageEnd > pageStart)
        {
            var prefixMatch = -1;
            for (var p = pageStart; p < pageEnd; p++)
            {
                var normPara = normalizedParagraph(p);
                if (normPara.Equals(normTitle, StringComparison.Ordinal))
                    return p;
                if (prefixMatch < 0 && normTitle.Length >= 2 && StartsWithTitle(normPara, normTitle))
                    prefixMatch = p;
            }
            if (prefixMatch >= 0)
                return prefixMatch;
        }

        return pageStart;
    }

    private static bool StartsWithTitle(string paragraph, string title)
    {
        if (!paragraph.StartsWith(title, StringComparison.Ordinal))
            return false;
        if (paragraph.Length == title.Length)
            return true;
        // Avoid matching "1" against "100" or "Cat" against "Catalog", while allowing CJK titles without spaces.
        return !(char.IsAsciiLetterOrDigit(title[^1]) && char.IsAsciiLetterOrDigit(paragraph[title.Length]));
    }

    private static string Normalize(string text)
    {
        var sb = new StringBuilder(MatchLength);
        var inSpace = true;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!inSpace && sb.Length < MatchLength)
                {
                    sb.Append(' ');
                    inSpace = true;
                }
                continue;
            }
            sb.Append(char.ToLowerInvariant(ch));
            inSpace = false;
            if (sb.Length >= MatchLength)
                break;
        }
        if (sb.Length > 0 && sb[^1] == ' ')
            sb.Length--;
        return sb.ToString();
    }
}
