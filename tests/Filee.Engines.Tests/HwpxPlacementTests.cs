// Where the parts of an HWPX end up in the PDF: a table floating in a table cell of a file converted from HWP (issue
// #49), and a slide title aligned to the bottom of its box (issue #1352).

using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Pptx;
using UglyToad.PdfPig;

namespace Filee.Engines.Tests;

public class HwpxPlacementTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly XNamespace Hp = "http://www.hancom.co.kr/hwpml/2011/paragraph";
    private static readonly XNamespace Hs = "http://www.hancom.co.kr/hwpml/2011/section";

    // The form of #49: in a table cell taller than its text, "Title", a paragraph holding only a table that floats 500
    // below the paragraph's top (three rows of 2000, outer margins 141) and "After". Paragraphs are 2800 apart.
    private const int Step = 2800, Offset = 500, RowHeight = 2000, Rows = 3, Margin = 141, OuterHeight = 30_000;
    private const int AnchorTop = Step;
    private const int UnderTable = AnchorTop + Offset + Margin + Rows * RowHeight + Margin; // where 한글 stores the line

    [Fact]
    public async Task The_table_floating_in_a_cell_stays_above_the_next_paragraph_in_the_pdf()
    {
        var converter = fx.Converters.Single(c => c.Id == "layout");
        var dir = fx.NewFolder();
        var hwpx = await MakeFormAsync(dir);
        var pdf = Path.Combine(dir, "form.pdf");

        await converter.ConvertAsync(new ConversionStep(hwpx, "hwpx", "pdf", new Preset(), new HwpxAssert.FixedPath(pdf), dir), null, TestContext.Current.CancellationToken);

        using var document = PdfDocument.Open(pdf);
        var words = document.GetPage(1).GetWords().ToDictionary(w => w.Text, w => w.BoundingBox);
        // PDF coordinates grow upwards. Before the fix the table started where "After" is, its last row below it.
        Assert.True(words["Title"].Bottom > words["InnerA"].Top, "the table starts below the title");
        Assert.True(words["InnerC"].Bottom > words["After"].Top, "the table ends above the next paragraph");
    }

    [Fact]
    public async Task The_title_of_a_title_slide_stays_above_its_subtitle_in_the_pdf()
    {
        var converter = fx.Converters.Single(c => c.Id == "layout");
        var dir = fx.NewFolder();
        var pdf = Path.Combine(dir, "title.pdf");

        await converter.ConvertAsync(new ConversionStep(TitleSlideHwpx(dir), "hwpx", "pdf", new Preset(), new HwpxAssert.FixedPath(pdf), dir), null, TestContext.Current.CancellationToken);

        using var document = PdfDocument.Open(pdf);
        var page = document.GetPage(1);
        var words = page.GetWords().ToDictionary(w => w.Text, w => w.BoundingBox);
        // PDF coordinates grow upwards. Before the fix the title's line was drawn over the subtitle's.
        Assert.True(words["Ali"].Bottom > words["Student"].Top, "the title ends above the subtitle");
        // The title's box ends at 3509963 EMU of 6858000: the baseline of its last line sits just above that.
        var boxBottom = page.Height * (1 - 3509963.0 / 6858000);
        Assert.InRange(words["Ali"].Bottom, boxBottom, boxBottom + 30);
    }

    /// <summary>
    /// PowerPoint's Title Slide in an HWPX of Filee's PPTX reader: "My Name is Ali" at 60 pt aligned to the bottom of its
    /// box, "I am a Software Engineering Student" in the box below, aligned to the top; then a slide whose title
    /// "Centred" is centred in the box it takes from the master.
    /// </summary>
    private string TitleSlideHwpx(string dir)
    {
        static string Box(int id, string placeholder, long y, long height, string anchor, int size, string text) =>
            $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"{placeholder}\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"{placeholder}\"/></p:nvPr></p:nvSpPr>" +
            $"<p:spPr><a:xfrm><a:off x=\"1524000\" y=\"{y}\"/><a:ext cx=\"9144000\" cy=\"{height}\"/></a:xfrm></p:spPr>" +
            $"<p:txBody><a:bodyPr anchor=\"{anchor}\"/><a:lstStyle/><a:p><a:pPr algn=\"ctr\"><a:buNone/></a:pPr><a:r><a:rPr lang=\"en-US\" sz=\"{size}\"/><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sp>";
        var pptx = new PptxBuilder();
        pptx.Slide(Box(20, "ctrTitle", 1122363, 2387600, "b", 6000, "My Name is Ali") +
                   Box(21, "subTitle", 3602038, 1655762, "t", 2400, "I am a Software Engineering Student"));
        pptx.Slide(pptx.Title("Centred"));
        var source = PptxReader.Read(pptx.Save(Path.Combine(dir, "title.pptx")), Path.Combine(dir, "pptx-media"));
        var hwpx = Path.Combine(dir, "title.hwpx");
        HwpxWriter.Write(source, hwpx, cancellationToken: TestContext.Current.CancellationToken);
        return hwpx;
    }

    /// <summary>
    /// The #49 form in a package of Filee's HWPX writer: "Before", then the tall outer table, with the marker of a file
    /// that rhwp's export-hwpx made of an HWP, as older versions of Filee did.
    /// </summary>
    private async Task<string> MakeFormAsync(string dir)
    {
        var hwpx = await fx.MakeHwpxAsync(dir);
        using var zip = ZipFile.Open(hwpx, ZipArchiveMode.Update);
        var entry = zip.GetEntry("Contents/section0.xml")!;
        XDocument section;
        using (var stream = entry.Open())
            section = XDocument.Load(stream);
        var setup = section.Root!.Element(Hp + "p")!.Elements(Hp + "run").First(r => r.Element(Hp + "secPr") is not null);
        section.Root.ReplaceNodes(
            new XElement(Hp + "p", ParagraphAttributes(), setup, Run(Text("Before")), Lines(0)),
            new XElement(Hp + "p", ParagraphAttributes(), Run(OuterTable(Anchor())), Lines(Step, OuterHeight + 2 * Margin)));
        entry.Delete();
        using (var stream = zip.CreateEntry("Contents/section0.xml").Open())
            section.Save(stream, SaveOptions.DisableFormatting);
        using (var writer = new StreamWriter(zip.CreateEntry("META-INF/rhwp-hwp5-origin").Open()))
            writer.Write("2:paragraph-utf16");
        return hwpx;
    }

    /// <summary>A one-cell table in the line, as tall as a form's cell: "Title", <paramref name="anchor"/>, "After".</summary>
    private static XElement OuterTable(XElement anchor) =>
        Table(40_000, OuterHeight, treatAsChar: true, 0,
            [[Paragraph(0, Text("Title")), anchor, Paragraph(UnderTable + Step, Text("After"))]]);

    /// <summary>A paragraph holding the floating table, with the line where 한글 stores it unless given.</summary>
    private static XElement Anchor(string? text = null, bool treatAsChar = false, int line = UnderTable)
    {
        var rows = new[] { "InnerA", "InnerB", "InnerC" }.Select(t => new[] { Paragraph(0, Text(t)) }).ToArray();
        return Paragraph(line, Table(30_000, RowHeight, treatAsChar, Offset, rows), text is null ? null : Text(text));
    }

    /// <summary>A one-column table, its rows <paramref name="rowHeight"/> high, placed relative to its paragraph.</summary>
    private static XElement Table(int width, int rowHeight, bool treatAsChar, int vertOffset, XElement[][] rows) =>
        new(Hp + "tbl",
            new XAttribute("id", 7), new XAttribute("zOrder", 0), new XAttribute("numberingType", "TABLE"),
            new XAttribute("textWrap", "TOP_AND_BOTTOM"), new XAttribute("textFlow", "BOTH_SIDES"), new XAttribute("lock", 0),
            new XAttribute("dropcapstyle", "None"), new XAttribute("pageBreak", "CELL"), new XAttribute("repeatHeader", 1),
            new XAttribute("rowCnt", rows.Length), new XAttribute("colCnt", 1), new XAttribute("cellSpacing", 0),
            new XAttribute("borderFillIDRef", 2), new XAttribute("noAdjust", 0),
            new XElement(Hp + "sz", new XAttribute("width", width), new XAttribute("widthRelTo", "ABSOLUTE"),
                new XAttribute("height", rows.Length * rowHeight), new XAttribute("heightRelTo", "ABSOLUTE"), new XAttribute("protect", 0)),
            new XElement(Hp + "pos", new XAttribute("treatAsChar", treatAsChar ? 1 : 0), new XAttribute("affectLSpacing", 0),
                new XAttribute("flowWithText", 1), new XAttribute("allowOverlap", 0), new XAttribute("holdAnchorAndSO", 0),
                new XAttribute("vertRelTo", "PARA"), new XAttribute("horzRelTo", "COLUMN"), new XAttribute("vertAlign", "TOP"),
                new XAttribute("horzAlign", "LEFT"), new XAttribute("vertOffset", vertOffset), new XAttribute("horzOffset", 0)),
            Margins("outMargin"), Margins("inMargin"),
            rows.Select((paragraphs, row) => new XElement(Hp + "tr", new XElement(Hp + "tc",
                new XAttribute("name", ""), new XAttribute("header", 0), new XAttribute("hasMargin", 0), new XAttribute("protect", 0),
                new XAttribute("editable", 0), new XAttribute("dirty", 0), new XAttribute("borderFillIDRef", 2),
                new XElement(Hp + "subList", new XAttribute("id", ""), new XAttribute("textDirection", "HORIZONTAL"),
                    new XAttribute("lineWrap", "BREAK"), new XAttribute("vertAlign", "TOP"), new XAttribute("linkListIDRef", 0),
                    new XAttribute("linkListNextIDRef", 0), new XAttribute("textWidth", 0), new XAttribute("textHeight", 0),
                    new XAttribute("hasTextRef", 0), new XAttribute("hasNumRef", 0), paragraphs),
                new XElement(Hp + "cellAddr", new XAttribute("colAddr", 0), new XAttribute("rowAddr", row)),
                new XElement(Hp + "cellSpan", new XAttribute("colSpan", 1), new XAttribute("rowSpan", 1)),
                new XElement(Hp + "cellSz", new XAttribute("width", width), new XAttribute("height", rowHeight)),
                Margins("cellMargin")))));

    private static XElement Margins(string name) =>
        new(Hp + name, new XAttribute("left", Margin), new XAttribute("right", Margin), new XAttribute("top", Margin), new XAttribute("bottom", Margin));

    private static XElement Paragraph(int line, params object?[] content) => new(Hp + "p", ParagraphAttributes(), Run(content), Lines(line));

    private static XElement Run(params object?[] content) => new(Hp + "run", new XAttribute("charPrIDRef", 0), content);

    private static object[] ParagraphAttributes() =>
    [
        new XAttribute("id", 0), new XAttribute("paraPrIDRef", 0), new XAttribute("styleIDRef", 0),
        new XAttribute("pageBreak", 0), new XAttribute("columnBreak", 0), new XAttribute("merged", 0),
    ];

    private static XElement Text(string text) => new(Hp + "t", text);

    /// <summary>One stored line: 1000 high (charPr 0 is 10 pt) with 800 below it (180 % line spacing).</summary>
    private static XElement Lines(int vertpos, int height = 1000) =>
        new(Hp + "linesegarray", new XElement(Hp + "lineseg",
            new XAttribute("textpos", 0), new XAttribute("vertpos", vertpos), new XAttribute("vertsize", height),
            new XAttribute("textheight", height), new XAttribute("baseline", height * 85 / 100), new XAttribute("spacing", 800),
            new XAttribute("horzpos", 0), new XAttribute("horzsize", 45_130), new XAttribute("flags", 393_216)));
}
