// Ruby (덧말, Word's phonetic guide, HTML's and ODF's ruby) and overlapping characters (글자 겹치기) in the formats Filee
// writes, and their way back into the model. The files are built here.

using System.IO.Compression;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Hwp.Hwpx.Odt;

namespace Filee.Engines.Tests;

public sealed class HangulCharacterOutputTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly HCharFormat Look = new(Size: 2000);

    private string File(string name) => Path.Combine(fx.NewFolder(), name);

    private static HDocument Document(params HInline[] inlines)
    {
        var document = new HDocument();
        var section = new HSection();
        var paragraph = new HParagraph();
        paragraph.Inlines.Add(new HText("앞", Look));
        paragraph.Inlines.AddRange(inlines);
        paragraph.Inlines.Add(new HText("뒤", Look));
        section.Blocks.Add(paragraph);
        document.Sections.Add(section);
        return document;
    }

    private static HRuby Ruby(HRubyAlign align = HRubyAlign.Center, bool below = false, int? size = null) =>
        new("漢字", Look, "한자", new HCharFormat(Size: size)) { Align = align, Below = below };

    private static List<HInline> Inlines(HDocument document) => document.Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).ToList();

    private static string Part(string package, string name)
    {
        using var zip = ZipFile.OpenRead(package);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private string Html(HDocument document) => Assert.Single(XhtmlWriter.Write(document, new XhtmlOptions { ImageSource = _ => null })).Body;

    private List<HInline> FromHtml(string body)
    {
        var path = File("a.html");
        System.IO.File.WriteAllText(path, $"<html><body>{body}</body></html>");
        return Inlines(HtmlReader.Read(path, File("media")));
    }

    /// <summary>The document through each format that has ruby.</summary>
    private Dictionary<string, HDocument> Through(HDocument document)
    {
        var (docx, odt, hwpx, hwp, html) = (File("a.docx"), File("a.odt"), File("a.hwpx"), File("a.hwp"), File("a.html"));
        DocxWriter.Write(document, docx);
        OdtWriter.Write(document, odt);
        HwpxWriter.Write(document, hwpx, cancellationToken: TestContext.Current.CancellationToken);
        HwpxToHwp.Write(hwpx, hwp);
        System.IO.File.WriteAllText(html, $"<html><body>{Html(document)}</body></html>");
        return new Dictionary<string, HDocument>
        {
            ["docx"] = DocxReader.Read(docx, File("media")),
            ["odt"] = OdtReader.Read(odt, File("media")),
            ["hwpx"] = HwpxReader.Read(hwpx, File("media")),
            ["hwp"] = HwpReader.Read(hwp, File("media")),
            ["html"] = HtmlReader.Read(html, File("media")),
        };
    }

    // ───────────────────────── Ruby ─────────────────────────

    [Fact]
    public void A_ruby_goes_through_every_format_that_has_one()
    {
        foreach (var align in Enum.GetValues<HRubyAlign>())
        {
            foreach (var below in new[] { false, true })
            {
                foreach (var (format, document) in Through(Document(Ruby(align, below))))
                {
                    var inlines = Inlines(document);
                    var ruby = Assert.Single(inlines.OfType<HRuby>());
                    // Word has none below its text, and HTML no small text to the right.
                    Assert.Equal((format, "漢字", "한자", below && format != "docx", align == HRubyAlign.Right && format == "html" ? HRubyAlign.SpreadAround : align),
                        (format, ruby.Text, ruby.Small, ruby.Below, ruby.Align));
                    Assert.Equal((ruby.Format.Size ?? 1000) / 2, ruby.SmallSize(ruby.Format.Size ?? 1000));
                    Assert.Equal("앞漢字뒤", HDocumentWalker.Text(inlines));
                }
            }
        }
    }

    [Fact]
    public void A_small_text_of_another_size_keeps_it()
    {
        foreach (var (format, document) in Through(Document(Ruby(size: 1400))))
        {
            var ruby = Assert.Single(Inlines(document).OfType<HRuby>());
            var size = ruby.Format.Size ?? 1000; // HTML: the page's own
            Assert.Equal((format, 70), (format, ruby.SmallSize(size) * 100 / size));
        }
    }

    [Fact]
    public void Word_gets_a_phonetic_guide_with_all_it_asks_for()
    {
        var path = File("a.docx");
        DocxWriter.Write(Document(Ruby(HRubyAlign.SpreadAround)), path);

        Assert.Contains("<w:ruby><w:rubyPr><w:rubyAlign w:val=\"distributeSpace\"/><w:hps w:val=\"20\"/><w:hpsRaise w:val=\"37\"/><w:hpsBaseText w:val=\"40\"/><w:lid w:val=\"ko-KR\"/></w:rubyPr>" +
            "<w:rt><w:r><w:rPr><w:sz w:val=\"20\"/><w:szCs w:val=\"20\"/></w:rPr><w:t xml:space=\"preserve\">한자</w:t></w:r></w:rt>" +
            "<w:rubyBase><w:r><w:rPr><w:sz w:val=\"40\"/><w:szCs w:val=\"40\"/></w:rPr><w:t xml:space=\"preserve\">漢字</w:t></w:r></w:rubyBase></w:ruby>",
            Part(path, "word/document.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public void Text_only_formats_keep_the_base_text_alone()
    {
        var document = Document(Ruby());

        Assert.Equal("앞漢字뒤", PlainTextWriter.Write(document).Trim());
        Assert.Equal("앞漢字뒤", MarkdownWriter.Write(document, _ => null).Trim());

        var (html, odt) = (File("a.html"), File("a.odt"));
        System.IO.File.WriteAllText(html, "<p><ruby>漢<rp>(</rp><rt>かん</rt><rp>)</rp></ruby>。</p>");
        OdtWriter.Write(document, odt, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("漢。", PlainTextWriter.Write(HtmlReader.Read(html, File("media"))).Trim());
        Assert.Equal("앞漢字뒤", MarkdownWriter.Write(OdtReader.Read(odt, File("media")), _ => null).Trim());
    }

    [Fact]
    public void A_heading_in_markdown_is_not_bold_twice_for_its_ruby()
    {
        var bold = Look with { Bold = true };
        var document = Document();
        var heading = (HParagraph)document.Sections[0].Blocks[0];
        heading.HeadingLevel = 1;
        heading.Inlines.Clear();
        heading.Inlines.AddRange([new HText("앞", bold), new HRuby("漢字", bold, "한자", default)]);

        Assert.Equal("# 앞漢字", MarkdownWriter.Write(document, _ => null).Trim());
    }

    [Fact]
    public void Html_shows_the_small_text_in_parentheses_where_ruby_is_not_known()
    {
        Assert.Contains("<ruby style=\"ruby-position:under;ruby-align:center\">漢字<rp>(</rp><rt>한자</rt><rp>)</rp></ruby>", Html(Document(Ruby(below: true))), StringComparison.Ordinal);
        Assert.Contains("<ruby>漢字<rp>(</rp><rt style=\"font-size:70%\">", Html(Document(Ruby(HRubyAlign.SpreadAround, size: 1400))), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<ruby>漢<rp>(</rp><rt>かん</rt><rp>)</rp>字<rt>じ</rt></ruby>", "漢|かん 字|じ")]
    [InlineData("<ruby><rb>漢</rb><rb>字</rb><rt>かん</rt><rt>じ</rt></ruby>", "漢|かん 字|じ")]
    [InlineData("<ruby><rb>漢</rb><rb>字</rb><rt>かんじ</rt></ruby>", "漢字|かんじ")]
    [InlineData("<ruby>\n  <span>漢</span><b>字</b>\n  <rt> かん\n じ </rt></ruby>", "漢字|かん じ")]
    [InlineData("<a href=\"https://example.com\"><ruby>漢<rt>かん</rt></ruby></a>", "漢|かん")]
    public void Html_ruby_is_read_part_by_part(string html, string expected)
    {
        var inlines = FromHtml($"<p>A{html}B</p>");
        var rubies = HDocumentWalker.InlinesOf(inlines).OfType<HRuby>().ToList();

        Assert.Equal(expected.Replace(" じ", "_じ", StringComparison.Ordinal).Split(' '), rubies.Select(r => $"{r.Text}|{r.Small.Replace(' ', '_')}"));
        Assert.All(rubies, r => Assert.Null(r.SmallFormat.Size));
    }

    [Theory]
    [InlineData("<ruby>漢<rt></rt></ruby>", "漢")]
    [InlineData("<ruby>漢<rt style=\"display:none\">かん</rt></ruby>", "漢")]
    [InlineData("<ruby><ruby>漢<rt>かん</rt></ruby><rt>han</rt></ruby>", "漢(han)")] // the inner one is a ruby
    [InlineData("<ruby><a href=\"https://example.com\">漢</a><rt>かん</rt></ruby>", "漢(かん)")]
    public void Html_ruby_that_is_not_one_keeps_its_text(string html, string expected)
    {
        Assert.Equal($"A{expected}B", HDocumentWalker.Text(FromHtml($"<p>A{html}B</p>")));
    }

    [Fact]
    public void A_base_too_long_for_one_line_stays_text_that_can_break()
    {
        var words = string.Concat(Enumerable.Repeat("긴 말 ", 20)).Trim();
        var inlines = FromHtml($"<p>A<ruby>{words}<rt>x</rt></ruby>B</p>");

        Assert.Empty(inlines.OfType<HRuby>());
        Assert.Equal($"A{words}(x)B", HDocumentWalker.Text(inlines));

        var odt = new OdtBuilder { Body = $"<text:p>A<text:ruby><text:ruby-base>{words}</text:ruby-base><text:ruby-text>x</text:ruby-text></text:ruby>B</text:p>" }.Save(File("long.odt"));
        Assert.Equal($"A{words}B", HDocumentWalker.Text(Inlines(OdtReader.Read(odt, File("media")))));
    }

    [Fact]
    public void An_odt_ruby_takes_its_look_from_its_styles()
    {
        var odt = new OdtBuilder
        {
            Styles = "<style:style style:name=\"Rubies\" style:family=\"text\"><style:text-properties fo:font-size=\"6pt\" fo:color=\"#ff0000\"/></style:style>",
            ContentStyles = "<style:style style:name=\"Ru1\" style:family=\"ruby\"><style:ruby-properties style:ruby-align=\"left\" style:ruby-position=\"below\"/></style:style>",
            Body = "<text:p>A<text:ruby text:style-name=\"Ru1\"><text:ruby-base>漢<text:span>字</text:span></text:ruby-base><text:ruby-text text:style-name=\"Rubies\">かんじ</text:ruby-text></text:ruby>" +
                   "<text:ruby><text:ruby-base>東<text:tab/></text:ruby-base><text:ruby-text>x</text:ruby-text></text:ruby></text:p>",
        }.Save(File("a.odt"));

        var inlines = Inlines(OdtReader.Read(odt, File("media")));

        var ruby = Assert.Single(inlines.OfType<HRuby>());
        Assert.Equal(("漢字", "かんじ", true, HRubyAlign.Left, (int?)600, "#FF0000"), (ruby.Text, ruby.Small, ruby.Below, ruby.Align, ruby.SmallFormat.Size, ruby.SmallFormat.Color?.ToUpperInvariant()));
        Assert.Single(inlines.OfType<HTab>());
    }

    // ───────────────────────── Overlapping characters ─────────────────────────

    [Theory]
    [InlineData("0", "⓪")]
    [InlineData("1", "①")]
    [InlineData("20", "⑳")]
    [InlineData("21", "㉑")]
    [InlineData("35", "㉟")]
    [InlineData("36", "㊱")]
    [InlineData("50", "㊿")]
    [InlineData("51", null)]
    [InlineData("01", null)]
    [InlineData("Z", "Ⓩ")]
    [InlineData("z", "ⓩ")]
    [InlineData("ㅎ", "㉭")]
    [InlineData("하", "㉻")]
    [InlineData("十", "㊉")]
    [InlineData("財", "㊖")]
    [InlineData("男", "㊚")]
    [InlineData("印", "㊞")]
    [InlineData("夜", "㊰")]
    [InlineData("ヲ", "㋾")]
    [InlineData("祕", null)]
    public void Unicode_has_a_character_for_some_text_in_a_circle(string text, string? expected)
    {
        Assert.Equal(expected, new HCompose(text, Look, HComposeFrame.Circle).Enclosed);
        Assert.Null(new HCompose(text, Look, HComposeFrame.Rectangle).Enclosed);
    }

    [Fact]
    public void Numbers_in_a_filled_circle_have_characters_up_to_twenty()
    {
        static string? Filled(string text) => new HCompose(text, Look, HComposeFrame.Circle) { Reversed = true }.Enclosed;

        Assert.Equal(["❶", "❿", "⓫", "⓴", null, null, null], new[] { "1", "10", "11", "20", "21", "0", "가" }.Select(Filled));
    }

    [Fact]
    public void Characters_in_a_frame_go_to_word_as_its_enclosed_characters_and_back()
    {
        HCompose[] composes =
        [
            new("가나", Look, HComposeFrame.None),
            new("55", Look, HComposeFrame.Circle) { Scale = 50 },
            new("나", Look, HComposeFrame.Rectangle) { Reversed = true, Scale = 70 },
            new("X-", Look, HComposeFrame.Rhombus) { Overlap = true, Scale = 60 },
            new(",(\\", Look, HComposeFrame.Triangle) { Overlap = true, Scale = 60 },
            new("12", Look, HComposeFrame.Circle) { Scale = 70 },
        ];
        var path = File("a.docx");
        DocxWriter.Write(Document(composes), path);

        var inlines = Inlines(DocxReader.Read(path, File("media")));

        Assert.Equal([("가나", HComposeFrame.None, false, true, 100), ("55", HComposeFrame.Circle, false, false, 50), ("나", HComposeFrame.Rectangle, true, false, 70),
                ("X-", HComposeFrame.Rhombus, false, true, 60), (",(\\", HComposeFrame.Triangle, false, true, 60)],
            inlines.OfType<HCompose>().Select(c => (c.Text, c.Frame, c.Reversed, c.Overlap, c.Scale)));
        Assert.Equal("앞가나55나X-,(\\⑫뒤", HDocumentWalker.Text(inlines));
        var xml = Part(path, "word/document.xml");
        Assert.Contains("<w:instrText xml:space=\"preserve\"> eq \\o\\ac(</w:instrText>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("w:fldCharType=\"separate\"", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Characters_in_a_frame_stay_so_in_hwpx_and_hwp_and_are_their_text_elsewhere()
    {
        var compose = new HCompose("가나", Look, HComposeFrame.RoundedRectangle) { Scale = 70, Formats = [null, Look with { Bold = true }] };
        foreach (var (format, document) in Through(Document(compose, new HCompose("3", Look, HComposeFrame.Circle))))
        {
            if (format is "hwpx" or "hwp")
            {
                var read = Inlines(document).OfType<HCompose>().ToList();
                Assert.Equal((2, "가나", HComposeFrame.RoundedRectangle, false, 70), (read.Count, read[0].Text, read[0].Frame, read[0].Overlap, read[0].Scale));
                Assert.Null(read[0].Formats[0]);
                Assert.True(read[0].Formats[1]!.Value.Bold);
            }
            else
            {
                Assert.Equal("앞가나③뒤", HDocumentWalker.Text(Inlines(document)));
            }
        }
    }

    // ───────────────────────── Word's EQ fields ─────────────────────────

    private List<HInline> Field(string instruction, string result = "")
    {
        static string Mark(string type) => $"<w:r><w:fldChar w:fldCharType=\"{type}\"/></w:r>";
        var escaped = instruction.Replace("\"", "&quot;", StringComparison.Ordinal);
        var body = DocxBuilder.R("A") + Mark("begin") + $"<w:r><w:instrText xml:space=\"preserve\">{escaped}</w:instrText></w:r>" +
            (result.Length > 0 ? Mark("separate") + DocxBuilder.R(result) : "") + Mark("end") + DocxBuilder.R("B");
        return Inlines(DocxReader.Read(new DocxBuilder().Paragraph(DocxBuilder.P(body)).Save(File("eq.docx")), File("media")));
    }

    [Fact]
    public void Word_s_older_phonetic_guide_is_a_ruby()
    {
        var ruby = Assert.Single(Field("EQ \\* jc2 \\* \"Font:ＭＳ 明朝\" \\* hps12 \\o\\ad(\\s\\up 9(かんじ),漢字)").OfType<HRuby>());

        Assert.Equal(("漢字", "かんじ", HRubyAlign.SpreadAround, (int?)600, (int?)900), (ruby.Text, ruby.Small, ruby.Align, ruby.SmallFormat.Size, ruby.Raise));
    }

    [Theory]
    [InlineData("eq \\o\\ac(○,12)", "", "A12B")]
    [InlineData("eq \\o\\ac(○;12)", "", "A12B")] // the list separator of another country
    [InlineData("eq \\o\\ac(○,12)", "stale", "A12B")]
    [InlineData("eq \\f(1,2)", "", "AB")]
    [InlineData("eq \\f(1,2)", "1/2", "A1/2B")]
    [InlineData("eq \\o\\ac(○,12", "kept", "AkeptB")]
    [InlineData("eq \\o\\ac(○,\\f(1,2))", "kept", "AkeptB")]
    [InlineData("eq \\o(\\s\\up 9(x,y),z)", "kept", "AkeptB")]
    [InlineData("eq \\o((((((", "kept", "AkeptB")]
    [InlineData("eq \\*", "kept", "AkeptB")]
    [InlineData("eq", "kept", "AkeptB")]
    public void Eq_fields_of_another_form_keep_their_result(string instruction, string result, string expected)
    {
        Assert.Equal(expected, HDocumentWalker.Text(Field(instruction, result)));
    }

    [Fact]
    public void An_endless_eq_field_is_left_alone()
    {
        Assert.Equal("AkeptB", HDocumentWalker.Text(Field("eq \\o(" + string.Concat(Enumerable.Repeat("(,", 100_000)), "kept")));
    }
}
