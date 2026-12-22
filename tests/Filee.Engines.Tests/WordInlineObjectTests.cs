// What stands in a line of a Word document next to its text (issue #2452, an exam of WPS with Word and MathType equations):
// embedded equations drawn from their pictures, level with the text (w:position, w:textAlignment), the space between
// Chinese text and Word's equations, the blanks an exam leaves (underlined spaces, spaces in an equation), WPS's wide
// spaces and a page number box as wide as its text. Laid out with the Noto fonts of build/fetch-fonts.ps1
// (RepositoryFonts); without them the tests skip.

using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Rendering;
using Filee.Engines.Typesetting;
using ImageMagick;
using static Filee.Engines.Tests.DocxBuilder;

namespace Filee.Engines.Tests;

public sealed class WordInlineObjectTests(EngineFixture fx) : IClassFixture<EngineFixture>, IDisposable
{
    /// <summary>Noto Sans for Latin text, Noto Sans SC for Chinese, 10 pt, single spacing, no space after paragraphs.</summary>
    private const string Styles = """
        <w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Noto Sans" w:hAnsi="Noto Sans" w:eastAsia="Noto Sans SC" w:cs="Noto Sans"/>
        <w:sz w:val="20"/><w:szCs w:val="20"/></w:rPr></w:rPrDefault>
        <w:pPrDefault><w:pPr><w:spacing w:after="0" w:line="240" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults>
        <w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style>
        """;

    private const float Left = 72, Tolerance = 0.05f;

    private readonly RepositoryFonts _fonts = RepositoryFonts.Load();
    private readonly Shaper _shaper = new();

    public void Dispose() => _shaper.Dispose();

    // ───────────────────────── Embedded equations ─────────────────────────

    /// <summary>An embedded equation as Word and WPS write it: a picture <paramref name="height"/> pt high and the object.</summary>
    private static string Equation(string picture, double height, string program = "Equation.DSMT4", string run = "") =>
        $"<w:r><w:rPr>{run}</w:rPr><w:object xmlns:o=\"urn:schemas-microsoft-com:office:office\"><v:shape id=\"_x0000_i1025\" type=\"#_x0000_t75\" " +
        $"style=\"width:40pt;height:{height}pt\" o:ole=\"\"><v:imagedata r:id=\"{picture}\" o:title=\"\"/></v:shape>" +
        $"<o:OLEObject Type=\"Embed\" ProgID=\"{program}\" ShapeID=\"_x0000_i1025\" DrawAspect=\"Content\" ObjectID=\"_1\" r:id=\"rId99\"/></w:object></w:r>";

    private static byte[] Blue()
    {
        using var image = new MagickImage(MagickColors.Blue, 20, 20);
        return image.ToByteArray(MagickFormat.Png);
    }

    [Theory]
    [InlineData("Equation.DSMT4", true)]
    [InlineData("Equation.KSEE3", true)]
    [InlineData("Equation.3", true)]
    [InlineData("Excel.Sheet.12", false)]
    public async Task Embedded_equations_with_a_picture_are_the_renderers_own(string program, bool taken)
    {
        // Word draws a MathType equation from the picture saved with it (a WMF or EMF), and so does the renderer.
        var docx = new DocxBuilder { Styles = Styles };
        var wmf = docx.Image(new WmfBuilder(400, 300).Brush(0xFF0000).Select(0).Rectangle(0, 0, 400, 300).ToArray(), "wmf");
        var path = docx.Paragraph(P(R("解：") + Equation(wmf, 30, program) + R("。"))).Save(Path.Combine(fx.NewFolder(), "exam.docx"));

        Assert.Equal(taken ? null : "OLE objects and charts", new FileeRendererConverter(() => false).FirstUnsupported(path, "docx"));
        var document = await DocumentReaders.ReadAsync(path, "docx", fx.NewFolder(), TestContext.Current.CancellationToken);
        Assert.Equal(taken, document.LeftOut.IsEmpty);

        // One without its picture goes to an engine that can open it.
        var lost = new DocxBuilder { Styles = Styles }.Paragraph(P(Equation("rId98", 30, program))).Save(Path.Combine(fx.NewFolder(), "lost.docx"));
        Assert.Equal("OLE objects and charts", new FileeRendererConverter(() => false).FirstUnsupported(lost, "docx"));
    }

    [Theory]
    // On the baseline; 12 pt lower (MathType's w:position, in half points) or 3 pt higher; centred on the text, at its top
    // or bottom.
    [InlineData("", "", null, 0f)]
    [InlineData("<w:position w:val=\"-24\"/>", "", null, 12f)]
    [InlineData("<w:position w:val=\"6\"/>", "", null, -3f)]
    [InlineData("", "<w:textAlignment w:val=\"auto\"/>", null, 0f)]
    [InlineData("", "<w:textAlignment w:val=\"center\"/>", "center", 0f)]
    [InlineData("", "<w:textAlignment w:val=\"top\"/>", "top", 0f)]
    [InlineData("", "<w:textAlignment w:val=\"bottom\"/>", "bottom", 0f)]
    public async Task An_object_stands_where_its_run_and_paragraph_put_it(string run, string paragraph, string? align, float lower)
    {
        NeedFonts(RepositoryFonts.Latin);
        var docx = new DocxBuilder { Styles = Styles };
        var picture = docx.Image(Blue());
        var page = await LayoutAsync(docx.Paragraph(P(R("Before")) + P(R("Text ") + Equation(picture, 30, run: run), paragraph) + P(R("After"))));

        var metrics = _shaper.Metrics(_fonts.Font(RepositoryFonts.Latin));
        var (ascent, descent) = (metrics.WinAscent * 10f / metrics.UnitsPerEm, metrics.WinDescent * 10f / metrics.UnitsPerEm);
        var bottom = Baseline(page, "Text") + align switch
        {
            "center" => 15 - (ascent - descent) / 2,
            "top" => 30 - ascent,
            "bottom" => descent,
            _ => lower,
        };
        const float Scale = 4;
        using var bitmap = page.Render((int)(72 * Scale));
        var x = (int)((Left + 60) * Scale);
        var rows = Enumerable.Range(0, bitmap.Height).Where(y => bitmap.GetPixel(x, y) is var c && c.Blue > 200 && c.Red < 60).ToList();
        Assert.Equal(bottom, (rows[^1] + 1) / Scale, 0.3f);
        Assert.Equal(30, rows.Count / Scale, 0.3f);
        // The line is as high as the text and the object where they stand.
        var top = Math.Max(ascent, 30 - (bottom - Baseline(page, "Text")));
        var under = Math.Max(descent, bottom - Baseline(page, "Text"));
        Assert.Equal(top + descent, Baseline(page, "Text") - Baseline(page, "Before"), 0.1f);
        Assert.Equal(under + ascent, Baseline(page, "After") - Baseline(page, "Text"), 0.1f);
    }

    [Fact]
    public void The_place_of_a_picture_on_its_line_is_written_back()
    {
        var docx = new DocxBuilder { Styles = Styles, Settings = "<w:compat><w:ulTrailSpace/></w:compat>" };
        var picture = docx.Image(Blue());
        var folder = fx.NewFolder();
        var path = docx.Paragraph(P($"<w:r><w:rPr><w:position w:val=\"-24\"/></w:rPr>{InlinePicture(picture, 508000, 381000)[5..]}", "<w:textAlignment w:val=\"center\"/>"))
            .Save(Path.Combine(folder, "source.docx"));
        var written = Path.Combine(folder, "written.docx");
        Hwp.Hwpx.Docx.DocxWriter.Write(Hwp.Hwpx.Docx.DocxReader.Read(path, Path.Combine(folder, "media")), written);

        DocxAssert.ValidPackage(written);
        var again = DocxAssert.ReadBack(written);
        var paragraph = again.Sections[0].Blocks.OfType<HParagraph>().First();
        Assert.Equal(-1200, paragraph.Inlines.OfType<HImage>().Single().Raise);
        Assert.Equal(HTextAlignment.Center, paragraph.Format.Layout!.TextAlignment);
        Assert.True(again.UnderlineEndSpaces);
    }

    // ───────────────────────── Word's equations in Chinese text ─────────────────────────

    private static string OfficeMath(params string[] runs) =>
        "<m:oMath>" + string.Concat(runs.Select(r => $"<m:r><m:rPr><m:sty m:val=\"p\"/></m:rPr><m:t xml:space=\"preserve\">{r}</m:t></m:r>")) + "</m:oMath>";

    [Fact]
    public async Task An_equation_starting_or_ending_with_a_letter_or_digit_gets_the_space_of_latin_text()
    {
        NeedFonts(RepositoryFonts.Latin, RepositoryFonts.Chinese);
        const string Off = "<w:autoSpaceDE w:val=\"0\"/><w:autoSpaceDN w:val=\"0\"/>";
        async Task<float> After(string equation, string paragraph)
        {
            var page = await LayoutAsync(new DocxBuilder { Styles = Styles }.Paragraph(P(R("则") + OfficeMath(equation.Split('|')) + R("的"), paragraph)));
            return Run(page, "的").Positions[0].X;
        }
        async Task<float> Added(string equation) => await After(equation, "") - await After(equation, Off);

        // A quarter of a 10 pt character on each side that is a letter or a digit, none beside a sign or a bracket.
        Assert.Equal(5, await Added("a+b"), Tolerance);
        Assert.Equal(5, await Added("12"), Tolerance);
        // In runs of its own the equation is pieces a line may break between.
        Assert.Equal(5, await Added("a|=|b"), Tolerance);
        Assert.Equal(2.5f, await Added("\u22123"), Tolerance);
        Assert.Equal(0, await Added("(x)"), Tolerance);
    }

    [Fact]
    public async Task Spaces_alone_in_an_equation_are_a_blank_and_a_trailing_equals_sign_keeps_no_room()
    {
        NeedFonts(RepositoryFonts.Latin, RepositoryFonts.Chinese);
        async Task<float> End(params string[] runs)
        {
            var page = await LayoutAsync(new DocxBuilder { Styles = Styles }.Paragraph(P(R("为") + OfficeMath(runs) + R("。"))));
            return Run(page, "。").Positions[0].X;
        }

        Assert.Equal(9 * 2.2f, await End("(", new string(' ', 9), ")") - await End("(", ")"), Tolerance);
        // A single typed space is Word's own business and shows nothing.
        Assert.Equal(await End("(", ")"), await End("(", " ", ")"), Tolerance);
        // "x−y=": 5/18 em before the equals sign, none after it.
        var sign = await End("x", "=", "y") - await End("x", "=") - (await End("x", "y") - await End("x"));
        Assert.Equal(10 * 5 / 18f, sign, 0.1f);
        // The same in one run.
        Assert.Equal(await End("x", "="), await End("x="), Tolerance);
    }

    // ───────────────────────── Blanks ─────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Underlined_spaces_at_the_end_of_a_line_are_drawn_where_the_document_says_so(bool trailing)
    {
        NeedFonts(RepositoryFonts.Latin);
        const string Underlined = "<w:u w:val=\"single\"/>";
        var page = await LayoutAsync(new DocxBuilder { Styles = Styles, Settings = trailing ? "<w:compat><w:ulTrailSpace/></w:compat>" : null }
            .Paragraph(P(R("Answer:") + R(new string(' ', 20), Underlined))));

        // Noto Sans' space is 0.26 em: a line 52 pt long after the text and its colon.
        var text = Run(page, "Answer:");
        Assert.Equal(trailing ? 52f : 0, Ink(page, text, text.Positions[^1].X + 2.68f - Left), 1f);
    }

    [Fact]
    public async Task An_underlined_tab_is_a_line()
    {
        NeedFonts(RepositoryFonts.Latin);
        var page = await LayoutAsync(new DocxBuilder { Styles = Styles }.Paragraph(
            P(R("Name:") + "<w:r><w:rPr><w:u w:val=\"single\"/></w:rPr><w:tab/></w:r>" + R("."), "<w:tabs><w:tab w:val=\"left\" w:pos=\"2000\"/></w:tabs>")));

        var name = Run(page, "Name:");
        var end = name.Positions[^1].X + 3;
        Assert.InRange(Ink(page, name, 35), 100 - 36, 100 - (end - Left) + 4);
    }

    /// <summary>The ink of underlines (just below the baseline) right of <paramref name="from"/> pt from the margin, in points.</summary>
    private static float Ink(PageContent page, GlyphRun run, float from)
    {
        const float Scale = 4;
        using var bitmap = page.Render((int)(72 * Scale));
        var longest = 0;
        for (var y = (int)((run.Positions[0].Y + 0.25f) * Scale); y < (run.Positions[0].Y + 2.5f) * Scale; y++)
            longest = Math.Max(longest, Enumerable.Range((int)((Left + from) * Scale), (int)(300 * Scale)).Count(x => bitmap.GetPixel(x, y).Red < 128));
        return longest / Scale;
    }

    [Theory]
    [InlineData("WPS Office_12.1.0.26373_F1E327BC", true, 5f)]
    [InlineData("WPS Office_12.1.0.26373_F1E327BC", false, 2.6f)]
    [InlineData("Microsoft Office Word", true, 2.6f)]
    public async Task Spaces_of_a_wps_document_are_half_an_em_with_balanced_widths(string application, bool balanced, float expected)
    {
        NeedFonts(RepositoryFonts.Latin);
        var page = await LayoutAsync(new DocxBuilder
        {
            Styles = Styles,
            Application = application,
            Settings = balanced ? "<w:compat><w:balanceSingleByteDoubleByteWidth/></w:compat>" : null,
        }.Paragraph(P(R("AB")) + P(R("A B"))));

        Assert.Equal(expected, Run(page, "A B").Positions[2].X - Run(page, "AB").Positions[1].X, Tolerance);
    }

    [Theory]
    [InlineData("none", "<a:spAutoFit/>", true)]
    [InlineData("square", "<a:spAutoFit/>", false)]
    [InlineData("none", "", false)]
    public async Task A_box_whose_text_does_not_wrap_is_as_wide_as_its_text(string wrap, string fit, bool centred)
    {
        // WPS's page numbers: a 144 pt box in the middle of the footer whose text doesn't wrap, resized to the text.
        NeedFonts(RepositoryFonts.Latin);
        var box = "<w:r><w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" simplePos=\"0\" relativeHeight=\"1\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\">" +
                  "<wp:simplePos x=\"0\" y=\"0\"/><wp:positionH relativeFrom=\"margin\"><wp:align>center</wp:align></wp:positionH>" +
                  "<wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>0</wp:posOffset></wp:positionV><wp:extent cx=\"1828800\" cy=\"1828800\"/><wp:wrapNone/>" +
                  "<wp:docPr id=\"4\" name=\"Box\"/><a:graphic><a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"><wps:wsp><wps:cNvSpPr txBox=\"1\"/>" +
                  "<wps:spPr><a:prstGeom prst=\"rect\"/><a:noFill/><a:ln><a:noFill/></a:ln></wps:spPr><wps:txbx><w:txbxContent>" + P(R("Page ") + Field("PAGE", "1")) +
                  $"</w:txbxContent></wps:txbx><wps:bodyPr wrap=\"{wrap}\" lIns=\"0\" tIns=\"0\" rIns=\"0\" bIns=\"0\">{fit}</wps:bodyPr></wps:wsp></a:graphicData></a:graphic></wp:anchor></w:drawing></w:r>";
        var docx = new DocxBuilder { Styles = Styles };
        var footer = docx.Footer(P(box));
        docx.SectionProperties = $"<w:footerReference w:type=\"default\" r:id=\"{footer}\"/>" + DefaultPage;
        var page = await LayoutAsync(docx.Paragraph(P(R("Body"))));

        var left = Run(page, "Page").Positions[0].X;
        var middle = 595.3f / 2;
        if (centred)
        {
            var digit = page.Items.OfType<GlyphItem>().Select(i => i.Run).Last(r => r.Text.EndsWith('1'));
            Assert.Equal(middle, (left + digit.Positions[^1].X + 5.72f) / 2, 0.2f);
        }
        else
        {
            Assert.Equal(middle - 72, left, 0.2f);
        }
    }

    // ───────────────────────── Helpers ─────────────────────────

    private void NeedFonts(params string[] families) =>
        Assert.SkipUnless(families.All(_fonts.Has), $"{string.Join(", ", families)} not in src/Filee.App/Assets/Fonts (build/fetch-fonts.ps1)");

    private async Task<PageContent> LayoutAsync(DocxBuilder docx)
    {
        var path = docx.Save(Path.Combine(fx.NewFolder(), "case.docx"));
        var token = TestContext.Current.CancellationToken;
        var document = await DocumentReaders.ReadAsync(path, "docx", fx.NewFolder(), token);
        return new PageComposer(new FontResolver(_fonts), _shaper, document.Kinsoku, StyleResolver.FromTemplate()).Compose(document, token).Pages[0];
    }

    /// <summary>The run that draws <paramref name="text"/>.</summary>
    private static GlyphRun Run(PageContent page, string text) =>
        page.Items.OfType<GlyphItem>().Select(i => i.Run).First(r => r.Text.Contains(text, StringComparison.Ordinal));

    private static float Baseline(PageContent page, string text) => Run(page, text).Positions[0].Y;
}
