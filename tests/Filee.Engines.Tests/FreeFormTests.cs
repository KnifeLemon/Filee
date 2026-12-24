// Free-form shapes in the document model (HShapeKind.Path, HPath.More): shapes with holes and of several parts from Word's
// and PowerPoint's a:custGeom, ODF draw:path and RTF pSegmentInfo, read, drawn and written to DOCX, ODT, RTF, HWPX and HWP
// and read back. All files are built in code.

using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Hwp.Hwpx.Odt;
using Filee.Engines.Hwp.Hwpx.Pptx;
using Filee.Engines.Typesetting;
using SkiaSharp;
using static Filee.Engines.Tests.DocxBuilder;

namespace Filee.Engines.Tests;

public class FreeFormTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly HAnchor OnPaper = new("PAPER", "LEFT", 10000, "PAPER", "TOP", 10000, "IN_FRONT_OF_TEXT", true);

    private static HPoint Pt(int x, int y) => new(x, y);

    private static HPath Box(int left, int top, int right, int bottom) =>
        new(Pt(left, top), [new(Pt(right, top)), new(Pt(right, bottom)), new(Pt(left, bottom))], Closed: true);

    /// <summary>A frame 20000 × 10000 with a hole from (4000, 2500) to (12000, 7500); both contours turn the same way.</summary>
    private static readonly HPath Frame = Box(0, 0, 20000, 10000) with { More = [Box(4000, 2500, 12000, 7500)] };

    private static HShape Shape(HPath path, string? fill = "#C00000", HBorder? line = null) => new(HShapeKind.Path)
    {
        Width = 20000,
        Height = 10000,
        Anchor = OnPaper,
        Geometry = new HGeometry(20000, 10000, Path: path),
        Fill = fill,
        Line = line ?? new HBorder(HBorderStyle.Solid, 0.5, "#000000"),
    };

    private static HDocument Model(params HInline[] inlines)
    {
        var document = new HDocument();
        var section = new HSection();
        var paragraph = new HParagraph();
        paragraph.Inlines.AddRange(inlines);
        paragraph.Inlines.Add(new HText("text", default));
        section.Blocks.Add(paragraph);
        document.Sections.Add(section);
        return document;
    }

    private static List<T> All<T>(HDocument document) where T : HInline =>
        [.. document.Sections.SelectMany(s => s.Blocks).OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<T>()];

    private static List<HShape> Paths(HDocument document) => [.. All<HShape>(document).Where(s => s.Kind == HShapeKind.Path)];

    private const int Scale = 2;

    private static SKBitmap Page(HDocument document) =>
        SKBitmap.Decode(FileeRenderer.ToImages(document, 72 * Scale, cancellationToken: TestContext.Current.CancellationToken).First());

    /// <summary>The colour at a point of the shape (model units from its corner on the paper).</summary>
    private static SKColor At(SKBitmap page, int x, int y) => page.GetPixel((10000 + x) * Scale / 100, (10000 + y) * Scale / 100);

    /// <summary>The frame's colour round the hole and paper white in it.</summary>
    private static void AssertFrame(HDocument document, SKColor? fill = null)
    {
        using var page = Page(document);
        var color = fill ?? new SKColor(0xC0, 0, 0);
        foreach (var (x, y) in new[] { (2000, 5000), (16000, 5000), (8000, 1200), (8000, 8800) })
            Assert.Equal(color, At(page, x, y));
        Assert.Equal(SKColors.White, At(page, 8000, 5000));
        Assert.Equal(SKColors.White, At(page, 5000, 3500));
    }

    /// <summary>Two contours with four corners each, of the frame's size.</summary>
    private static void AssertFramePath(HShape shape)
    {
        var path = shape.Geometry!.Path!;
        Assert.Equal([true, true], path.Contours.Select(c => c.Closed));
        Assert.Equal([3, 3], path.Contours.Select(c => c.Segments.Count));
        Assert.Equal("#C00000", shape.Fill, StringComparer.OrdinalIgnoreCase);
        Assert.InRange(shape.Width, 19980, 20020);
        var hole = OpenPaths.Bounds(path.More![0]);
        var scale = shape.Width / (double)shape.Geometry.Width;
        Assert.InRange(hole.Left * scale, 3980, 4020);
        Assert.InRange(hole.Right * scale, 11980, 12020);
        Assert.Null(shape.Head);
    }

    [Fact]
    public void A_frame_with_a_hole_goes_through_the_docx_odt_and_rtf_writers_and_back()
    {
        var folder = fx.NewFolder();
        var model = Model(Shape(Frame));
        AssertFrame(model);

        var docx = Path.Combine(folder, "frame.docx");
        DocxWriter.Write(model, docx);
        DocxAssert.ValidPackage(docx);
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var drawn = Assert.Single(DocxAssert.Body(docx).Descendants(a + "path"));
        Assert.Equal((2, 2), (drawn.Elements(a + "moveTo").Count(), drawn.Elements(a + "close").Count()));
        var fromDocx = DocxAssert.ReadBack(docx);
        AssertFramePath(Assert.Single(Paths(fromDocx)));
        AssertFrame(fromDocx);

        var odt = Path.Combine(folder, "frame.odt");
        OdtWriter.Write(model, odt, TestContext.Current.CancellationToken);
        using (var zip = ZipFile.OpenRead(odt))
        {
            using var reader = new StreamReader(zip.GetEntry("content.xml")!.Open());
            var xml = reader.ReadToEnd();
            Assert.Contains("svg:fill-rule=\"evenodd\"", xml, StringComparison.Ordinal);
            Assert.Contains(" Z M 4000 2500 ", xml, StringComparison.Ordinal);
        }
        var fromOdt = OdtReader.Read(odt, Path.Combine(folder, "media"));
        AssertFramePath(Assert.Single(Paths(fromOdt)));
        AssertFrame(fromOdt);

        var rtf = Path.Combine(folder, "frame.rtf");
        RtfWriter.Write(model, rtf, TestContext.Current.CancellationToken);
        Assert.Contains("{\\sn pSegmentInfo}{\\sv 2;7;16384;3;24577;16384;3;24577;32768}", File.ReadAllText(rtf), StringComparison.Ordinal);
        var fromRtf = RtfReader.Read(File.ReadAllBytes(rtf), Path.Combine(folder, "media2"), DocumentLimits.Default);
        AssertFramePath(Assert.Single(Paths(fromRtf)));
        AssertFrame(fromRtf);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Hwpx_and_hwp_write_a_frame_as_one_ring_with_its_outlines_in_a_group(bool outlined)
    {
        var folder = fx.NewFolder();
        var hwpx = Path.Combine(folder, "frame.hwpx");
        HwpxWriter.Write(Model(Shape(Frame, line: outlined ? null : HBorder.None)), hwpx, cancellationToken: TestContext.Current.CancellationToken);
        XNamespace hp = "http://www.hancom.co.kr/hwpml/2011/paragraph";
        XNamespace hc = "http://www.hancom.co.kr/hwpml/2011/core";
        using (var zip = ZipFile.OpenRead(hwpx))
        {
            using var stream = zip.GetEntry("Contents/section0.xml")!.Open();
            var section = XDocument.Load(stream);
            Assert.Equal(outlined ? 1 : 0, section.Descendants(hp + "container").Count());
            var polygons = section.Descendants(hp + "polygon").ToList();
            Assert.Equal(outlined ? 3 : 1, polygons.Count);
            // The ring: round the frame, over to the hole, round it and back.
            Assert.Equal(5 + 5 + 1, polygons[0].Elements(hc + "pt").Count());
            Assert.Single(section.Descendants(hc + "winBrush"), b => (string?)b.Attribute("faceColor") == "#C00000");
            if (outlined)
            {
                var offset = polygons[2].Element(hp + "offset")!;
                Assert.Equal(("4000", "2500"), ((string?)offset.Attribute("x"), (string?)offset.Attribute("y")));
            }
        }
        void Check(HDocument read, HDocument forLayout)
        {
            Assert.Equal(outlined ? 3 : 1, Paths(read).Count);
            AssertFrame(read);
            AssertFrame(forLayout);
            using var page = Page(read);
            // The outlines of the frame and of the hole, and no line between them.
            Assert.Equal(outlined, At(page, 8000, 0).Red < 128);
            Assert.Equal(outlined, At(page, 4000, 5000).Red < 128);
            Assert.Equal(new SKColor(0xC0, 0, 0), At(page, 2000, 1250));
        }
        Check(HwpxReader.Read(hwpx, Path.Combine(folder, "a")), HwpxReader.ReadForLayout(hwpx, Path.Combine(folder, "b")));
        var hwp = Path.ChangeExtension(hwpx, ".hwp");
        HwpxToHwp.Write(hwpx, hwp);
        Check(HwpReader.Read(hwp, Path.Combine(folder, "c")), HwpReader.ReadForLayout(hwp, Path.Combine(folder, "d")));
    }

    [Fact]
    public void A_non_zero_path_keeps_its_rule_in_odt_and_its_look_in_the_others()
    {
        // Both contours turn the same way: non-zero, the inner one is no hole.
        var folder = fx.NewFolder();
        var model = Model(Shape(Frame with { NonZero = true }, line: HBorder.None));
        void Full(HDocument document)
        {
            using var page = Page(document);
            Assert.Equal(new SKColor(0xC0, 0, 0), At(page, 8000, 5000));
            Assert.Equal(new SKColor(0xC0, 0, 0), At(page, 2000, 5000));
        }
        Full(model);

        var odt = Path.Combine(folder, "full.odt");
        OdtWriter.Write(model, odt, TestContext.Current.CancellationToken);
        var fromOdt = OdtReader.Read(odt, Path.Combine(folder, "media"));
        Assert.True(Assert.Single(Paths(fromOdt)).Geometry!.Path!.NonZero);
        Full(fromOdt);

        var docx = Path.Combine(folder, "full.docx");
        DocxWriter.Write(model, docx);
        Full(DocxAssert.ReadBack(docx));
        var hwpx = Path.Combine(folder, "full.hwpx");
        HwpxWriter.Write(model, hwpx, cancellationToken: TestContext.Current.CancellationToken);
        Full(HwpxReader.Read(hwpx, Path.Combine(folder, "a")));
        var rtf = Path.Combine(folder, "full.rtf");
        RtfWriter.Write(model, rtf, TestContext.Current.CancellationToken);
        Full(RtfReader.Read(File.ReadAllBytes(rtf), Path.Combine(folder, "media2"), DocumentLimits.Default));
    }

    // ───────────────────────── Files from the applications ─────────────────────────

    private const string Horizontal = "<wp:positionH relativeFrom=\"page\"><wp:posOffset>1270000</wp:posOffset></wp:positionH>";
    private const string Vertical = "<wp:positionV relativeFrom=\"page\"><wp:posOffset>1270000</wp:posOffset></wp:positionV>";

    /// <summary>A closed box as path commands, its corners in turn.</summary>
    private static string Rect(int left, int top, int right, int bottom) =>
        $"<a:moveTo><a:pt x=\"{left}\" y=\"{top}\"/></a:moveTo><a:lnTo><a:pt x=\"{right}\" y=\"{top}\"/></a:lnTo><a:lnTo><a:pt x=\"{right}\" y=\"{bottom}\"/></a:lnTo><a:lnTo><a:pt x=\"{left}\" y=\"{bottom}\"/></a:lnTo><a:close/>";

    /// <summary>The frame in a path space of 200 × 100.</summary>
    private static readonly string FrameCommands = Rect(0, 0, 200, 100) + Rect(40, 25, 120, 75);

    private const string RedFill = "<a:solidFill><a:srgbClr val=\"C00000\"/></a:solidFill>";
    private const string BlackLine = "<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"000000\"/></a:solidFill></a:ln>";

    private static string WordShape(string paths, string rest = RedFill + BlackLine, string flip = "") =>
        $"<wps:wsp><wps:cNvSpPr/><wps:spPr><a:xfrm{flip}><a:off x=\"0\" y=\"0\"/><a:ext cx=\"2540000\" cy=\"1270000\"/></a:xfrm>" +
        $"<a:custGeom><a:avLst/><a:gdLst/><a:ahLst/><a:cxnLst/><a:rect l=\"l\" t=\"t\" r=\"r\" b=\"b\"/><a:pathLst>{paths}</a:pathLst></a:custGeom>{rest}</wps:spPr><wps:bodyPr/></wps:wsp>";

    private HDocument Word(params string[] shapes)
    {
        var builder = new DocxBuilder();
        builder.Paragraph(P(string.Concat(shapes.Select(s => Anchor(ShapeUri, s, 2540000, 1270000, Horizontal, Vertical, "<wp:wrapNone/>"))) + R("text")));
        var path = builder.Save(Path.Combine(fx.NewFolder(), "free.docx"));
        return DocxReader.Read(path, Path.Combine(Path.GetDirectoryName(path)!, "media"));
    }

    [Fact]
    public void Word_draws_the_paths_of_a_free_form_each_with_its_own_fill_and_outline()
    {
        // The inside and the outline as two paths, as converters write one shape: one path in the model.
        var paired = Word(WordShape($"<a:path w=\"200\" h=\"100\" stroke=\"0\">{FrameCommands}</a:path><a:path w=\"200\" h=\"100\" fill=\"none\">{FrameCommands}</a:path>"));
        AssertFramePath(Assert.Single(Paths(paired)));
        AssertFrame(paired);

        // Two paths apart: one with both contours. Over each other: the hole of one is not cut by the other, so both stay.
        var apart = Assert.Single(Paths(Word(WordShape($"<a:path w=\"200\" h=\"100\">{Rect(0, 0, 50, 100)}</a:path><a:path w=\"200\" h=\"100\">{Rect(100, 0, 200, 100)}</a:path>"))));
        Assert.Equal(2, apart.Geometry!.Path!.Contours.Count());
        var over = Word(WordShape($"<a:path w=\"200\" h=\"100\">{Rect(0, 0, 200, 100)}</a:path><a:path w=\"200\" h=\"100\" fill=\"darken\">{Rect(40, 25, 120, 75)}</a:path>"));
        var layers = Paths(over);
        Assert.Equal(["#C00000", "#730000"], layers.Select(l => l.Fill));
        using var page = Page(over);
        Assert.Equal(new SKColor(0x73, 0, 0), At(page, 8000, 5000));
        Assert.Equal(new SKColor(0xC0, 0, 0), At(page, 2000, 5000));
    }

    [Fact]
    public void An_open_free_form_with_a_fill_is_its_inside_and_its_line()
    {
        const string Vee = "<a:moveTo><a:pt x=\"0\" y=\"0\"/></a:moveTo><a:lnTo><a:pt x=\"100\" y=\"100\"/></a:lnTo><a:lnTo><a:pt x=\"200\" y=\"0\"/></a:lnTo>";
        var document = Word(WordShape($"<a:path w=\"200\" h=\"100\">{Vee}</a:path>"));

        var layers = Paths(document);
        Assert.Equal([true, false], layers.Select(l => l.Geometry!.Path!.Closed));
        Assert.Equal([false, true], layers.Select(l => l.Line.Style != HBorderStyle.None));
        using var page = Page(document);
        Assert.Equal(new SKColor(0xC0, 0, 0), At(page, 10000, 3000));
        // Filled up to the side between its ends, which has no line.
        Assert.Equal(new SKColor(0xC0, 0, 0), At(page, 10000, 100));
        // Without a fill it stays one line.
        Assert.False(Assert.Single(Paths(Word(WordShape($"<a:path w=\"200\" h=\"100\">{Vee}</a:path>", BlackLine)))).Geometry!.Path!.Closed);
    }

    [Fact]
    public void A_slides_free_form_is_its_path_not_a_rectangle()
    {
        var pptx = new PptxBuilder();
        pptx.Slide("<p:sp><p:nvSpPr><p:cNvPr id=\"6\" name=\"Frame\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>" +
                   "<a:xfrm flipH=\"1\"><a:off x=\"1270000\" y=\"1270000\"/><a:ext cx=\"2540000\" cy=\"1270000\"/></a:xfrm>" +
                   $"<a:custGeom><a:pathLst><a:path w=\"200\" h=\"100\">{Rect(0, 0, 200, 100)}{Rect(80, 25, 160, 75)}</a:path></a:pathLst></a:custGeom>{RedFill}{BlackLine}</p:spPr></p:sp>");
        var folder = fx.NewFolder();

        var read = PptxReader.Read(pptx.Save(Path.Combine(folder, "frame.pptx")), Path.Combine(folder, "media"));

        // Mirrored: the hole where the frame has it.
        AssertFramePath(Assert.Single(Paths(read)));
        AssertFrame(read);
    }

    [Fact]
    public void Odt_reads_paths_of_several_contours_by_their_fill_rule()
    {
        static string Style(string name, string more) =>
            $"<style:style style:name=\"{name}\" style:family=\"graphic\"><style:graphic-properties draw:stroke=\"none\" draw:fill=\"solid\" draw:fill-color=\"#c00000\"{more} style:horizontal-rel=\"page\" style:vertical-rel=\"page\" style:wrap=\"run-through\"/></style:style>";
        const string Box = "text:anchor-type=\"paragraph\" svg:x=\"100pt\" svg:y=\"100pt\" svg:width=\"200pt\" svg:height=\"100pt\" svg:viewBox=\"0 0 200 100\" svg:d=\"M0 0H200V100H0Z M40 25H120V75H40Z\"/>";
        HDocument Read(string style) => OdtReader.Read(new OdtBuilder
        {
            ContentStyles = Style("gr1", "") + Style("gr2", " svg:fill-rule=\"nonzero\""),
            Body = $"<text:p><draw:path draw:style-name=\"{style}\" {Box}</text:p>",
        }.Save(Path.Combine(fx.NewFolder(), "paths.odt")), fx.NewFolder());

        var hole = Read("gr1");
        AssertFramePath(Assert.Single(Paths(hole)));
        AssertFrame(hole);
        var full = Read("gr2");
        Assert.True(Assert.Single(Paths(full)).Geometry!.Path!.NonZero);
        using var page = Page(full);
        Assert.Equal(new SKColor(0xC0, 0, 0), At(page, 8000, 5000));
    }

    [Fact]
    public void Rtf_reads_free_forms_with_several_moves()
    {
        static string Property(string name, string value) => $"{{\\sp{{\\sn {name}}}{{\\sv {value}}}}}";
        HDocument Read(string segments, int count = 8) => RtfReader.Read(Encoding.ASCII.GetBytes(
            "{\\rtf1\\ansi\\pard\\plain {\\shp{\\*\\shpinst\\shpleft2000\\shptop2000\\shpright6000\\shpbottom4000\\shpbxpage\\shpbypage\\shpwr3" +
            Property("shapeType", "0") + Property("geoRight", "200") + Property("geoBottom", "100") + Property("fillColor", "192") +
            Property("pVerticies", $"8;{count};(0,0);(200,0);(200,100);(0,100);(40,25);(120,25);(120,75);(40,75)") + Property("pSegmentInfo", segments) +
            "}}after\\par}"), fx.NewFolder(), DocumentLimits.Default);

        var frame = Read("2;8;16384;3;24577;32768;16384;3;24577;32768");
        AssertFramePath(Assert.Single(Paths(frame)));
        AssertFrame(frame);
        // A move without its point: the shape is damaged and left out.
        Assert.Empty(Paths(Read("2;9;16384;3;24577;16384;3;24577;16384;1;32768")));
    }

    // ───────────────────────── With text ─────────────────────────

    private static readonly HInsets Inner = new(1000, 9000, 3000, 2000);

    private static HTextBox Label(HPath path, string text = "Inside", string? fill = "#C00000")
    {
        var box = new HTextBox
        {
            Width = 20000,
            Height = 10000,
            Anchor = OnPaper,
            Shape = HShapeKind.Path,
            Geometry = new HGeometry(20000, 10000, Path: path),
            Fill = fill,
            Line = new HBorder(HBorderStyle.Solid, 0.5, "#000000"),
            Padding = Inner,
            VerticalAlign = HVerticalAlign.Center,
            Head = path.Filled ? null : new HArrow(HArrowKind.Triangle),
        };
        var paragraph = new HParagraph();
        paragraph.Inlines.Add(new HText(text, default));
        box.Blocks.Add(paragraph);
        return box;
    }

    private static string TextOf(HTextBox box) =>
        string.Concat(box.Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HText>().Select(t => t.Text));

    /// <summary>The model written in each format and read back: DOCX, ODT, RTF, HWPX and HWP.</summary>
    private IEnumerable<(string Format, HDocument Document)> RoundTrips(HDocument model)
    {
        var folder = fx.NewFolder();
        string At(string name) => Path.Combine(folder, name);
        DocxWriter.Write(model, At("a.docx"));
        DocxAssert.ValidPackage(At("a.docx"));
        yield return ("docx", DocxAssert.ReadBack(At("a.docx")));
        OdtWriter.Write(model, At("a.odt"), TestContext.Current.CancellationToken);
        yield return ("odt", OdtReader.Read(At("a.odt"), At("m1")));
        RtfWriter.Write(model, At("a.rtf"), TestContext.Current.CancellationToken);
        yield return ("rtf", RtfReader.Read(File.ReadAllBytes(At("a.rtf")), At("m2"), DocumentLimits.Default));
        HwpxWriter.Write(model, At("a.hwpx"), cancellationToken: TestContext.Current.CancellationToken);
        yield return ("hwpx", HwpxReader.Read(At("a.hwpx"), At("m3")));
        HwpxToHwp.Write(At("a.hwpx"), At("a.hwp"));
        yield return ("hwp", HwpReader.Read(At("a.hwp"), At("m4")));
    }

    [Fact]
    public void A_free_form_with_text_keeps_its_outline_and_its_text_in_every_format()
    {
        // An arrow, and the frame with a hole.
        var arrow = new HPath(Pt(0, 3000), [new(Pt(12000, 3000)), new(Pt(12000, 0)), new(Pt(20000, 5000)), new(Pt(12000, 10000)), new(Pt(12000, 7000)), new(Pt(0, 7000))], Closed: true);
        foreach (var (format, read) in RoundTrips(Model(Label(arrow))))
        {
            var box = Assert.Single(All<HTextBox>(read));
            Assert.True(box.Shape == HShapeKind.Path && box.Geometry?.Path is { Closed: true, Segments.Count: 6 }, format);
            Assert.Equal("Inside", TextOf(box));
            Assert.Equal((Inner, HVerticalAlign.Center), (box.Padding, box.VerticalAlign));
            Assert.Equal("#C00000", box.Fill, StringComparer.OrdinalIgnoreCase);
            using var page = Page(read);
            Assert.Equal(new SKColor(0xC0, 0, 0), At(page, 17000, 5000));
            Assert.Equal(SKColors.White, At(page, 3000, 1000));
        }
        foreach (var (format, read) in RoundTrips(Model(Label(Frame))))
        {
            var box = Assert.Single(All<HTextBox>(read));
            Assert.True("Inside" == TextOf(box) && Inner == box.Padding, format);
            using var page = Page(read);
            Assert.Equal(new SKColor(0xC0, 0, 0), At(page, 16000, 5000));
            Assert.Equal(SKColors.White, At(page, 11000, 7000));
        }
    }

    [Fact]
    public void Word_keeps_the_outline_of_a_free_form_with_text()
    {
        var shape = WordShape($"<a:path w=\"200\" h=\"100\">{FrameCommands}</a:path>", flip: " flipH=\"1\"")
            .Replace("<a:rect l=\"l\" t=\"t\" r=\"r\" b=\"b\"/>", "<a:rect l=\"508000\" t=\"317500\" r=\"1524000\" b=\"952500\"/>", StringComparison.Ordinal)
            .Replace("<wps:bodyPr/>", $"<wps:txbx><w:txbxContent>{P(R("In the hole"))}</w:txbxContent></wps:txbx><wps:bodyPr lIns=\"0\" tIns=\"0\" rIns=\"12700\" bIns=\"0\"/>", StringComparison.Ordinal);

        var box = Assert.Single(All<HTextBox>(Word(shape)));

        Assert.Equal((HShapeKind.Path, "In the hole"), (box.Shape, TextOf(box)));
        // The text rectangle of the geometry, mirrored with it, plus the body's own insets.
        Assert.Equal(new HInsets(8000, 4100, 2500, 2500), box.Padding);
        var hole = OpenPaths.Bounds(Assert.Single(box.Geometry!.Path!.More!));
        Assert.Equal((8000, 16000), (hole.Left, hole.Right));

        // An outline that isn't read (too many pieces) still leaves the text, without a border.
        var many = string.Concat(Enumerable.Repeat(Rect(0, 0, 200, 100), 3000));
        var plain = Assert.Single(All<HTextBox>(Word(shape.Replace(FrameCommands, many, StringComparison.Ordinal))));
        Assert.Equal((HShapeKind.Rectangle, "In the hole", HBorderStyle.None), (plain.Shape, TextOf(plain), plain.Line.Style));
    }

    [Fact]
    public void A_slides_free_form_with_text_is_a_text_box_in_its_outline()
    {
        var pptx = new PptxBuilder();
        pptx.Slide("<p:sp><p:nvSpPr><p:cNvPr id=\"6\" name=\"Frame\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr>" +
                   "<a:xfrm><a:off x=\"1270000\" y=\"1270000\"/><a:ext cx=\"2540000\" cy=\"1270000\"/></a:xfrm>" +
                   $"<a:custGeom><a:pathLst><a:path w=\"200\" h=\"100\">{FrameCommands}</a:path></a:pathLst></a:custGeom>{RedFill}{BlackLine}</p:spPr>" +
                   "<p:txBody><a:bodyPr/><a:p><a:r><a:t>On the frame</a:t></a:r></a:p></p:txBody></p:sp>");
        var folder = fx.NewFolder();

        var box = Assert.Single(All<HTextBox>(PptxReader.Read(pptx.Save(Path.Combine(folder, "frame.pptx")), Path.Combine(folder, "media"))));

        Assert.Equal((HShapeKind.Path, "On the frame", "#C00000"), (box.Shape, TextOf(box), box.Fill?.ToUpperInvariant()));
        Assert.Equal(2, box.Geometry!.Path!.Contours.Count());
    }

    [Theory]
    [InlineData("draw:polygon", "draw:points=\"0,0 200,0 200,100 0,100\"", true)]
    [InlineData("draw:polyline", "draw:points=\"0,0 200,0 200,100\"", false)]
    [InlineData("draw:path", "svg:d=\"M0 0H200V100H0Z M40 25H120V75H40Z\"", true)]
    public void Odt_keeps_the_text_of_paths_and_polygons(string element, string data, bool filled)
    {
        var read = OdtReader.Read(new OdtBuilder
        {
            ContentStyles = "<style:style style:name=\"gr1\" style:family=\"graphic\"><style:graphic-properties draw:stroke=\"solid\" draw:fill=\"solid\" draw:fill-color=\"#c00000\" fo:padding=\"3pt\" draw:textarea-vertical-align=\"middle\"/></style:style>",
            Body = $"<text:p><{element} draw:style-name=\"gr1\" text:anchor-type=\"paragraph\" svg:x=\"10pt\" svg:y=\"10pt\" svg:width=\"200pt\" svg:height=\"100pt\" svg:viewBox=\"0 0 200 100\" {data}><text:p>Label</text:p></{element}>" +
                   $"<{element} draw:style-name=\"gr1\" text:anchor-type=\"paragraph\" svg:x=\"10pt\" svg:y=\"200pt\" svg:width=\"200pt\" svg:height=\"100pt\" svg:viewBox=\"0 0 200 100\" {data}><text:p/></{element}></text:p>",
        }.Save(Path.Combine(fx.NewFolder(), "labels.odt")), fx.NewFolder());

        var box = Assert.Single(All<HTextBox>(read));
        Assert.Equal((HShapeKind.Path, "Label", HVerticalAlign.Center), (box.Shape, TextOf(box), box.VerticalAlign));
        Assert.Equal(new HInsets(300, 300, 300, 300), box.Padding);
        Assert.Equal((filled, filled), (box.Geometry!.Path!.Filled, box.Fill is not null));
        // An empty paragraph is no text: a shape.
        Assert.Single(Paths(read));
    }

    // ───────────────────────── 한글's curves and arcs ─────────────────────────

    /// <summary>An HWPX file whose one shape, 20000 × 10000, is <paramref name="element"/> with <paramref name="content"/> in place of a polygon.</summary>
    private string Hancom(string element, string attributes, string content, string text = "", bool fill = true)
    {
        var folder = fx.NewFolder();
        var hwpx = Path.Combine(folder, "shape.hwpx");
        HwpxWriter.Write(Model(Shape(Box(0, 0, 20000, 10000), fill ? "#C00000" : null)), hwpx, cancellationToken: TestContext.Current.CancellationToken);
        using var zip = ZipFile.Open(hwpx, ZipArchiveMode.Update);
        var entry = zip.GetEntry("Contents/section0.xml")!;
        string xml;
        using (var reader = new StreamReader(entry.Open()))
            xml = reader.ReadToEnd();
        xml = System.Text.RegularExpressions.Regex.Replace(xml, "(<hc:pt [^>]*/>)+", text + content)
            .Replace("<hp:polygon ", $"<hp:{element} {attributes} ", StringComparison.Ordinal).Replace("</hp:polygon>", $"</hp:{element}>", StringComparison.Ordinal)
            .Replace("headStyle=\"NORMAL\"", "headStyle=\"ARROW\"", StringComparison.Ordinal)
            .Replace("<hp:t>text</hp:t>", "<hp:t></hp:t>", StringComparison.Ordinal);
        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry("Contents/section0.xml").Open());
        writer.Write(xml);
        return hwpx;
    }

    private static string Seg(string type, int x1, int y1, int x2, int y2) => $"<hp:seg type=\"{type}\" x1=\"{x1}\" y1=\"{y1}\" x2=\"{x2}\" y2=\"{y2}\"/>";

    private static string ArcPoints(int x1, int y1, int x2, int y2) =>
        $"<hc:center x=\"10000\" y=\"5000\"/><hc:ax1 x=\"{x1}\" y=\"{y1}\"/><hc:ax2 x=\"{x2}\" y=\"{y2}\"/>";

    /// <summary>The two pages show the same (edges may differ by their smoothing).</summary>
    private static void AssertAlike(HDocument expected, HDocument actual, string format = "read")
    {
        using var a = Page(expected);
        using var b = Page(actual);
        Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
        var different = 0;
        for (var y = 0; y < a.Height; y++)
        {
            for (var x = 0; x < a.Width; x++)
            {
                var (p, q) = (a.GetPixel(x, y), b.GetPixel(x, y));
                if (Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) > 200)
                    different++;
            }
        }
        Assert.True(different <= 60, $"{format}: {different} pixels differ");
    }

    [Theory]
    [InlineData("curve", true)]
    [InlineData("curve", false)]
    [InlineData("PIE", true)]
    [InlineData("CHORD", true)]
    [InlineData("NORMAL", false)]
    public void Curves_and_arcs_of_hwpx_are_paths_that_look_the_same_in_every_format(string kind, bool closed)
    {
        var curve = Seg("CURVE", 0, 5000, 10000, 0) + Seg("CURVE", 10000, 0, 20000, 5000) + Seg("LINE", 20000, 5000, 10000, 10000) + (closed ? Seg("CURVE", 10000, 10000, 0, 5000) : "");
        var hwpx = kind == "curve" ? Hancom("curve", "", curve) : Hancom("arc", $"type=\"{kind}\"", ArcPoints(10000, 0, 0, 5000));

        var read = HwpxReader.Read(hwpx, fx.NewFolder());

        // An open one that is filled is its inside and its line, with the line's arrowhead.
        var paths = Paths(read);
        Assert.Equal(closed ? [true] : [true, false], paths.Select(p => p.Geometry!.Path!.Closed));
        Assert.Equal(!closed, paths[^1].Head is not null);
        Assert.Equal("#C00000", paths[0].Fill);
        Assert.Equal(closed, paths[0].Line.Style != HBorderStyle.None);
        var layout = HwpxReader.ReadForLayout(hwpx, fx.NewFolder());
        Assert.Contains(All<HShape>(layout), s => s.Kind is HShapeKind.Curve or HShapeKind.Arc);
        AssertAlike(layout, read);
        foreach (var (format, document) in RoundTrips(read))
            AssertAlike(layout, document, format);
    }

    [Fact]
    public void An_arc_runs_counterclockwise_from_its_first_axis_point()
    {
        // From the top to the left: the quarter at the top left.
        var path = Assert.Single(Paths(HwpxReader.Read(Hancom("arc", "type=\"NORMAL\"", ArcPoints(10000, 0, 0, 5000), fill: false), fx.NewFolder()))).Geometry!.Path!;

        Assert.False(path.Closed);
        Assert.Equal((Pt(10000, 0), Pt(0, 5000)), (path.Start, path.End));
        Assert.All(OpenPaths.Points(path), p => Assert.True(p is { X: >= 0 and <= 10000, Y: >= 0 and <= 5000 }));
    }

    [Fact]
    public void Curves_with_text_keep_both_and_damaged_ones_keep_the_text()
    {
        const string text = "<hp:drawText lastWidth=\"20000\" name=\"\" editable=\"0\"><hp:subList id=\"\" textDirection=\"HORIZONTAL\" lineWrap=\"BREAK\" vertAlign=\"CENTER\"><hp:p id=\"1\" paraPrIDRef=\"0\" styleIDRef=\"0\"><hp:run charPrIDRef=\"0\"><hp:t>Label</hp:t></hp:run></hp:p></hp:subList><hp:textMargin left=\"283\" right=\"283\" top=\"283\" bottom=\"283\"/></hp:drawText>";
        HDocument Read(string content) => HwpxReader.Read(Hancom("curve", "", content, text), fx.NewFolder());

        var closed = Assert.Single(All<HTextBox>(Read(Seg("LINE", 0, 0, 20000, 0) + Seg("LINE", 20000, 0, 10000, 10000) + Seg("LINE", 10000, 10000, 0, 0))));
        Assert.Equal((HShapeKind.Path, "Label", "#C00000"), (closed.Shape, TextOf(closed), closed.Fill));
        var open = Read(Seg("LINE", 0, 0, 20000, 0) + Seg("LINE", 20000, 0, 10000, 10000));
        Assert.Equal("#C00000", Assert.Single(Paths(open)).Fill);
        var line = Assert.Single(All<HTextBox>(open));
        Assert.Equal((HShapeKind.Path, "Label", null), (line.Shape, TextOf(line), line.Fill));
        Assert.NotNull(line.Head);
        foreach (var (format, document) in RoundTrips(Model(line)))
            Assert.True(Assert.Single(All<HTextBox>(document)) is { Shape: HShapeKind.Path, Head: not null, Geometry.Path: { Closed: false, Segments.Count: 2 } }, format);

        var many = Assert.Single(All<HTextBox>(Read(string.Concat(Enumerable.Repeat(Seg("CURVE", 0, 0, 20000, 10000), 5000)))));
        Assert.Equal((HShapeKind.Rectangle, "Label"), (many.Shape, TextOf(many)));
        Assert.Empty(Paths(HwpxReader.Read(Hancom("curve", "", ""), fx.NewFolder())));
    }

    // ───────────────────────── Connectors ─────────────────────────

    [Theory]
    [InlineData("bentConnector2", "standard", "STROKE_ONEWAY")]
    [InlineData("bentConnector3", "standard", "STROKE_ONEWAY", 25000)]
    [InlineData("bentConnector4", "standard", "STROKE_ONEWAY", 60000, 30000)]
    [InlineData("bentConnector5", "standard", "STROKE_ONEWAY", 20000, 70000, 80000)]
    [InlineData("curvedConnector2", "curve", "ARC_ONEWAY")]
    [InlineData("curvedConnector3", "curve", "ARC_ONEWAY", 40000)]
    [InlineData("curvedConnector4", "curve", "ARC_ONEWAY", 60000, 30000)]
    [InlineData("curvedConnector5", "curve", "ARC_ONEWAY", 20000, 70000, 80000)]
    public void A_connector_stays_a_connector_in_odt_hwpx_and_back_in_word(string preset, string odfType, string hancomType, params int[] adjust)
    {
        var guides = adjust.Select((value, i) => (Name: $"adj{i + 1}", Value: value)).ToList();
        var geometry = OpenPaths.PresetGeometry(preset, 20000, 10000, guides.ToDictionary(g => g.Name, g => $"val {g.Value}"), flipHorizontal: true, flipVertical: false)!;
        var model = Model(new HShape(HShapeKind.Path)
        {
            Width = 20000,
            Height = 10000,
            Anchor = OnPaper,
            Geometry = geometry,
            Line = new HBorder(HBorderStyle.Solid, 0.5, "#000000"),
            Tail = new HArrow(HArrowKind.Triangle),
        });
        var folder = fx.NewFolder();
        void Check(HShape shape)
        {
            Assert.Equal((preset, true, false), (shape.Geometry!.Connector!.Preset, shape.Geometry.Connector.FlipHorizontal, shape.Geometry.Connector.FlipVertical));
            Assert.All(shape.Geometry.Connector.Adjust.Zip(guides), a => Assert.InRange(a.First.Value, a.Second.Value - 50, a.Second.Value + 50));
            Assert.Equal(guides.Count, shape.Geometry.Connector.Adjust.Count);
            Assert.All(OpenPaths.Points(shape.Geometry.Path!).Zip(OpenPaths.Points(geometry.Path!)),
                p => Assert.True(Math.Abs(p.First.X - p.Second.X) <= 3 && Math.Abs(p.First.Y - p.Second.Y) <= 3));
            Assert.Equal((null, HArrowKind.Triangle), (shape.Head, shape.Tail!.Kind));
        }

        var odt = Path.Combine(folder, "a.odt");
        OdtWriter.Write(model, odt, TestContext.Current.CancellationToken);
        XNamespace draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
        var connector = Assert.Single(Part(odt, "content.xml").Descendants(draw + "connector"));
        Assert.Equal(odfType, (string?)connector.Attribute(draw + "type"));
        var fromOdt = OdtReader.Read(odt, fx.NewFolder());
        Check(Assert.Single(Paths(fromOdt)));

        var hwpx = Path.Combine(folder, "a.hwpx");
        HwpxWriter.Write(fromOdt, hwpx, cancellationToken: TestContext.Current.CancellationToken);
        XNamespace hp = "http://www.hancom.co.kr/hwpml/2011/paragraph";
        Assert.Equal(hancomType, (string?)Assert.Single(Part(hwpx, "Contents/section0.xml").Descendants(hp + "connectLine")).Attribute("type"));
        var fromHwpx = HwpxReader.Read(hwpx, fx.NewFolder());
        Check(Assert.Single(Paths(fromHwpx)));

        var docx = Path.Combine(folder, "a.docx");
        DocxWriter.Write(fromHwpx, docx);
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        Assert.Equal(preset, (string?)Assert.Single(DocxAssert.Body(docx).Descendants(a + "prstGeom")).Attribute("prst"));
        Check(Assert.Single(Paths(DocxAssert.ReadBack(docx))));
    }

    private static XDocument Part(string package, string name)
    {
        using var zip = ZipFile.OpenRead(package);
        using var stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream);
    }

    [Fact]
    public void Arrowheads_come_from_the_line_style_of_the_theme()
    {
        static string Line(int id, string preset, string style, string ln = "") =>
            $"<p:cxnSp><p:nvCxnSpPr><p:cNvPr id=\"{id}\" name=\"C\"/><p:cNvCxnSpPr/><p:nvPr/></p:nvCxnSpPr><p:spPr><a:xfrm><a:off x=\"0\" y=\"{id * 500000}\"/><a:ext cx=\"2540000\" cy=\"400000\"/></a:xfrm>" +
            $"<a:prstGeom prst=\"{preset}\"><a:avLst/></a:prstGeom>{ln}</p:spPr><p:style><a:lnRef idx=\"{style}\"><a:srgbClr val=\"000000\"/></a:lnRef></p:style></p:cxnSp>";
        var pptx = new PptxBuilder();
        pptx.Slide(Line(2, "straightConnector1", "2") + Line(3, "bentConnector3", "2") + Line(4, "straightConnector1", "1")
            + Line(5, "line", "2", "<a:ln w=\"12700\"><a:headEnd type=\"none\"/><a:tailEnd type=\"oval\"/></a:ln>") + Line(6, "line", "9"));
        var folder = fx.NewFolder();
        var path = pptx.Save(Path.Combine(folder, "theme.pptx"));
        SetLineStyles(path, "<a:ln w=\"6350\"/><a:ln w=\"12700\"><a:headEnd type=\"diamond\"/><a:tailEnd type=\"stealth\" w=\"lg\" len=\"sm\"/></a:ln>");

        // The slide's background is a rectangle.
        var lines = All<HShape>(PptxReader.Read(path, Path.Combine(folder, "media"))).Where(s => s.Kind is HShapeKind.Line or HShapeKind.Path);

        var stealth = new HArrow(HArrowKind.Stealth, HArrowSize.Large, HArrowSize.Small);
        Assert.Equal([(new HArrow(HArrowKind.Diamond), stealth), (new HArrow(HArrowKind.Diamond), stealth), (null, null), (null, new HArrow(HArrowKind.Oval)), (null, null)],
            lines.Select(l => (l.Head, l.Tail)));
    }

    /// <summary>Puts line styles into the theme of a presentation or document.</summary>
    private static void SetLineStyles(string package, string styles)
    {
        using var zip = ZipFile.Open(package, ZipArchiveMode.Update);
        var entry = zip.Entries.First(e => e.FullName.Contains("/theme/theme", StringComparison.Ordinal));
        string xml;
        using (var reader = new StreamReader(entry.Open()))
            xml = reader.ReadToEnd();
        var name = entry.FullName;
        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(xml.Replace("<a:lnStyleLst/>", $"<a:lnStyleLst>{styles}</a:lnStyleLst>", StringComparison.Ordinal));
    }

    [Fact]
    public void A_connector_no_preset_draws_keeps_its_route()
    {
        // Leaves downwards, bends outside the box of its ends, and slants: each is a connector without a preset.
        foreach (var (d, type) in new[] { ("M1000 1000v1000h4000v1000", "standard"), ("M1000 1000h5000v2000h-1000", "standard"), ("M1000 1000l1000 200 2000 1600 1000 200", "lines") })
        {
            var folder = fx.NewFolder();
            var read = OdtReader.Read(new OdtBuilder
            {
                Body = $"<text:p><draw:connector text:anchor-type=\"paragraph\" svg:x1=\"1cm\" svg:y1=\"1cm\" svg:x2=\"5cm\" svg:y2=\"3cm\" svg:d=\"{d}\"/></text:p>",
            }.Save(Path.Combine(folder, "in.odt")), folder);
            var shape = Assert.Single(Paths(read));
            Assert.NotNull(shape.Geometry!.Connector);
            Assert.Null(shape.Geometry.Connector.Preset);

            var odt = Path.Combine(folder, "out.odt");
            OdtWriter.Write(read, odt, TestContext.Current.CancellationToken);
            XNamespace draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
            Assert.Equal(type, (string?)Assert.Single(Part(odt, "content.xml").Descendants(draw + "connector")).Attribute(draw + "type"));
            var again = Assert.Single(Paths(OdtReader.Read(odt, folder)));
            Assert.All(OpenPaths.Points(again.Geometry!.Path!).Zip(OpenPaths.Points(shape.Geometry.Path!)),
                p => Assert.True(Math.Abs(p.First.X - p.Second.X) <= 2 && Math.Abs(p.First.Y - p.Second.Y) <= 2));
            // Word gets the route as a free-form.
            var docx = Path.Combine(folder, "out.docx");
            DocxWriter.Write(read, docx);
            Assert.Equal(shape.Geometry.Path!.Segments.Count, Assert.Single(Paths(DocxAssert.ReadBack(docx))).Geometry!.Path!.Segments.Count);
        }
    }

    [Fact]
    public void Free_forms_with_too_many_contours_are_left_out_quickly()
    {
        var many = string.Concat(Enumerable.Range(0, 3000).Select(i => Rect(i % 200, i % 90, i % 200 + 5, i % 90 + 5)));
        Assert.Empty(Paths(Word(WordShape($"<a:path w=\"200\" h=\"100\">{many}</a:path>"))));
        // As many separate paths: also counted together.
        var paths = string.Concat(Enumerable.Repeat($"<a:path w=\"200\" h=\"100\">{Rect(0, 0, 200, 100)}</a:path>", 3000));
        Assert.Empty(Paths(Word(WordShape(paths))));

        // As many as are read go through the writers.
        var kept = Model(Shape(Box(0, 0, 20000, 10000) with { More = [.. Enumerable.Range(0, 1300).Select(i => Box(i * 10, i * 5, i * 10 + 500, i * 5 + 500))] }));
        var folder = fx.NewFolder();
        HwpxWriter.Write(kept, Path.Combine(folder, "many.hwpx"), cancellationToken: TestContext.Current.CancellationToken);
        DocxWriter.Write(kept, Path.Combine(folder, "many.docx"));
        Assert.Equal(1301, Assert.Single(Paths(DocxAssert.ReadBack(Path.Combine(folder, "many.docx")))).Geometry!.Path!.Contours.Count());
        OdtWriter.Write(kept, Path.Combine(folder, "many.odt"), TestContext.Current.CancellationToken);
        Assert.Equal(1301, Assert.Single(Paths(OdtReader.Read(Path.Combine(folder, "many.odt"), folder))).Geometry!.Path!.Contours.Count());
    }
}
