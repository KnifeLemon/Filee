// Bold in a font without a bold face (SimSun, SimHei, KaiTi, FangSong; #2346) on the built-in routes: documents, sheets and
// slides draw it with one outline around each letter, whose weight is held here. For comparison, as a share of the font
// size: WPS's own PDFs 2.9 %, LibreOffice's 3.3 %, Windows' imitation (DirectWrite) 2 %, rhwp's 2 % (too faint in #2346).

using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Rendering;
using Filee.Engines.Slides;
using Filee.Engines.Typesetting;
using SkiaSharp;

#pragma warning disable CA1416 // PDFtoImage runs on Windows, Linux and macOS, the platforms the tests run on

namespace Filee.Engines.Tests;

public sealed class ImitatedBoldTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>One regular font under every name asked for.</summary>
    private sealed class OnlyRegular(PageFont font) : IFontCollection
    {
        public IReadOnlyList<FontFace> Family(string name) => [new FontFace(name, 400, false, c => font.Typeface.GetGlyph(c) != 0, () => font)];

        public FontFace? ForCharacter(int codePoint, FontStyle style, string? language) => null;
    }

    private static PageFont Font() => PageFont.FromFile(Path.Combine(AppContext.BaseDirectory, "Fonts", "FileeTest-TrueType.ttf"));

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(100)]
    public void Imitated_bold_grows_each_letter_by_three_percent_of_its_size_in_the_PDF(float size)
    {
        using var font = Font();
        var regular = InkWidth(font, size, bold: false);
        var bold = InkWidth(font, size, bold: true);
        Assert.InRange((bold - regular) / size, 0.028f, 0.034f);
    }

    /// <summary>The width of the letters' ink on the PDF's page, in points.</summary>
    private static float InkWidth(PageFont font, float size, bool bold)
    {
        var page = new PageContent(300, 200);
        page.DrawGlyphs(new GlyphRun(font, size, [font.Typeface.GetGlyph('H')], [new SKPoint(50, 150)], "H", [0]) { Embolden = bold });
        using var output = new MemoryStream();
        PdfPageWriter.Write(output, [page], new PdfDocumentInfo(), null, TestContext.Current.CancellationToken);
        // 20 pixels to a tenth of the letter's size.
        var dpi = (int)Math.Min(72 * 200 / size, 1440);
        using var bitmap = PDFtoImage.Conversion.ToImage(output.ToArray(), 0, null, new PDFtoImage.RenderOptions(Dpi: dpi, BackgroundColor: SKColors.White));
        var y = (int)((150 - size * 0.1f) * dpi / 72);
        float first = -1, last = -1;
        for (var x = 0; x < bitmap.Width; x++)
        {
            if (bitmap.GetPixel(x, y).Red >= 128)
                continue;
            first = first < 0 ? x : first;
            last = x + 1;
        }
        Assert.True(first >= 0, "nothing drawn");
        return (last - first) * 72 / dpi;
    }

    [Fact]
    public void Documents_sheets_and_slides_draw_bold_the_font_lacks()
    {
        using var font = Font();
        var fonts = new FontResolver(new OnlyRegular(font));
        using var shaper = new Shaper();

        var document = new HDocument();
        var section = new HSection { Page = PageComposer.DefaultPage };
        var paragraph = new HParagraph();
        paragraph.Inlines.Add(new HText("Filee", new HCharFormat(Bold: true)));
        section.Blocks.Add(paragraph);
        document.Sections.Add(section);
        AssertBold(new PageComposer(fonts, shaper).Compose(document, TestContext.Current.CancellationToken).Pages);

        var book = new Workbook();
        var sheet = new Worksheet("Data");
        sheet.Set(0, 0, new SheetCell("Filee", new CellStyle { Bold = true }));
        book.Sheets.Add(sheet);
        using (var printed = SheetPrinter.Print(book, new SheetPrintSource("book.xlsx", ""), DocumentLimits.Default, DateTime.Now, null, TestContext.Current.CancellationToken, fonts))
            AssertBold(printed.Pages);

        var deck = new PptxBuilder();
        deck.Slide(deck.RawBody($"<a:p>{PptxBuilder.Run("Filee", bold: true)}</a:p>"));
        var path = Path.Combine(fx.NewFolder(), "deck.pptx");
        deck.Save(path);
        using var renderer = new SlideRenderer(fonts, shaper, TestContext.Current.CancellationToken);
        AssertBold(renderer.Render(SlideFormats.Read(path, "pptx", TestContext.Current.CancellationToken)));
    }

    private static void AssertBold(IEnumerable<PageContent> pages) =>
        Assert.Contains(pages.SelectMany(p => p.Items).OfType<GlyphItem>(), g => g.Run.Text.Contains("Filee", StringComparison.Ordinal) && g.Run.Embolden);
}
