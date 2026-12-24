// Spreadsheet → spreadsheet: what a workbook keeps on its way through the model besides values and looks. Workbooks are
// built in code, written by XlsxWriter, XlsWriter and OdsWriter and read back by Filee's readers; XLSX files are also
// checked by the Open XML SDK.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Tests;

public class SheetConversionTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Writes <paramref name="book"/> in <paramref name="format"/>; an XLSX must be one the Open XML SDK finds nothing wrong with.</summary>
    private string Save(Workbook book, string format)
    {
        var path = Path.Combine(fx.NewFolder(), "book." + format);
        switch (format)
        {
            case "xlsx":
                XlsxWriter.Write(book, path);
                using (var document = SpreadsheetDocument.Open(path, false))
                {
                    Assert.Empty(new OpenXmlValidator(FileFormatVersions.Microsoft365).Validate(document, Cancel)
                        .Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}"));
                }
                break;
            case "xls":
                Assert.False(XlsWriter.Write(book, path, cancellationToken: Cancel));
                break;
            default:
                OdsWriter.Write(book, path);
                break;
        }
        return path;
    }

    private static Workbook Read(string path) => Path.GetExtension(path) switch
    {
        ".xlsx" => XlsxReader.Read(path),
        ".xls" => XlsReader.Read(path, Cancel),
        _ => OdsReader.Read(path),
    };

    private static double[] Points(Workbook book, int columns)
    {
        using var fonts = new SheetFonts();
        return SheetPagination.Widths(book.Sheets[0], columns, fonts.Pixels(book.DefaultFontName, book.DefaultFontSize));
    }

    // ───────────────────────── Widths ─────────────────────────

    [Theory]
    [InlineData("Calibri", 11, "xlsx")]
    [InlineData("Calibri", 11, "xls")]
    [InlineData("Arial", 20, "xlsx")]
    [InlineData("Arial", 20, "xls")]
    public void An_ods_columns_length_is_the_same_length_in_excels_digits(string font, double size, string format)
    {
        var book = new Workbook { DefaultFontName = font, DefaultFontSize = size };
        var sheet = new Worksheet("Widths") { WidthsInPoints = true, DefaultColumnWidth = 63 / OdsReader.PointsPerCharacter };
        sheet.Set(0, 0, new SheetCell("a", CellStyle.Default));
        sheet.ColumnWidths[0] = 150 / OdsReader.PointsPerCharacter;
        sheet.ColumnWidths[1] = 30 / OdsReader.PointsPerCharacter;
        book.Sheets.Add(sheet);

        var back = Read(Save(book, format));

        Assert.Equal((font, size), (back.DefaultFontName, back.DefaultFontSize));
        Assert.Equal([150, 30, 63], Points(back, 3));
    }

    [Theory]
    [InlineData("Calibri", 11)]
    [InlineData("Arial", 20)]
    public void Excels_digits_are_the_same_length_in_an_ods(string font, double size)
    {
        var book = new Workbook { DefaultFontName = font, DefaultFontSize = size };
        var sheet = new Worksheet("Widths");
        sheet.Set(0, 0, new SheetCell("a", CellStyle.Default));
        sheet.Set(0, 2, new SheetCell("c", CellStyle.Default));
        sheet.ColumnWidths[0] = 20.7109375;
        sheet.ColumnWidths[1] = 3;
        book.Sheets.Add(sheet);

        var back = Read(Save(book, "ods"));

        Assert.Equal((font, size), (back.DefaultFontName, back.DefaultFontSize));
        Assert.Equal(Points(book, 4), Points(back, 4), (a, b) => Math.Abs(a - b) < 0.01);
    }

    [Fact]
    public void Rows_and_columns_before_the_first_are_not_measured()
    {
        var sheet = new Worksheet("Odd");
        sheet.Set(-1, 0, new SheetCell("negative row", CellStyle.Default with { FontSize = 40 }));
        sheet.Set(0, -3, new SheetCell("negative column, wrapped in no width at all", CellStyle.Default with { Wrap = true }));
        sheet.Set(1, 0, new SheetCell("tall", CellStyle.Default with { FontSize = 40 }));
        var book = new Workbook { Sheets = { sheet } };
        using var fonts = new SheetFonts();
        var font = fonts.Pixels(book.DefaultFontName, book.DefaultFontSize);

        var heights = SheetRowHeights.Measure(book, sheet, 2, fonts, font, SheetPagination.Widths(sheet, 1, font), new SheetIndex(sheet), Cancel);

        Assert.Equal(2, heights.Length);
        Assert.True(heights[1] > 40);
    }
}
