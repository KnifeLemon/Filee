// 덧말 (ruby), 글자 겹치기 (overlapping characters) and 글맵시 (text art) of HWPX and HWP files, and Word's ruby: what the
// readers make of them for the layout and for the writers, and where the layout puts their characters. The files are
// built here; the layout tests use the repository's fonts and skip without them.

using System.IO.Compression;
using System.Text;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Rendering;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Tests;

public sealed class HangulCharacterTests(EngineFixture fx) : IClassFixture<EngineFixture>, IDisposable
{
    private readonly Shaper _shaper = new();

    public void Dispose() => _shaper.Dispose();

    /// <summary>A plain HWPX package with <paramref name="objects"/> between "앞" and "뒤".</summary>
    internal static void Package(string path, string objects)
    {
        var document = new HDocument();
        var section = new HSection();
        var paragraph = new HParagraph();
        paragraph.Inlines.Add(new HText("앞뒤", new HCharFormat(Bold: true)));
        section.Blocks.Add(paragraph);
        document.Sections.Add(section);
        HwpxWriter.Write(document, path, cancellationToken: TestContext.Current.CancellationToken);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = zip.GetEntry("Contents/section0.xml")!;
        string xml;
        using (var reader = new StreamReader(entry.Open()))
            xml = reader.ReadToEnd();
        entry.Delete();
        Assert.Contains("<hp:t>앞뒤</hp:t>", xml, StringComparison.Ordinal);
        using var writer = new StreamWriter(zip.CreateEntry("Contents/section0.xml").Open(), new UTF8Encoding(false));
        writer.Write(xml.Replace("<hp:t>앞뒤</hp:t>", $"<hp:t>앞</hp:t>{objects}<hp:t>뒤</hp:t>", StringComparison.Ordinal));
    }

    private const string Ruby = "<hp:dutmal posType=\"BOTTOM\" szRatio=\"0\" option=\"4\" styleIDRef=\"0\" align=\"LEFT\"><hp:mainText>본말</hp:mainText><hp:subText>덧말</hp:subText></hp:dutmal>";
    private const string Compose = "<hp:compose circleType=\"SHAPE_REVERSAL_CIRCLE\" charSz=\"-3\" composeType=\"SPREAD\" charPrCnt=\"2\" composeText=\"25\"><hp:charPr prIDRef=\"4294967295\"/><hp:charPr prIDRef=\"0\"/></hp:compose>";

    private static string Art(string text, string shape) =>
        $"<hp:textart xmlns:hc=\"http://www.hancom.co.kr/hwpml/2011/core\" id=\"77\" zOrder=\"9\" numberingType=\"PICTURE\" textWrap=\"TOP_AND_BOTTOM\" textFlow=\"BOTH_SIDES\" lock=\"0\" dropcapstyle=\"None\" href=\"\" groupLevel=\"0\" instid=\"77\" text=\"{text}\">" +
        "<hp:offset x=\"0\" y=\"0\"/><hp:orgSz width=\"14173\" height=\"5669\"/><hp:curSz width=\"0\" height=\"0\"/>" +
        "<hc:fillBrush><hc:winBrush faceColor=\"#3366CC\" hatchColor=\"#000000\" alpha=\"0\"/></hc:fillBrush>" +
        "<hc:pt0 x=\"0\" y=\"0\"/><hc:pt1 x=\"14173\" y=\"0\"/><hc:pt2 x=\"14173\" y=\"5669\"/><hc:pt3 x=\"0\" y=\"5669\"/>" +
        $"<hp:textartPr fontName=\"맑은 고딕\" fontStyle=\"굵게\" fontType=\"TTF\" textShape=\"{shape}\" lineSpacing=\"120\" charSpacing=\"100\" align=\"CENTER\"/>" +
        "<hp:sz width=\"14173\" widthRelTo=\"ABSOLUTE\" height=\"5669\" heightRelTo=\"ABSOLUTE\" protect=\"0\"/>" +
        "<hp:pos treatAsChar=\"1\" affectLSpacing=\"0\" flowWithText=\"1\" allowOverlap=\"0\" holdAnchorAndSO=\"0\" vertRelTo=\"PARA\" horzRelTo=\"PARA\" vertAlign=\"TOP\" horzAlign=\"LEFT\" vertOffset=\"0\" horzOffset=\"0\"/>" +
        "<hp:outMargin left=\"0\" right=\"0\" top=\"0\" bottom=\"0\"/></hp:textart>";

    private string File(string name) => Path.Combine(fx.NewFolder(), name);

    private static List<HInline> Inlines(HDocument document) => document.Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).ToList();

    private static string Text(HDocument document) => HDocumentWalker.Text(Inlines(document));

    /// <summary>The package read for layout and as the HWP it becomes, read for layout.</summary>
    private IEnumerable<HDocument> BothForLayout(string objects)
    {
        var (hwpx, hwp) = (File("a.hwpx"), File("a.hwp"));
        Package(hwpx, objects);
        HwpxToHwp.Write(hwpx, hwp);
        yield return HwpxReader.ReadForLayout(hwpx, File("media"));
        yield return HwpReader.ReadForLayout(hwp, File("media"));
    }

    // ───────────────────────── Reading ─────────────────────────

    [Fact]
    public void Ruby_and_overlapping_characters_are_one_character_each_for_the_layout()
    {
        foreach (var document in BothForLayout(Ruby + Compose))
        {
            var inlines = Inlines(document);
            var ruby = Assert.Single(inlines.OfType<HRuby>());
            Assert.Equal(("본말", "덧말", true, HRubyAlign.Left, ruby.Format.Size / 2), (ruby.Text, ruby.Small, ruby.Below, ruby.Align, ruby.SmallFormat.Size));
            var compose = Assert.Single(inlines.OfType<HCompose>());
            Assert.Equal(("25", HComposeFrame.Circle, true, false, 70), (compose.Text, compose.Frame, compose.Reversed, compose.Overlap, compose.Scale));
            // 4294967295 names no format: the text's own (bold); the other character has its own (not bold).
            Assert.Null(compose.Formats[0]);
            Assert.False(compose.Formats[1]!.Value.Bold);
            Assert.Equal("앞본말25뒤", Text(document));
            Assert.True(document.LeftOut.IsEmpty);
        }
    }

    [Fact]
    public void The_writers_get_them_too_and_text_only_ones_their_text()
    {
        var (hwpx, hwp) = (File("a.hwpx"), File("a.hwp"));
        Package(hwpx, Ruby + Compose);
        HwpxToHwp.Write(hwpx, hwp);

        foreach (var document in new[] { HwpxReader.Read(hwpx, File("media")), HwpReader.Read(hwp, File("media")) })
        {
            Assert.Equal(2, Inlines(document).OfType<HTextObject>().Count());
            Assert.Equal("앞본말25뒤", Text(document));
            Assert.Equal("앞본말25뒤", PlainTextWriter.Write(document).Trim());
            Assert.Equal("앞본말25뒤", MarkdownWriter.Write(document, _ => null).Replace("*", "", StringComparison.Ordinal).Trim());
        }
    }

    [Theory]
    [InlineData("CHAR", HComposeFrame.None, false)]
    [InlineData("SHAPE_RECTANGLE", HComposeFrame.Rectangle, false)]
    [InlineData("SHAPE_REVERSAL_RECTANGLE", HComposeFrame.Rectangle, true)]
    [InlineData("SHAPE_REVERSAL_TIRANGLE", HComposeFrame.Triangle, true)]
    [InlineData("SHAPE_LIGHT", HComposeFrame.Light, false)]
    [InlineData("SHAPE_REVERSAL_RHOMBUS", HComposeFrame.Rhombus, true)]
    [InlineData("SHAPE_ROUNDED_RECTANGLE", HComposeFrame.RoundedRectangle, false)]
    [InlineData("SHAPE_EMPTY_CIRCULATE_TRIANGLE", HComposeFrame.RoundedTriangle, false)]
    [InlineData("SHAPE_THIN_CIRCULATE_TRIANGLE", HComposeFrame.ThinRoundedTriangle, false)]
    public void Every_frame_is_told_apart(string type, object frame, bool reversed)
    {
        foreach (var document in BothForLayout($"<hp:compose circleType=\"{type}\" charSz=\"2\" composeType=\"OVERLAP\" charPrCnt=\"0\" composeText=\"가\"/>"))
        {
            var compose = Assert.Single(Inlines(document).OfType<HCompose>());
            Assert.Equal((frame, reversed, true, 120), (compose.Frame, compose.Reversed, compose.Overlap, compose.Scale));
        }
    }

    [Fact]
    public void A_ruby_without_a_small_text_or_too_long_for_one_character_is_plain_text()
    {
        var words = string.Concat(Enumerable.Repeat("긴 말 ", 200)).Trim();
        var path = File("long.hwpx");
        Package(path, "<hp:dutmal posType=\"TOP\" align=\"CENTER\"><hp:mainText>본말</hp:mainText><hp:subText/></hp:dutmal>" +
            $"<hp:dutmal posType=\"TOP\" align=\"CENTER\"><hp:mainText>{words}</hp:mainText><hp:subText>덧말</hp:subText></hp:dutmal>" +
            $"<hp:compose circleType=\"CHAR\" composeText=\"{words}\"/>");

        var document = HwpxReader.ReadForLayout(path, File("media"));

        Assert.Empty(Inlines(document).OfType<HTextObject>());
        Assert.Equal($"앞본말{words}{words}뒤", Text(document));
    }

    [Fact]
    public void Text_art_fills_its_box_in_its_own_font_and_colour_and_a_shape_is_noted()
    {
        foreach (var document in BothForLayout(Art("글맵시␍␊ART", "PARALLELOGRAM")))
        {
            var box = Assert.Single(Inlines(document).OfType<HTextBox>());
            Assert.Equal((14173, 5669, (string?)null, true), (box.Width, box.Height, box.Fill, box.TextArt?.Fit));
            Assert.Equal(["글맵시", "ART"], box.Blocks.Cast<HParagraph>().Select(p => HDocumentWalker.Text(p.Inlines)));
            var format = ((HText)((HParagraph)box.Blocks[0]).Inlines[0]).Format;
            Assert.Equal(("#3366CC", "맑은 고딕", (bool?)true), (format.Color, format.EastAsianFont, format.Bold));
            Assert.True(document.LeftOut.IsEmpty);
        }

        var path = File("wave.hwpx");
        Package(path, Art("물결", "WAVE1"));
        Assert.Equal(1, HwpxReader.ReadForLayout(path, File("media")).LeftOut[HLeftOutKind.TextArtShape]);
        Assert.Equal("앞물결뒤", Text(HwpxReader.Read(path, File("media"))));
    }

    [Fact]
    public void A_word_ruby_keeps_its_base_text_and_carries_its_small_text()
    {
        const string Settings = "<w:rubyPr><w:rubyAlign w:val=\"distributeLetter\"/><w:hps w:val=\"10\"/><w:hpsRaise w:val=\"18\"/><w:hpsBaseText w:val=\"20\"/><w:lid w:val=\"ja-JP\"/></w:rubyPr>";
        static string RubyRun(string small, string main) => $"<w:r><w:ruby>{Settings}<w:rt>{small}</w:rt><w:rubyBase>{main}</w:rubyBase></w:ruby></w:r>";
        var path = new DocxBuilder().Paragraph(DocxBuilder.P(DocxBuilder.R("A") + RubyRun(DocxBuilder.R("かんじ"), DocxBuilder.R("漢") + DocxBuilder.R("字")) +
            DocxBuilder.R("B") + RubyRun("", DocxBuilder.R("東京")) + RubyRun(DocxBuilder.R("x"), "<w:r><w:t>C</w:t><w:tab/><w:t>D</w:t></w:r>"))).Save(File("ruby.docx"));

        var inlines = Inlines(DocxReader.Read(path, File("media")));

        var ruby = Assert.Single(inlines.OfType<HRuby>());
        Assert.Equal(("漢字", "かんじ", (int?)500, (int?)900, HRubyAlign.Spread, false), (ruby.Text, ruby.Small, ruby.SmallFormat.Size, ruby.Raise, ruby.Align, ruby.Below));
        Assert.Equal("A漢字B東京C D", HDocumentWalker.Text(inlines));

        Assert.Contains("A漢字B東京C", MarkdownWriter.Write(DocxReader.Read(path, File("media")), _ => null), StringComparison.Ordinal);
    }

    // ───────────────────────── Layout ─────────────────────────

    private static readonly HCharFormat Plain = new(Size: 2000, Font: RepositoryFonts.Korean, EastAsianFont: RepositoryFonts.Korean, Color: "#000000");

    private LineBox Line(HTextFlow flow, params HInline[] inlines)
    {
        var fonts = RepositoryFonts.Load();
        Assert.SkipUnless(fonts.Has(RepositoryFonts.Korean), "Noto Sans KR is not in src/Filee.App/Assets/Fonts (build/fetch-fonts.ps1)");
        var paragraph = new HParagraph { MarkFormat = Plain };
        paragraph.Inlines.AddRange(inlines);
        return Assert.Single(new ParagraphLayouter(new FontResolver(fonts), _shaper) { TextFlow = flow }.Layout(paragraph, 500).Lines);
    }

    private static HText Say(string text) => new(text, Plain);

    private static HRuby Over(string text, string small, HRubyAlign align, bool below = false) =>
        new(text, Plain, small, Plain with { Size = 1000 }) { Align = align, Below = below };

    private static string RunsText(LineBox line) => string.Concat(line.Runs.Select(r => r.Text));

    [Fact]
    public void A_ruby_s_small_text_stands_over_or_under_its_main_text_and_makes_the_line_taller()
    {
        var plain = Line(HTextFlow.Horizontal, Say("가본말나"));
        foreach (var below in new[] { false, true })
        {
            var line = Line(HTextFlow.Horizontal, Say("가"), Over("본말", "덧말", HRubyAlign.Center, below), Say("나"));

            // The PDF's text has the main text, then the small one, where the paragraph has them.
            Assert.Equal("가본말덧말나", RunsText(line));
            Assert.Equal(plain.Width, line.Width, 2);
            Assert.Equal(plain.Height + 10, line.Height, 2);
            Assert.Equal(plain.Baseline + (below ? 0 : 10), line.Baseline, 2);
            var small = line.Runs.Single(r => r.Text == "덧말");
            Assert.Equal(10, small.Size, 2);
            Assert.All(small.Positions, p => Assert.Equal(below ? 11.5f : -18.5f, p.Y, 2));
        }
    }

    [Fact]
    public void A_ruby_s_small_text_goes_along_the_main_text_as_aligned_and_a_longer_one_widens_it()
    {
        // 가나다라 is 80 pt wide at 20 pt, 마바 20 pt at 10 pt (Noto Sans KR's syllables are 0.92 em).
        (float First, float Second) At(HRubyAlign align)
        {
            var line = Line(HTextFlow.Horizontal, Over("가나다라", "마바", align));
            var small = line.Runs.Single(r => r.Text == "마바");
            return (small.Positions[0].X / line.Width, small.Positions[1].X / line.Width);
        }

        Assert.Equal((0f, 0.125f), Rounded(At(HRubyAlign.Left)));
        Assert.Equal((0.375f, 0.5f), Rounded(At(HRubyAlign.Center)));
        Assert.Equal((0.75f, 0.875f), Rounded(At(HRubyAlign.Right)));
        Assert.Equal((0f, 0.875f), Rounded(At(HRubyAlign.Spread)));
        Assert.Equal((0.1875f, 0.6875f), Rounded(At(HRubyAlign.SpreadAround)));

        var wide = Line(HTextFlow.Horizontal, Over("가", "나다라마", HRubyAlign.Center));
        Assert.Equal(0, wide.Runs.Single(r => r.Text == "나다라마").Positions[0].X, 2);
        Assert.Equal(wide.Width / 4, wide.Runs.Single(r => r.Text == "가").Positions[0].X, 2);

        static (float, float) Rounded((float First, float Second) at) => (MathF.Round(at.First, 4), MathF.Round(at.Second, 4));
    }

    [Fact]
    public void Characters_lie_over_each_other_or_side_by_side_in_a_frame_one_character_wide()
    {
        var over = Line(HTextFlow.Horizontal, new HCompose("가나", Plain, HComposeFrame.None));
        Assert.Equal(Line(HTextFlow.Horizontal, Say("가")).Width, over.Width, 2);
        Assert.Equal(over.Runs[0].Positions[0], over.Runs[1].Positions[0]);
        Assert.Empty(over.Objects);

        var line = Line(HTextFlow.Horizontal, Say("가"), new HCompose("12", Plain, HComposeFrame.Circle) { Reversed = true, Scale = 70 }, Say("나"));
        Assert.Equal("가12나", RunsText(line));
        Assert.Equal(Line(HTextFlow.Horizontal, Say("가나")).Height, line.Height, 2);
        // The frame goes under the runs, 20 pt wide; the digits are in it, side by side and white.
        var frame = Assert.Single(line.Objects).Area;
        Assert.Equal((20f, 20f), (MathF.Round(frame.Width, 2), MathF.Round(frame.Height, 2)));
        var (one, two) = (line.Runs[1], line.Runs[2]);
        Assert.Equal((14f, 14f, SKColors.White, SKColors.White), (one.Size, two.Size, one.Color, two.Color));
        Assert.True(frame.Left < one.Positions[0].X && one.Positions[0].X < two.Positions[0].X && two.Positions[0].X < frame.Right);

        // Wider than the frame's room: narrowed to it.
        var many = Line(HTextFlow.Horizontal, new HCompose("1234", Plain, HComposeFrame.Circle));
        Assert.All(many.Runs, r => Assert.InRange(r.ScaleX, 0.1f, 0.6f));
        Assert.All(many.Runs, r => Assert.InRange(r.Positions[0].X, 2f, 16f));
    }

    [Fact]
    public void In_vertical_text_composed_characters_stand_as_one_object_and_ruby_stays_text()
    {
        var line = Line(HTextFlow.Vertical, Say("가"), Over("본말", "덧말", HRubyAlign.Center), new HCompose("12", Plain, HComposeFrame.Circle), Say("나"));

        Assert.Equal("가본말덧말나", RunsText(line));
        var item = Assert.Single(line.Objects);
        var page = new PageContent(200, 200);
        item.Draw(page, item.Area);
        Assert.NotEmpty(page.Items);
    }
}
