// Split PDF every N pages or into equal parts (#1259), or one file per range (#1832): which pages go into which file,
// the names they end with, and a preset saved before it still making one file per page.

using System.Text.Json.Nodes;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class PageGroupsTests
{
    private static string[] Suffixes(string range, int pageCount, int every = 0, int parts = 0) =>
        [.. PageGroups.Of(PageRange.Parse(range, pageCount), new PdfOptions { SplitPages = true, SplitEvery = every, SplitParts = parts })
            .Select(PageGroups.Suffix)];

    [Fact]
    public void Every_n_pages_the_last_file_takes_what_is_left()
    {
        Assert.Equal(["_p1-50", "_p51-100", "_p101-120"], Suffixes("", 120, every: 50));
        Assert.Equal(["_p1-60", "_p61-120"], Suffixes("", 120, every: 60));
        // More pages per file than the PDF has: one file, still named for its pages.
        Assert.Equal(["_p1-10"], Suffixes("", 10, every: 50));
        // A last file of one page is named like one file per page.
        Assert.Equal(["_p1-2", "_p3-4", "_p5"], Suffixes("", 5, every: 2));
    }

    [Fact]
    public void Equal_parts_differ_by_a_page_at_most_the_first_ones_longer()
    {
        Assert.Equal(["_p1-4", "_p5-7", "_p8-10"], Suffixes("", 10, parts: 3));
        Assert.Equal(["_p1-60", "_p61-120"], Suffixes("", 120, parts: 2));
        Assert.Equal(["_p1-3", "_p4-6", "_p7-9"], Suffixes("", 9, parts: 3));
        // More parts than pages: a page each, no empty files.
        Assert.Equal(["_p1", "_p2", "_p3"], Suffixes("", 3, parts: 5));
        // Parts go over pages per file.
        Assert.Equal(["_p1-5", "_p6-10"], Suffixes("", 10, every: 3, parts: 2));
    }

    [Fact]
    public void A_range_is_split_as_chosen()
    {
        Assert.Equal(["_p3-6", "_p7-10", "_p11-12"], Suffixes("3-12", 120, every: 4));
        Assert.Equal(["_p101-110", "_p111-120"], Suffixes("101-", 120, parts: 2));
        // Pages left out stay out: the second file has 8, 12 and 13.
        var groups = PageGroups.Of(PageRange.Parse("1-3,8,12-15", 20), new PdfOptions { SplitPages = true, SplitEvery = 3 });
        Assert.Equal([[0, 1, 2], [7, 11, 12], [13, 14]], groups.Select(g => g.ToArray()));
    }

    private static string[] RangeSuffixes(string range, int pageCount) =>
        [.. PageGroups.Suffixes(PageGroups.Of(range, pageCount, new PdfOptions { SplitPages = true, SplitRanges = true }))];

    [Fact]
    public void One_file_per_range_in_the_order_typed()
    {
        Assert.Equal(["_p1-3", "_p4-10", "_p11-21"], RangeSuffixes("1-3,4-10,11-21", 21));
        // The order typed, not sorted; a page in two ranges goes into both files.
        Assert.Equal(["_p11-21", "_p1-3", "_p2-5"], RangeSuffixes("11-21, 1-3, 2-5", 21));
        var groups = PageGroups.Of("4-6,5", 10, new PdfOptions { SplitPages = true, SplitRanges = true });
        Assert.Equal([[3, 4, 5], [4]], groups.Select(g => g.ToArray()));
        // Open, reversed and single-page ranges read as the pages box always has.
        Assert.Equal(["_p8-10", "_p1-4", "_p3-5", "_p7"], RangeSuffixes("8-, -4, 5-3, 7", 10));
        // One range, or the whole file: a single file.
        Assert.Equal(["_p2-9"], RangeSuffixes("2-9", 10));
        Assert.Equal(["_p1-10"], RangeSuffixes("1-10", 10));
        // Empty is every page, in one file.
        Assert.Equal(["_p1-10"], RangeSuffixes("", 10));
    }

    [Fact]
    public void Ranges_of_the_same_pages_get_names_of_their_own()
    {
        // 7- and 7-10 are the same pages of a 10-page PDF; so are 5 and 5-5. None may overwrite another.
        Assert.Equal(["_p7-10", "_p7-10 (2)"], RangeSuffixes("7-,7-10", 10));
        Assert.Equal(["_p5", "_p1-2", "_p5 (2)", "_p5 (3)"], RangeSuffixes("5,1-2,5-5,5", 10));
        // Only a repeat is numbered: other splits keep their names.
        Assert.Equal(["_p1-2", "_p3-4", "_p5"], PageGroups.Suffixes(PageGroups.Of([0, 1, 2, 3, 4], new PdfOptions { SplitEvery = 2 })));
    }

    [Fact]
    public void Pages_past_the_end_are_left_out_as_ever()
    {
        // Watch folders and the command line take a range that runs past the end: what is left of it, and no empty file.
        Assert.Equal(["_p8-10", "_p2"], RangeSuffixes("8-20, 15-18, 2", 10));
        // Nothing valid or nothing in the PDF: every page, as the pages box has always read it.
        Assert.Equal(["_p1-10"], RangeSuffixes("abc, 30-40", 10));
        Assert.Empty(PageGroups.Of("1-3", 0, new PdfOptions { SplitPages = true, SplitRanges = true }));
    }

    [Fact]
    public void Ranges_go_over_the_numbers_and_only_when_chosen()
    {
        var pdf = new PdfOptions { SplitPages = true, SplitRanges = true, SplitEvery = 2, SplitParts = 3 };
        Assert.Equal([[0, 1, 2], [3, 4, 5, 6, 7, 8, 9]], PageGroups.Of("1-3,4-10", 10, pdf).Select(g => g.ToArray()));
        // Off, the range only chooses the pages and the numbers group them.
        pdf.SplitRanges = false;
        Assert.Equal(["_p1-4", "_p5-7", "_p8-10"], PageGroups.Suffixes(PageGroups.Of("1-3,4-10", 10, pdf)));
    }

    [Fact]
    public void Parts_keep_each_range_and_parse_joins_them()
    {
        Assert.Equal([[0, 1], [1, 2], [6]], PageRange.Parts("1-2, 2-3,, 7", 10).Select(p => p.ToArray()));
        Assert.Equal([0, 1, 2, 6], PageRange.Parse("1-2, 2-3,, 7", 10));
        // A part with no page in the PDF is no part; with none left, the parts are every page.
        Assert.Equal([[8, 9]], PageRange.Parts("x, 9-, 12", 10).Select(p => p.ToArray()));
        Assert.Equal([[0, 1, 2]], PageRange.Parts("  ", 3).Select(p => p.ToArray()));
        Assert.Empty(PageRange.Parts("1", 0));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public void Without_a_number_it_is_one_file_per_page_as_before(int every, int parts) =>
        Assert.Equal(["_p2", "_p3", "_p5"], Suffixes("2-3,5", 6, every, parts));

    [Fact]
    public void The_answer_of_the_window_carries_the_split()
    {
        var split = BuiltInData.CreatePresets().Single(p => p.Id == "pdf-split");
        var every = AskedPages.Apply(split, "", splitPages: true, splitEvery: 50);
        Assert.Equal((true, 50, 0), (every.Pdf.SplitPages, every.Pdf.SplitEvery, every.Pdf.SplitParts));
        var thirds = AskedPages.Apply(every, "", splitPages: true, splitParts: 3);
        Assert.Equal((true, 0, 3), (thirds.Pdf.SplitPages, thirds.Pdf.SplitEvery, thirds.Pdf.SplitParts));
        // One PDF keeps the numbers, unused, for the next window.
        var one = AskedPages.Apply(thirds, "", splitPages: false);
        Assert.Equal((false, 0, 3), (one.Pdf.SplitPages, one.Pdf.SplitEvery, one.Pdf.SplitParts));
        // PDF → PNG: nothing of a split applies.
        var png = AskedPages.Apply(new Preset { TargetFormat = "png" }, "", splitPages: true, splitEvery: 5);
        Assert.Equal((false, 0), (png.Pdf.SplitPages, png.Pdf.SplitEvery));
        // A file per range (#1832), and back to a number.
        var ranges = AskedPages.Apply(split, "1-3,4-10", splitPages: true, splitRanges: true);
        Assert.Equal((true, 0, 0, true, "1-3,4-10"),
            (ranges.Pdf.SplitPages, ranges.Pdf.SplitEvery, ranges.Pdf.SplitParts, ranges.Pdf.SplitRanges, ranges.Pdf.PageRange));
        Assert.False(AskedPages.Apply(ranges, "", splitPages: true, splitEvery: 5).Pdf.SplitRanges);
        // One PDF keeps it, unused, as it keeps the numbers.
        var kept = AskedPages.Apply(ranges, "", splitPages: false).Pdf;
        Assert.Equal((false, true), (kept.SplitPages, kept.SplitRanges));
    }

    [Fact]
    public void A_library_saved_before_reads_as_one_file_per_page_and_keeps_a_split_saved_now()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.SaveLibrary();
        var path = Path.Combine(dir.Path, "presets.json");
        var presets = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        var split = presets.Single(p => p!["id"]!.GetValue<string>() == "pdf-split")!["pdf"]!.AsObject();
        split.Remove("splitEvery");
        split.Remove("splitParts");
        split.Remove("splitRanges");
        File.WriteAllText(path, presets.ToJsonString());
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), $$"""{"schemaVersion":{{AppSettings.CurrentSchemaVersion}}}""");

        var old = new UserDataStore(dir.Path);
        old.Load();
        var pdf = old.FindPreset("pdf-split")!.Pdf;
        Assert.Equal((true, 0, 0, false), (pdf.SplitPages, pdf.SplitEvery, pdf.SplitParts, pdf.SplitRanges));
        Assert.Equal(3, PageGroups.Of([0, 1, 2], pdf).Count);

        pdf.SplitEvery = 50;
        old.SaveLibrary();
        var again = new UserDataStore(dir.Path);
        again.Load();
        Assert.Equal(50, again.FindPreset("pdf-split")!.Pdf.SplitEvery);

        again.FindPreset("pdf-split")!.Pdf.SplitRanges = true;
        again.SaveLibrary();
        var ranges = new UserDataStore(dir.Path);
        ranges.Load();
        Assert.True(ranges.FindPreset("pdf-split")!.Pdf.SplitRanges);
    }
}
