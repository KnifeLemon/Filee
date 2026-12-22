// The width of a digit, which column widths count in: as GDI draws it at 96 dpi, which is what Excel measures. The
// expected widths are GetCharWidth32's on Windows 11 for the Windows fonts named.

using System.Globalization;
using Filee.Engines.Documents;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Typesetting;
using UglyToad.PdfPig;
using static Filee.Engines.Tests.XlsxBuilder;

namespace Filee.Engines.Tests;

public sealed class SheetDigitWidthTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private sealed class NoFonts : IFontCollection
    {
        public IReadOnlyList<FontFace> Family(string name) => [];

        public FontFace? ForCharacter(int codePoint, FontStyle style, string? language) => null;
    }

    [Theory]
    [InlineData("Calibri", 10, 7)]
    [InlineData("Calibri", 11, 7)] // 7.6 px, which the hinted digits are narrower than
    [InlineData("Calibri", 12, 8)]
    [InlineData("Arial", 10, 7)]
    [InlineData("Arial", 12, 9)]
    [InlineData("Times New Roman", 10, 6)]
    [InlineData("Times New Roman", 12, 8)]
    [InlineData("宋体", 11, 8)]
    [InlineData("宋体", 12, 8)]
    [InlineData("等线", 11, 8)]
    [InlineData("ＭＳ Ｐゴシック", 11, 8)]
    [InlineData("游ゴシック", 11, 8)]
    [InlineData("맑은 고딕", 11, 8)]
    public void Excels_usual_fonts_have_their_digits_width_installed_or_not(string family, double size, int expected)
    {
        using var none = new SheetFonts(new FontResolver(new NoFonts()));
        Assert.Equal(expected, none.Pixels(family, size).DigitWidth);
        using var installed = new SheetFonts();
        Assert.Equal(expected, installed.Pixels(family, size).DigitWidth);
    }

    [Theory]
    [InlineData("SimHei", 11, 8)] // no device widths: 7.5 px rounded
    [InlineData("Segoe UI", 12, 9)] // hdmx
    [InlineData("Microsoft YaHei", 11, 9)] // hdmx
    [InlineData("Verdana", 11, 10)]
    [InlineData("Gulim", 11, 8)] // 8.6 px, 8 in its bitmaps
    public void Other_fonts_take_their_device_widths_or_a_whole_pixel(string family, double size, int expected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && SystemFonts.Instance.Family(family).Count > 0, $"{family} isn't installed");
        using var fonts = new SheetFonts();
        Assert.Equal(expected, fonts.Pixels(family, size).DigitWidth);
    }

    [Theory]
    // #1315: a 20 pt date in a column 19.11 digits of 宋体 11 wide (152 px); ten digits' and dashes' 133 px fit in it.
    [InlineData(14, 19.1083333333333, 20, "ko-KR", "yyyy-MM-dd", "2026-11-08")]
    // #1795: the long date of Chinese Windows in a column of 15.
    [InlineData(176, 15, 11, "zh-CN", null, "2026年11月8日")]
    public void A_date_that_fits_its_column_is_not_printed_as_number_signs(int format, double width, double size, string culture, string? shortDate, string expected)
    {
        // Another font's digits are wider or narrower than the column was set for.
        Assert.SkipUnless(SystemFonts.Instance.Family("宋体").Count > 0, "宋体 isn't installed");
        var workbook = new XlsxBuilder
        {
            Styles = "<numFmts count=\"1\"><numFmt numFmtId=\"176\" formatCode=\"[$-F800]dddd\\,\\ mmmm\\ dd\\,\\ yyyy\"/></numFmts>" +
                "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"宋体\"/></font><font><sz val=\"" + size.ToString(CultureInfo.InvariantCulture) + "\"/><name val=\"宋体\"/></font></fonts>" +
                "<fills count=\"1\"><fill><patternFill patternType=\"none\"/></fill></fills><borders count=\"1\"><border/></borders>" +
                "<cellStyleXfs count=\"1\"><xf fontId=\"0\"/></cellStyleXfs><cellXfs count=\"2\"><xf fontId=\"0\"/><xf numFmtId=\"" + format + "\" fontId=\"1\"/></cellXfs>",
        };
        workbook.Sheet("Data", Row(1, Number("A1", 46334, 1)), $"<cols><col min=\"1\" max=\"1\" width=\"{width.ToString(CultureInfo.InvariantCulture)}\" customWidth=\"1\"/></cols>");
        var path = workbook.Save(Path.Combine(fx.NewFolder(), "date.xlsx"));

        var before = CultureInfo.CurrentCulture;
        try
        {
            var set = (CultureInfo)CultureInfo.GetCultureInfo(culture).Clone();
            if (shortDate is not null)
                set.DateTimeFormat.ShortDatePattern = shortDate;
            CultureInfo.CurrentCulture = set;
            var pdf = SheetPrinter.ToPdf(XlsxReader.Read(path), new SheetPrintSource("date.xlsx", "C:\\"), TestContext.Current.CancellationToken, limits: DocumentLimits.Default);
            using var document = PdfDocument.Open(pdf);
            Assert.Equal(expected, document.GetPage(1).Text.Trim());
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
