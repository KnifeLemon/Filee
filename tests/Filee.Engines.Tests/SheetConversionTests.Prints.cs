// Spreadsheet → spreadsheet: whole made-up workbooks print the same before and after, page by page.

using Filee.Engines.Documents;
using Filee.Engines.Office.Sheets;
using SkiaSharp;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    /// <summary>A workbook with a bit of everything on two sheets.</summary>
    private static Workbook MixedBook(string format)
    {
        var book = DataBook();
        var sheet = book.Sheets[0];
        foreach (var (at, look) in Rare.Index())
        {
            // Calc's cells have no patterns, and its reader takes spread text for justified.
            if (format != "ods" || look.FillPattern is null && look.SpecialAlign != CellSpecialAlign.Distributed)
                sheet.Set(13 + at / 4 * 2, at % 4, new SheetCell("Look " + at, look));
        }
        sheet.ConditionalFormats.Add(Of("cellIs", "C2:C11", "6") with { Operator = "greaterThan" });
        sheet.ConditionalFormats.Add(Of("colorScale", "D2:D11") with { Style = null, Scale = [new("min", 0, "#F8696B"), new("percentile", 50, "#FFEB84"), new("max", 0, "#63BE7B")] });
        sheet.Filter = new SheetFilter(At("A1:D11"), [Criteria[3]]);
        sheet.HiddenRows.UnionWith([1, 2]);
        SheetValidations.Add(book, sheet, Checks[0]);
        sheet.PageSetup = PageSheet(Headers).PageSetup with { FitWidth = 1 };
        var pages = PageSheet(Headers);
        if (format != "xls")
        {
            pages.Drawings.AddRange(Kind("picture"));
            pages.Drawings.AddRange(Kind("shapes"));
        }
        book.Sheets.Add(pages);
        foreach (var unset in book.Sheets.Where(s => ReferenceEquals(s.PageSetup, SheetPageSetup.Unset)))
            unset.PageSetup = new SheetPageSetup(); // A4 in every region
        return book;
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    [InlineData("xls")]
    public void A_mixed_workbook_prints_the_same(string format)
    {
        var book = MixedBook(format);
        var back = ReadWhole(Save(book, format));
        using var before = SheetPrinter.Print(book, new SheetPrintSource("book", "C:\\"), DocumentLimits.Default, Now, null, Cancel);
        using var after = SheetPrinter.Print(back, new SheetPrintSource("book", "C:\\"), DocumentLimits.Default, Now, null, Cancel);

        Assert.Equal(before.Pages.Count, after.Pages.Count);
        for (var i = 0; i < before.Pages.Count; i++)
        {
            using var one = before.Pages[i].Render(96);
            using var two = after.Pages[i].Render(96);
            Assert.Equal((one.Width, one.Height), (two.Width, two.Height));
            Keep(one, $"mixed {format} {i} a");
            Keep(two, $"mixed {format} {i} b");
            var off = Difference(one, two);
            Assert.True(off < 0.02, $"{off:P1} of page {i + 1} is another");
        }
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    [InlineData("xls")]
    public void Rows_keep_the_heights_that_fit_their_text(string format)
    {
        var book = DataBook();
        var sheet = book.Sheets[0];
        sheet.DefaultRowHeight = 22;
        sheet.RowHeights[1] = 40;
        sheet.AutoRowHeights[2] = 33;
        sheet.AutoRowHeights[3] = 22;
        sheet.Set(4, 0, new SheetCell("three\nlines\nhere", new CellStyle { Wrap = true, FontSize = 14 }));
        var back = ReadWhole(Save(book, format)).Sheets[0];

        Assert.Equal(40, back.RowHeights[1], 0.1);
        Assert.Equal(33, back.AutoRowHeights[2], 0.1);
        Assert.Equal(22, back.AutoRowHeights.TryGetValue(3, out var own) ? own : back.DefaultRowHeight!.Value, 0.1);
        Assert.Equal([1], back.RowHeights.Keys);
        if (format == "xlsx")
            Assert.False(back.AutoRowHeights.ContainsKey(4)); // Excel fits the row when it opens the file
        else
            Assert.InRange(back.AutoRowHeights[4], 50, 65);
    }

    /// <summary>Saves a picture for a look at it, when a folder is given for that.</summary>
    private static void Keep(SKBitmap bitmap, string name)
    {
        if (Environment.GetEnvironmentVariable("FILEE_TEST_PICTURES") is not { Length: > 0 } folder)
            return;
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(folder, name + ".png"), data.ToArray());
    }
}
