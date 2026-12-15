// Split PDF (#1259): which of the chosen pages go into which file (one page each, so many pages each, a number of
// parts of the same length, or one file per range typed, #1832) and the name each file ends with.

using Filee.Core.Presets;

namespace Filee.Core.Conversion;

public static class PageGroups
{
    /// <summary>The highest number of pages per file or of parts the window and the editor take.</summary>
    public const int MaxSize = 9999;

    /// <summary>
    /// The pages (zero-based) in the files a split of a PDF of <paramref name="pageCount"/> pages writes, in order: with
    /// <see cref="PdfOptions.SplitRanges"/> a file for each part of <paramref name="range"/> as
    /// <see cref="PageRange.Parts"/> reads it, else the pages of <see cref="PageRange.Ordered"/> grouped by
    /// <see cref="Of(IReadOnlyList{int}, PdfOptions)"/>.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<int>> Of(string? range, int pageCount, PdfOptions options) =>
        options.SplitRanges ? PageRange.Parts(range, pageCount) : Of(PageRange.Ordered(range, pageCount), options);

    /// <summary>
    /// The pages (zero-based, as <see cref="PageRange.Ordered"/> gives them) in the files a split writes, in order:
    /// <see cref="PdfOptions.SplitParts"/> files of the same length when it is set, the first ones a page longer when
    /// the pages don't divide evenly (10 pages in thirds are 4, 3 and 3); else <see cref="PdfOptions.SplitEvery"/>
    /// pages to a file, the last one taking what is left; else one page per file.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<int>> Of(IReadOnlyList<int> pages, PdfOptions options)
    {
        if (pages.Count == 0)
            return [];
        if (options.SplitParts > 1)
        {
            // More parts than pages: a page each, not empty files.
            var parts = Math.Min(options.SplitParts, pages.Count);
            var groups = new List<IReadOnlyList<int>>(parts);
            var start = 0;
            for (var i = 0; i < parts; i++)
            {
                var length = pages.Count / parts + (i < pages.Count % parts ? 1 : 0);
                groups.Add([.. pages.Skip(start).Take(length)]);
                start += length;
            }
            return groups;
        }
        return [.. pages.Chunk(Math.Max(1, options.SplitEvery))];
    }

    /// <summary>
    /// What a file of the split ends with: <c>_p5</c> for one page, as before; <c>_p51-100</c> for several, its first
    /// and last page.
    /// </summary>
    public static string Suffix(IReadOnlyList<int> group) =>
        group.Count == 1 ? $"_p{group[0] + 1}" : $"_p{group[0] + 1}-{group[^1] + 1}";

    /// <summary>
    /// The <see cref="Suffix"/> of each group, a group of the same pages as one before it (ranges typed twice, or
    /// <c>7-</c> and <c>7-10</c> of a 10-page PDF) numbered as Filee numbers a name that is taken: <c>_p7-10</c>, then
    /// <c>_p7-10 (2)</c>. Without it the second file would overwrite the first, or be skipped, as the preset's
    /// <see cref="ConflictPolicy"/> says for files that were there before.
    /// </summary>
    public static IReadOnlyList<string> Suffixes(IReadOnlyList<IReadOnlyList<int>> groups)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var suffixes = new List<string>(groups.Count);
        foreach (var group in groups)
        {
            var suffix = Suffix(group);
            var count = seen[suffix] = seen.GetValueOrDefault(suffix) + 1;
            suffixes.Add(count == 1 ? suffix : $"{suffix} ({count})");
        }
        return suffixes;
    }
}
