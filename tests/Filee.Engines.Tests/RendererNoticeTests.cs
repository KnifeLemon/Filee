// The renderer converts a file its check names something in when LibreOffice isn't there or fails on it, so whatever
// FirstUnsupported can name must come back in the result's note (HDocument.LeftOut), and what the note doesn't name the
// check must let through. One small file per thing the check knows, for each format; decks are in RendererLeftOutTests
// and SlideCapabilities, whose check and count are one pass. The files are built here.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Typesetting;

namespace Filee.Engines.Tests;

public sealed class RendererNoticeTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Objects = "OLE objects and charts";
    private const string Controls = "form controls";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>What the check names in <paramref name="path"/>, and the parts of the note its PDF comes with ("charts 2").</summary>
    private static async Task<(string? Named, string Note)> LookAsync(string path)
    {
        var format = Path.GetExtension(path)[1..];
        var renderer = new FileeRendererConverter(() => false);
        LeftOutNotice? notice = null;
        var outputs = await renderer.ConvertAsync(new ConversionStep(path, format, "pdf", new Preset(), new HwpxAssert.FixedPath(path + ".pdf"),
            Path.GetDirectoryName(path)!, LeftOut: n => notice = n), null, Token);
        Assert.True(new FileInfo(Assert.Single(outputs)).Length > 0);
        return (renderer.FirstUnsupported(path, format),
            string.Join(", ", notice?.Parts.Select(p => $"{p.Key["notice.renderer_left_out.".Length..]} {p.Count}") ?? []));
    }

    // ───────────────────────── HWPX ─────────────────────────

    private const string Size = "<hp:sz width=\"12000\" widthRelTo=\"ABSOLUTE\" height=\"6000\" heightRelTo=\"ABSOLUTE\" protect=\"0\"/>" +
        "<hp:pos treatAsChar=\"1\" affectLSpacing=\"0\" flowWithText=\"1\" allowOverlap=\"0\" holdAnchorAndSO=\"0\" vertRelTo=\"PARA\" horzRelTo=\"COLUMN\" vertAlign=\"TOP\" horzAlign=\"LEFT\" vertOffset=\"0\" horzOffset=\"0\"/>";

    /// <summary>The 한글-style package with <paramref name="objects"/> in the first run and without its own chart.</summary>
    private string Hwpx(string objects)
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "file.hwpx");
        File.Copy(HwpxReaderTests.HangulStylePackage(folder), path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = zip.GetEntry("Contents/section0.xml")!;
        string xml;
        using (var reader = new StreamReader(entry.Open()))
            xml = reader.ReadToEnd();
        entry.Delete();
        var from = xml.IndexOf("<hp:switch>", StringComparison.Ordinal);
        while (from >= 0)
        {
            var to = xml.IndexOf("</hp:switch>", from, StringComparison.Ordinal) + "</hp:switch>".Length;
            if (xml[from..to].Contains("<hp:chart", StringComparison.Ordinal))
                xml = xml.Remove(from, to - from);
            else
                from = to;
            from = xml.IndexOf("<hp:switch>", from, StringComparison.Ordinal);
        }
        xml = xml.Insert(xml.IndexOf("</hp:run>", StringComparison.Ordinal), objects);
        using var writer = new StreamWriter(zip.CreateEntry("Contents/section0.xml").Open(), new UTF8Encoding(false));
        writer.Write(xml);
        return path;
    }

    private static string Group(string members) => $"<hp:container id=\"80\" zOrder=\"1\" textWrap=\"TOP_AND_BOTTOM\">{Size}{members}</hp:container>";

    [Theory]
    [InlineData("listBox", null, "")]
    [InlineData("scrollBar", null, "")]
    [InlineData("video", "videos", "videos 1")]
    [InlineData("chart", Objects, "charts 1")]
    [InlineData("ole", Objects, "objects 1")]
    [InlineData("rect", null, "")]
    [InlineData("textart text=\"물결\"", null, "wordart 0")]
    public async Task What_the_check_names_in_an_hwpx_is_in_the_note(string element, string? named, string note)
    {
        var shape = element.StartsWith("textart", StringComparison.Ordinal) ? "<hp:textartPr textShape=\"THIN_CURVE_UP1\"/>" : "";
        var xml = $"<hp:{element} id=\"70\" zOrder=\"2\">{shape}{Size}</hp:{element.Split(' ')[0]}>";

        Assert.Equal((named, note), await LookAsync(Hwpx(xml)));
        // In a group too.
        Assert.Equal((named, note), await LookAsync(Hwpx(Group(xml))));
    }

    // ───────────────────────── HWP ─────────────────────────

    /// <summary>An HWP whose second paragraph has a control <paramref name="id"/> with the records <paramref name="under"/> it.</summary>
    private string Hwp(string id, params byte[][] under)
    {
        var builder = new HwpBuilder().PlainDocInfo().SectionStart();
        builder.Section.Add(HwpBuilder.Record(66, 0, HwpBuilder.Bytes(9, 0, (ushort)0, (byte)0, (byte)0, (ushort)1, (ushort)0, (ushort)0, 0, (ushort)0)));
        builder.Section.Add(HwpBuilder.Record(67, 1, HwpBuilder.Bytes(HwpBuilder.Control(11, id), (ushort)13)));
        builder.Section.Add(HwpBuilder.Record(71, 1, HwpBuilder.Bytes(HwpBuilder.Id(id), 1u, 0, 0, 7200, 7200, 0, (short)0, (short)0, (short)0, (short)0, 1, 0, "")));
        builder.Section.AddRange(under);
        var path = Path.Combine(fx.NewFolder(), "file.hwp");
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    /// <summary>A SHAPE_COMPONENT record of <paramref name="kind"/>; a group's member has its kind once.</summary>
    private static byte[] Component(string kind, int level) => HwpBuilder.Record(76, level, HwpBuilder.Bytes(level == 2
        ? [HwpBuilder.Id(kind), HwpBuilder.Id(kind), 0, 0, (ushort)0, (ushort)1, 7200, 7200, 7200, 7200, 0, (short)0, 0, 0, (ushort)0, new byte[48]]
        : [HwpBuilder.Id(kind), 0, 0, (ushort)0, (ushort)1, 7200, 7200, 7200, 7200, 0, (short)0, 0, 0, (ushort)0, new byte[48]]));

    [Fact]
    public async Task What_the_check_names_in_an_hwp_is_in_the_note()
    {
        // What the HWPX package an HWP becomes doesn't have: form controls, videos, kinds of objects Filee doesn't know.
        Assert.Equal((Controls, "form_controls 1"), await LookAsync(Hwp("form")));
        // A form control whose record says what it is, is drawn.
        const string Check = "ButtonSet:set:33:Caption:wstring:2:동의 Value:int:1  ";
        Assert.Equal((null, ""), await LookAsync(Hwp("form",
            HwpBuilder.Record(91, 2, HwpBuilder.Bytes(HwpBuilder.Id("+cbt"), HwpBuilder.Id("+cbt"), Check.Length, Check)))));
        // A 글맵시 along a shape Filee doesn't know is drawn straight: said in the note, but no reason to take another
        // engine. One along a wave (16) is drawn.
        string TextArt(params object[] tail) => Hwp("gso ", Component("$tat", 2),
            HwpBuilder.Record(90, 3, HwpBuilder.Bytes([0, 0, 7200, 0, 7200, 7200, 0, 7200, "글맵시", "맑은 고딕", "보통", 1, .. tail])));
        Assert.Equal((null, "wordart 0"), await LookAsync(TextArt(20)));
        Assert.Equal((null, "wordart 0"), await LookAsync(TextArt(-1, 120, 100, 0, 0, 0, 0, 0, int.MaxValue, 1, 2)));
        Assert.Equal((null, ""), await LookAsync(TextArt(16)));
        Assert.Equal((null, ""), await LookAsync(TextArt(16, int.MinValue, int.MaxValue, -1, 7, int.MaxValue, int.MinValue, -1, int.MaxValue, int.MinValue, int.MaxValue)));
        Assert.Equal(("videos", "videos 1"), await LookAsync(Hwp("gso ", Component("$vid", 2), HwpBuilder.Record(98, 3, new byte[8]))));
        Assert.Equal((Objects, "objects 1"), await LookAsync(Hwp("gso ", Component("$xyz", 2))));
        Assert.Equal((Objects, "charts 1"), await LookAsync(Hwp("gso ", Component("$xyz", 2), HwpBuilder.Record(95, 3, new byte[8]))));
        // A group of nothing but such objects.
        Assert.Equal(("videos", "videos 1"), await LookAsync(Hwp("gso ", Component("$con", 2), HwpBuilder.Record(86, 3, HwpBuilder.Bytes((ushort)1)),
            Component("$vid", 3), HwpBuilder.Record(98, 4, new byte[8]))));
        // An OLE object without a picture is in the package, and named there.
        Assert.Equal((Objects, "objects 1"), await LookAsync(Hwp("gso ", Component("$ole", 2), HwpBuilder.Record(84, 3, HwpBuilder.Bytes(1, 7200, 7200, (ushort)1)))));
    }

    // ───────────────────────── Word ─────────────────────────

    private const string ChartUri = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private const string DiagramUri = "http://schemas.openxmlformats.org/drawingml/2006/diagram";

    /// <summary>A drawing group with one graphic frame (a chart or a SmartArt diagram) in it.</summary>
    private static string FrameInGroup(string uri, string content) =>
        "<w:r><w:drawing><wp:inline><wp:extent cx=\"3600000\" cy=\"1800000\"/><wp:docPr id=\"5\" name=\"Group\"/><a:graphic>" +
        "<a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingGroup\"><wpg:wgp><wpg:cNvGrpSpPr/><wpg:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/>" +
        "<a:ext cx=\"3600000\" cy=\"1800000\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"3600000\" cy=\"1800000\"/></a:xfrm></wpg:grpSpPr>" +
        "<wpg:graphicFrame><wpg:cNvPr id=\"6\" name=\"Frame\"/><wpg:cNvFrPr/><wpg:xfrm><a:off x=\"900000\" y=\"0\"/><a:ext cx=\"1800000\" cy=\"1800000\"/></wpg:xfrm>" +
        $"<a:graphic><a:graphicData uri=\"{uri}\">{content}</a:graphicData></a:graphic></wpg:graphicFrame></wpg:wgp></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";

    private static string ChartFrame(string id) => FrameInGroup(ChartUri, $"<c:chart xmlns:c=\"{ChartUri}\" r:id=\"{id}\"/>");

    [Fact]
    public async Task A_chart_in_a_word_drawing_group_is_drawn_or_named()
    {
        var folder = fx.NewFolder();
        var drawn = new DocxBuilder();
        drawn.Paragraph(DocxBuilder.P(ChartFrame(drawn.Chart(ChartBuilder.Columns()))));
        var path = drawn.Save(Path.Combine(folder, "drawn.docx"));

        Assert.Equal((null, ""), await LookAsync(path));
        var image = Assert.Single(DocxReader.Read(path, Path.Combine(folder, "media")).Sections.SelectMany(s => s.Blocks).OfType<HParagraph>()
            .SelectMany(p => p.Inlines).OfType<HImage>());
        Assert.NotNull(image.Chart);
        // At its own place in the group: half its width, a quarter from its left edge.
        Assert.Equal((14173, 14173, 7086), (image.Width, image.Height, image.Anchor!.HorizontalOffset));

        var undrawn = new DocxBuilder();
        undrawn.Paragraph(DocxBuilder.P(ChartFrame(undrawn.Chart("<c:chartSpace xmlns:c=\"" + ChartUri + "\"/>"))))
            .Paragraph(DocxBuilder.P(FrameInGroup(DiagramUri, $"<dgm:relIds xmlns:dgm=\"{DiagramUri}\" r:dm=\"rId91\" r:lo=\"rId92\" r:qs=\"rId93\" r:cs=\"rId94\"/>")));
        var (named, note) = await LookAsync(undrawn.Save(Path.Combine(folder, "undrawn.docx")));
        Assert.NotNull(named);
        Assert.Equal("charts 1, smartart 1", note);
    }

    [Fact]
    public async Task What_word_keeps_beside_the_pages_is_neither_named_nor_counted()
    {
        const string Ole = "<w:object><o:OLEObject xmlns:o=\"urn:schemas-microsoft-com:office:office\" Type=\"Embed\" ProgID=\"Package\"/></w:object>";
        var path = new DocxBuilder().Paragraph(DocxBuilder.P(DocxBuilder.R("Text"))).Save(Path.Combine(fx.NewFolder(), "blocks.docx"));
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            foreach (var part in new[] { "word/glossary/document.xml", "word/comments.xml" })
            {
                using var writer = new StreamWriter(zip.CreateEntry(part).Open());
                writer.Write($"<w:part {DocxBuilder.Namespaces}><w:p><w:r>{Ole}</w:r></w:p></w:part>");
            }
        }

        Assert.Equal((null, ""), await LookAsync(path));
    }

    [Fact]
    public async Task An_object_in_deleted_text_is_neither_named_nor_counted()
    {
        const string Ole = "<w:r><w:object><o:OLEObject xmlns:o=\"urn:schemas-microsoft-com:office:office\" Type=\"Embed\" ProgID=\"Package\"/></w:object></w:r>";
        const string By = "w:id=\"1\" w:author=\"A\"";
        // The empty w:del is a deleted paragraph mark: what follows it is still there.
        string File(string text) => new DocxBuilder().Paragraph($"<w:p><w:pPr><w:rPr><w:del {By}/></w:rPr></w:pPr>{text}</w:p>").Save(Path.Combine(fx.NewFolder(), "deleted.docx"));

        Assert.Equal((null, ""), await LookAsync(File($"<w:del {By}>{Ole}</w:del>{DocxBuilder.R("Text")}")));
        Assert.Equal((Objects, "objects 1"), await LookAsync(File($"{Ole}<w:del {By}>{Ole}</w:del>")));
    }

    [Theory]
    [InlineData("a<w:del x=\"1\">b</w:del>c<w:del x=\"2\"/>d<w:del x=\"3\">e</w:del>", "ac<w:del x=\"2\"/>d")]
    [InlineData("a<w:delText x=\"1\">b</w:delText>", "a<w:delText x=\"1\">b</w:delText>")]
    [InlineData("a<w:del x=\"1\">b", "a<w:del x=\"1\">b")]
    [InlineData("a<w:del x", "a<w:del x")]
    public void Deleted_text_is_taken_out_of_what_the_check_looks_at(string xml, string expected) =>
        Assert.Equal(expected, FileeRendererConverter.WithoutElements(xml, "w:del"));

    [Fact]
    public async Task An_ole_object_of_a_doc_without_a_picture_is_named_and_counted()
    {
        var builder = new DocBuilder();
        // A character 1 that is an OLE object (sprmCFOle2) whose picture isn't in the file.
        builder.Paragraph(0, [], DocBuilder.R("Object "), new DocBuilder.Run("\u0001",
            [.. DocBuilder.Sprm(0x0855, (byte)1), .. DocBuilder.Sprm(0x080A, (byte)1), .. DocBuilder.Sprm(0x6A03, 0x7FFFFFF0)]));
        var path = Path.Combine(fx.NewFolder(), "object.doc");
        File.WriteAllBytes(path, builder.Build());

        Assert.Equal((Objects, "objects 1"), await LookAsync(path));
    }

    // ───────────────────────── OpenDocument ─────────────────────────

    private const string MathPart =
        "<math xmlns=\"http://www.w3.org/1998/Math/MathML\"><semantics><mi>x</mi><annotation encoding=\"StarMath 5.0\">x</annotation></semantics></math>";

    private string Odt(string body, bool math = false)
    {
        var builder = new OdtBuilder { Body = body };
        if (math)
            builder.Parts["Object 1/content.xml"] = Encoding.UTF8.GetBytes(MathPart);
        return builder.Save(Path.Combine(fx.NewFolder(), "file.odt"));
    }

    private static string Frame(string content, string anchor = "as-char") =>
        $"<text:p>Here <draw:frame text:anchor-type=\"{anchor}\" svg:width=\"3cm\" svg:height=\"2cm\">{content}</draw:frame></text:p>";

    [Fact]
    public async Task What_the_check_names_in_an_odt_is_in_the_note_and_nothing_else()
    {
        const string Formula = "<draw:object xlink:href=\"./Object 1\"/>";
        const string Ole = "<draw:object-ole xlink:href=\"./Object 2\"/>";
        Assert.Equal((Objects, "objects 1"), await LookAsync(Odt(Frame(Ole))));
        Assert.Equal((Controls, "form_controls 1"), await LookAsync(Odt("<text:p>Here <draw:control draw:control=\"c1\" svg:width=\"2cm\" svg:height=\"1cm\"/></text:p>")));
        // A formula in the text is an equation; one that floats is its text, and both say so.
        Assert.Equal((null, ""), await LookAsync(Odt(Frame(Formula), math: true)));
        Assert.Equal((Objects, "formulas 1"), await LookAsync(Odt(Frame(Formula, "paragraph"), math: true)));
        // A form's definition alone shows nothing, and an object somebody deleted isn't on the page.
        Assert.Equal((null, ""), await LookAsync(Odt("<office:forms><form:form xmlns:form=\"urn:oasis:names:tc:opendocument:xmlns:form:1.0\" form:name=\"Form\"/></office:forms><text:p>Text</text:p>")));
        Assert.Equal((null, ""), await LookAsync(Odt("<text:tracked-changes><text:changed-region text:id=\"ct1\"><text:deletion>" + Frame(Ole) +
            "</text:deletion></text:changed-region></text:tracked-changes><text:p>Text<text:change text:change-id=\"ct1\"/></text:p>")));
    }

    [Fact]
    public async Task A_flat_opendocument_text_is_named_and_counted_like_its_package()
    {
        var odt = Odt(Frame("<draw:object xlink:href=\"./Object 1\"/>") + Frame("<draw:object xlink:href=\"./Object 1\"/>", "paragraph"), math: true);
        var fodt = Path.ChangeExtension(odt, ".fodt");
        Odf.OdfVariants.Convert(odt, "odt", fodt, "fodt", null, Token);

        Assert.Equal((Objects, "formulas 1"), await LookAsync(odt));
        Assert.Equal((Objects, "formulas 1"), await LookAsync(fodt));
    }
}
