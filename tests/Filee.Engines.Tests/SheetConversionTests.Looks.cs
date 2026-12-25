// Spreadsheet → spreadsheet: how cells look (alignment, fills, borders, fonts).

using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    private static readonly CellBorder Red = new("mediumDashed", "#C00000");

    /// <summary>Looks beyond colours and bold text, one a cell.</summary>
    private static readonly CellStyle[] Rare =
    [
        new() { Rotation = 45 },
        new() { Rotation = -30, Wrap = true },
        new() { Rotation = -90 },
        new() { Rotation = CellStyle.Stacked },
        new() { Indent = 3, Align = CellAlign.Left },
        new() { Indent = 2, Align = CellAlign.Right },
        new() { Shrink = true },
        new() { SpecialAlign = CellSpecialAlign.Fill },
        new() { SpecialAlign = CellSpecialAlign.Justify },
        new() { SpecialAlign = CellSpecialAlign.Distributed },
        new() { SpecialAlign = CellSpecialAlign.CenterAcross, Align = CellAlign.Center },
        new() { VerticalAlign = CellVerticalAlign.Top, VerticalJustify = true },
        new() { Fill = "#FF0000", FillPattern = "darkTrellis", PatternBackground = "#FFFF00" },
        new() { Fill = "#000000", FillPattern = "lightGrid" },
        new() { DiagonalDown = Red },
        new() { DiagonalUp = Red },
        new() { DiagonalUp = Red, DiagonalDown = Red, Left = new CellBorder("thin", "#0000FF") },
        new() { Underline = true, DoubleUnderline = true },
        new() { Script = 1 },
        new() { Script = -1 },
    ];

    private static Workbook LooksBook(IEnumerable<CellStyle> looks)
    {
        var sheet = new Worksheet("Looks");
        foreach (var (row, look) in looks.Index())
            sheet.Set(row, 0, new SheetCell("Look " + row, look));
        return new Workbook { Sheets = { sheet } };
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Rare_looks_of_cells_are_kept(string format)
    {
        var back = Read(Save(LooksBook(Rare), format));

        for (var row = 0; row < Rare.Length; row++)
        {
            var expected = Rare[row] with { FontName = "Calibri", FontSize = 11 };
            if (format == "ods")
            {
                // Calc's cells have neither patterns nor these alignments.
                if (expected.FillPattern is not null)
                {
                    var mixed = SheetPageRenderer.FillColor(expected);
                    expected = expected with { Fill = $"#{mixed.Red:X2}{mixed.Green:X2}{mixed.Blue:X2}", FillPattern = null, PatternBackground = null };
                }
                expected = expected.SpecialAlign switch
                {
                    CellSpecialAlign.CenterAcross => expected with { SpecialAlign = CellSpecialAlign.None },
                    CellSpecialAlign.Justify or CellSpecialAlign.Distributed => expected with { SpecialAlign = CellSpecialAlign.Justify, Align = CellAlign.Left },
                    CellSpecialAlign.Fill => expected with { Align = CellAlign.Left },
                    _ => expected with { VerticalJustify = false },
                };
            }
            var look = back.Sheets[0].Get(row, 0)!.Style;
            Assert.Equal(expected, look with { FontName = "Calibri", FontSize = 11 });
        }
    }

    [Fact]
    public void Gradients_stay_in_xlsx_and_become_a_colour_elsewhere()
    {
        List<(double, string)> stops = [(0, "#FFFFFF"), (0.25, "#4472C4"), (1, "#000000")];
        CellStyle[] looks =
        [
            new() { Fill = "#FFFFFF", Gradient = new CellGradient(45, stops) },
            new() { Fill = "#FFFFFF", Gradient = new CellGradient(0, stops) },
            new() { Fill = "#FFFFFF", Gradient = new CellGradient(0, stops) { Inner = (0.2, 0.8, 0.5, 0.5) } },
        ];

        var book = LooksBook(looks);
        var back = Read(Save(book, "xlsx"));
        Assert.Empty(book.LeftOut);
        foreach (var (row, look) in looks.Index())
        {
            var read = back.Sheets[0].Get(row, 0)!.Style.Gradient!;
            Assert.Equal((look.Gradient!.Degree, look.Gradient.Inner), (read.Degree, read.Inner));
            Assert.Equal(stops, read.Stops);
        }
        foreach (var format in new[] { "xls", "ods" })
        {
            book = LooksBook(looks);
            Assert.Equal("#FFFFFF", Read(Save(book, format)).Sheets[0].Get(0, 0)!.Style.Fill);
            Assert.Equal(3, book.LeftOut[SpreadsheetConverter.FillsPart]);
        }
    }

    [Fact]
    public void Looks_with_words_no_format_knows_do_not_break_the_file()
    {
        var look = new CellStyle
        {
            Fill = "#112233",
            FillPattern = "\"/><x",
            Left = new CellBorder("\" onload=\"x", "#000000"),
            Rotation = 4000,
            Indent = 100_000,
            Gradient = null,
            DiagonalUp = new CellBorder("<", null),
        };
        foreach (var format in new[] { "xlsx", "xls", "ods" })
            Assert.Equal("thin", Read(Save(LooksBook([look]), format)).Sheets[0].Get(0, 0)!.Style.Left.Style);
        var gradient = new CellStyle { Fill = "#112233", Gradient = new CellGradient(double.NaN, [(double.NaN, "#112233"), (7, "#445566")]) { Inner = (-1, 9, double.PositiveInfinity, 0) } };
        Assert.Equal((0, 1, 0, 0), Read(Save(LooksBook([gradient]), "xlsx")).Sheets[0].Get(0, 0)!.Style.Gradient!.Inner);
    }
}
