// Spreadsheet → spreadsheet: page setup, print areas and titles, page breaks, headers and footers.

using System.IO.Compression;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    /// <summary>A sheet of 60 rows and 12 columns with every page setting that has a place in all three formats.</summary>
    private static Worksheet PageSheet(SheetHeaderFooter headers, string name = "Q1 'plan'")
    {
        var sheet = new Worksheet(name)
        {
            TitleRows = (1, 2),
            TitleColumns = (0, 1),
            PageSetup = new SheetPageSetup
            {
                PaperWidth = Paper.FromCode(8)!.Value.Width,
                PaperHeight = Paper.FromCode(8)!.Value.Height,
                Landscape = true,
                LeftMargin = 36,
                RightMargin = 45,
                TopMargin = 90,
                BottomMargin = 81,
                HeaderMargin = 27,
                FooterMargin = 18,
                FitToPage = true,
                FitWidth = 2,
                FitHeight = 0,
                OverThenDown = true,
                CenterHorizontally = true,
                PrintGridLines = true,
                PrintHeadings = true,
                Comments = SheetCommentsPrint.AtEnd,
                FirstPageNumber = 5,
                HeaderFooter = headers,
            },
        };
        for (var row = 0; row < 60; row++)
        {
            for (var column = 0; column < 12; column++)
                sheet.Set(row, column, new SheetCell($"{row}/{column}", CellStyle.Default));
        }
        sheet.RowBreaks.UnionWith([20, 41]);
        sheet.ColumnBreaks.Add(6);
        sheet.PrintArea.Add(new CellRange(0, 0, 49, 9));
        sheet.PrintArea.Add(new CellRange(55, 2, 58, 3));
        return sheet;
    }

    private static readonly SheetHeaderFooter Headers = new()
    {
        OddHeader = "&LLeft && more&C&\"Arial,Bold\"&14Title&R&P of &N",
        OddFooter = "&C&D &T&R&Z&F",
        EvenHeader = "&C&A",
        EvenFooter = "&LEven\nsecond line",
        FirstHeader = null,
        FirstFooter = "&C&KFF0000&UFirst",
        DifferentOddEven = true,
        DifferentFirst = true,
    };

    /// <summary>What a header or footer says, whichever codes say it.</summary>
    private static List<(string, HeaderPiece)> Pieces(string? code)
    {
        var sections = HeaderFooterText.Parse(code);
        return [.. sections.Left.Select(p => ("L", p)), .. sections.Center.Select(p => ("C", p)), .. sections.Right.Select(p => ("R", p))];
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Page_setup_is_kept(string format)
    {
        var expected = PageSheet(Headers);
        expected.RightToLeft = true;
        var book = new Workbook { Sheets = { expected, new Worksheet("Plain") { RowBreaks = { 3 } } } };
        book.Sheets[1].Set(5, 0, new SheetCell("x", CellStyle.Default));

        var back = ReadWhole(Save(book, format));
        var sheet = back.Sheets[0];

        Assert.Empty(book.LeftOut);
        Assert.Empty(back.LeftOut);
        Assert.True(sheet.RightToLeft);
        Assert.False(back.Sheets[1].RightToLeft);
        Assert.Equal([3], back.Sheets[1].RowBreaks);
        Assert.Equal((expected.TitleRows, expected.TitleColumns, 0), (sheet.TitleRows, sheet.TitleColumns, sheet.FrozenRows));
        Assert.Equal(expected.RowBreaks, sheet.RowBreaks);
        Assert.Equal(expected.ColumnBreaks, sheet.ColumnBreaks);
        Assert.Equal(expected.PrintArea, sheet.PrintArea);
        Assert.Equal(720, sheet.Rows.Sum(row => row.Value.Count));
        var headers = sheet.PageSetup.HeaderFooter;
        var (paper, kept) = (expected.PageSetup.PageSize, sheet.PageSetup.PageSize);
        Assert.Equal(paper.Width, kept.Width, 0.02);
        Assert.Equal(paper.Height, kept.Height, 0.02);
        static SheetPageSetup Rest(SheetPageSetup setup) => setup with { PaperWidth = 0, PaperHeight = 0, HeaderFooter = Headers };
        Assert.Equal(Rest(expected.PageSetup), Rest(sheet.PageSetup));
        Assert.Equal((true, true), (headers.DifferentOddEven, headers.DifferentFirst));
        foreach (var (from, to) in new[]
                 {
                     (Headers.OddHeader, headers.OddHeader), (Headers.OddFooter, headers.OddFooter), (Headers.EvenHeader, headers.EvenHeader),
                     (Headers.EvenFooter, headers.EvenFooter), (Headers.FirstHeader, headers.FirstHeader), (Headers.FirstFooter, headers.FirstFooter),
                 })
        {
            Assert.Equal(Pieces(from), Pieces(to));
        }
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void A_scale_and_only_a_first_header_are_kept(string format)
    {
        var sheet = PageSheet(new SheetHeaderFooter { FirstHeader = "&LOnly once", DifferentFirst = true });
        sheet.PageSetup = sheet.PageSetup with { FitToPage = false, Scale = 65, FirstPageNumber = null, Landscape = false, CenterVertically = true, CenterHorizontally = false };

        var setup = ReadWhole(Save(new Workbook { Sheets = { sheet } }, format)).Sheets[0].PageSetup;

        Assert.Equal((false, 65, null, false, true, false), (setup.FitToPage, setup.Scale, setup.FirstPageNumber, setup.Landscape, setup.CenterVertically, setup.CenterHorizontally));
        Assert.Equal((90, 27), (setup.TopMargin, setup.HeaderMargin));
        Assert.True(setup.HeaderFooter.DifferentFirst);
        Assert.Equal(Pieces("&LOnly once"), Pieces(setup.HeaderFooter.FirstHeader));
        Assert.Empty(Pieces(setup.HeaderFooter.OddHeader));
        Assert.Empty(Pieces(setup.HeaderFooter.EvenHeader));
    }

    [Fact]
    public void Header_pictures_stay_in_xlsx_and_are_counted_elsewhere()
    {
        var png = System.Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        Workbook Book() => new()
        {
            Sheets =
            {
                PageSheet(new SheetHeaderFooter
                {
                    OddHeader = "&L&G&RText",
                    FirstFooter = "&R&G",
                    DifferentFirst = true,
                    Pictures = { ["LH"] = (png, 100, 50), ["RFFIRST"] = (png, 20, 30), ["\"><x"] = (png, 1, 1) },
                }),
            },
        };

        var book = Book();
        var pictures = ReadWhole(Save(book, "xlsx")).Sheets[0].PageSetup.HeaderFooter.Pictures;
        Assert.Empty(book.LeftOut);
        Assert.Equal(["LH", "RFFIRST"], pictures.Keys.Order());
        Assert.Equal(png, pictures["LH"].Data);
        Assert.Equal((20, 30), (pictures["RFFIRST"].Width, pictures["RFFIRST"].Height));
        foreach (var format in new[] { "xls", "ods" })
        {
            book = Book();
            Save(book, format);
            Assert.True(book.LeftOut[SpreadsheetConverter.PrintPart] > 0);
        }
    }

    [Fact]
    public void Sheets_that_say_nothing_about_pages_leave_them_to_the_program()
    {
        var sheet = new Worksheet("CSV");
        sheet.Set(0, 0, new SheetCell("x", CellStyle.Default));
        var book = new Workbook { Sheets = { sheet } };

        using (var zip = ZipFile.OpenRead(Save(book, "xlsx")))
            Assert.DoesNotContain("page", Part(zip, "xl/worksheets/sheet1.xml"), StringComparison.OrdinalIgnoreCase);
        using (var zip = ZipFile.OpenRead(Save(book, "ods")))
            Assert.DoesNotContain("page-layout", Part(zip, "styles.xml"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Page_settings_out_of_range_do_not_break_the_file(string format)
    {
        var sheet = PageSheet(new SheetHeaderFooter { OddHeader = "&L" + new string('&', 301) + "&\"Arial,Bold\"" + new string('x', 300) + "\u0001<\"" });
        sheet.PageSetup = sheet.PageSetup with
        {
            PaperWidth = 333,
            PaperHeight = 777,
            TopMargin = double.NaN,
            LeftMargin = -5,
            RightMargin = double.PositiveInfinity,
            FitHeight = -7,
            FitWidth = int.MaxValue,
            FirstPageNumber = -3,
            Scale = 0,
        };
        sheet.TitleRows = (-4, 3);
        sheet.TitleColumns = (3, int.MaxValue);
        sheet.PrintArea.Add(new CellRange(5, 5, 2, 2));
        sheet.PrintArea.Add(new CellRange(-1, 0, 4, 4));
        sheet.RowBreaks.UnionWith(Enumerable.Range(-5, 3000));
        sheet.ColumnBreaks.UnionWith([-1, 0, int.MaxValue]);
        var book = new Workbook { Sheets = { sheet } };

        var back = ReadWhole(Save(book, format)).Sheets[0];

        Assert.Equal(720, back.Rows.Sum(row => row.Value.Count));
        Assert.Null(back.TitleRows);
        Assert.True(book.LeftOut.GetValueOrDefault(SpreadsheetConverter.PrintPart) > 0 || format == "ods");
    }

    [Fact]
    public void Damaged_xls_headers_of_first_and_even_pages_are_no_headers()
    {
        var clean = File.ReadAllBytes(Save(new Workbook { Sheets = { PageSheet(Headers) } }, "xls"));
        var at = 0; // the record's id, its length, and the id again in its header
        while (clean[at] != 0x9C || clean[at + 1] != 0x08 || clean[at + 4] != 0x9C || clean[at + 5] != 0x08)
            at++;
        Assert.True(at > 0);
        for (var i = 0; i < 90; i++)
        {
            foreach (var value in new byte[] { 0, 1, 0x7F, 0xFF })
            {
                var damaged = (byte[])clean.Clone();
                damaged[at + 4 + i] = value;
                var path = Path.Combine(fx.NewFolder(), "damaged.xls");
                File.WriteAllBytes(path, damaged);
                Assert.Equal(720, ReadWhole(path).Sheets[0].Rows.Sum(row => row.Value.Count));
            }
        }
    }
}
