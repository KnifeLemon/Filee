// Text that needs shaping: Arabic, Hebrew, the Indic scripts, Thai, ... (issues #185 Gujarati and #202 Arabic).
//  * Documents → PDF: rhwp draws such text unshaped, so a document with it goes to LibreOffice, or is refused with that
//    reason when LibreOffice is missing (ComplexScripts finds the text, RhwpConverter's PDF edges are Unshaped).
//  * PDF → DOCX / TXT: the reader takes ActualText, keeps marks with their letters in content-stream order, reads
//    right-to-left words and lines from the right and marks such paragraphs right to left.
// The PDFs are written glyph by glyph (GlyphPdfBuilder) the way the shaping engines leave them.

using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp;
using Filee.Engines.Infrastructure;
using Filee.Engines.Pdf;
using static Filee.Engines.Tests.DocxAssert;

namespace Filee.Engines.Tests;

public class ComplexScriptTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static string PlainText(string pdf) => PdfDocumentReader.PlainText(PdfDocumentReader.ReadText(pdf)).Trim();

    // ───────────────────────── Finding the text ─────────────────────────

    [Fact]
    public void Scripts_that_need_shaping_are_found_in_documents()
    {
        var folder = fx.NewFolder();
        string Docx(string name, string text, string? styles = null)
        {
            var builder = new DocxBuilder();
            if (styles is not null)
                builder.Styles = styles;
            builder.Paragraph(DocxBuilder.P(DocxBuilder.R(text)));
            return builder.Save(Path.Combine(folder, name));
        }
        string Text(string name, string text)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        Assert.Equal("Gujarati", ComplexScripts.FindInFile(Docx("gujarati.docx", "સૌરાષ્ટ્ર ઘરખેડ"), "docx"));
        Assert.Equal("Arabic", ComplexScripts.FindInFile(Docx("arabic.docx", "Report: مرحبا بالعالم"), "docx"));
        Assert.Null(ComplexScripts.FindInFile(Docx("plain.docx", "English, 한국어, 中文, Ελληνικά, Русский"), "docx"));
        // Style and font names per script are no text of the document.
        Assert.Null(ComplexScripts.FindInFile(Docx("styles.docx", "English only",
            $"<w:styles {DocxBuilder.Namespaces}><w:style w:type=\"paragraph\" w:styleId=\"Title\"><w:name w:val=\"عنوان\"/></w:style></w:styles>"), "docx"));

        Assert.Equal("Devanagari", ComplexScripts.FindInFile(Text("hindi.txt", "Title\nहिन्दी भाषा"), "txt"));
        Assert.Equal("Hebrew", ComplexScripts.FindInFile(Text("hebrew.html", "<p>&#x5E9;&#x5DC;&#x5D5;&#x5DD;</p>"), "html"));
        Assert.Equal("Thai", ComplexScripts.FindInFile(Text("thai.rtf", @"{\rtf1 \u3585?\u3634?}"), "rtf"));
        Assert.Null(ComplexScripts.FindInFile(Text("plain.md", "# Title\n\nC:\\users\\me and &#169; 2026"), "md"));
        Assert.Null(ComplexScripts.FindInFile(Text("binary.hwp", "ignored"), "hwp"));

        // Web archives: the HTML part, quoted-printable here, as Chrome saves it.
        const string Mhtml = "MIME-Version: 1.0\r\nContent-Type: multipart/related; boundary=\"b\"\r\n\r\n--b\r\n" +
                             "Content-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n" +
                             "<p>=E0=AA=B8=E0=AB=8C=E0=AA=B0=E0=AA=BE</p>\r\n--b--\r\n";
        Assert.Equal("Gujarati", ComplexScripts.FindInFile(Text("page.mhtml", Mhtml), "mhtml"));
        Assert.Null(ComplexScripts.FindInFile(Text("plain.mhtml", Mhtml.Replace("=E0=AA=B8=E0=AB=8C=E0=AA=B0=E0=AA=BE", "Hello")), "mhtml"));

        // OFD: the text of the pages (an official document in Uyghur), not the resource names.
        string Ofd(string name, string text)
        {
            var path = Path.Combine(folder, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using (var writer = new StreamWriter(zip.CreateEntry("Doc_0/Pages/Page_0/Content.xml").Open()))
                writer.Write($"<ofd:Page xmlns:ofd=\"http://www.ofdspec.org/2016\"><ofd:TextCode X=\"0\" Y=\"4\">{text}</ofd:TextCode></ofd:Page>");
            using (var writer = new StreamWriter(zip.CreateEntry("Doc_0/PublicRes.xml").Open()))
                writer.Write("<Res><Font ID=\"1\" FontName=\"UKIJ Tuz مرحبا\"/></Res>");
            return path;
        }
        Assert.Equal("Arabic", ComplexScripts.FindInFile(Ofd("uyghur.ofd", "ئۇيغۇرچە ھۆججەت"), "ofd"));
        Assert.Null(ComplexScripts.FindInFile(Ofd("chinese.ofd", "电子发票（普通发票）"), "ofd"));

        // Presentations: the slides, in every PowerPoint variant (a macro-enabled template too).
        string Slides(string name, string text)
        {
            var path = Path.Combine(folder, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using (var writer = new StreamWriter(zip.CreateEntry("ppt/slides/slide1.xml").Open()))
                writer.Write($"<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:t>{text}</a:t></p:sld>");
            return path;
        }
        foreach (var format in new[] { "pptx", "pptm", "potx", "potm", "ppsx", "ppsm" })
            Assert.Equal("Arabic", ComplexScripts.FindInFile(Slides($"arabic.{format}", "تقرير الربع الأول"), format));
    }

    [Fact]
    public void Scripts_without_widths_are_found_in_documents()
    {
        // rhwp#8143: rhwp's width tables cover only ASCII, Latin-1, general punctuation, math, the CJK forms and
        // Hangul, so a letter of any other script — Polish, Turkish, Vietnamese, Greek, Cyrillic, ... — is drawn
        // but laid out at a fixed half-em.
        var folder = fx.NewFolder();
        string Docx(string name, string text)
        {
            var builder = new DocxBuilder();
            builder.Paragraph(DocxBuilder.P(DocxBuilder.R(text)));
            return builder.Save(Path.Combine(folder, name));
        }
        string Text(string name, string text)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        Assert.Equal("Latin Extended", ComplexScripts.FindUnmeasuredInFile(Docx("polish.docx", "Zażółć gęślą jaźń"), "docx"));
        Assert.Equal("Latin Extended", ComplexScripts.FindUnmeasuredInFile(Text("vietnamese.md", "Tiếng Việt"), "md"));
        Assert.Equal("Greek", ComplexScripts.FindUnmeasuredInFile(Docx("greek.docx", "Αναφορά Report"), "docx"));
        Assert.Equal("Cyrillic", ComplexScripts.FindUnmeasuredInFile(Docx("russian.docx", "Отчёт за месяц"), "docx"));
        Assert.Equal("Cyrillic", ComplexScripts.FindUnmeasuredInFile(Text("russian.txt", "Заголовок\nтекст"), "txt"));
        Assert.Equal("Cyrillic", ComplexScripts.FindUnmeasuredInFile(Text("russian.md", "# Отчёт\n\ntext"), "md"));
        Assert.Equal("Armenian", ComplexScripts.FindUnmeasuredInFile(Text("armenian.txt", "Հայերեն տեքստ"), "txt"));
        Assert.Equal("Georgian", ComplexScripts.FindUnmeasuredInFile(Text("georgian.txt", "ქართული ტექსტი"), "txt"));
        // A precomposed é is Latin-1 and measured; e + ´ decomposed is not.
        Assert.Equal("combining marks", ComplexScripts.FindUnmeasuredInFile(Text("decomposed.md", "cafe\u0301"), "md"));

        // Latin-1 letters are measured, Hangul, CJK and the full-width forms are estimated right at a full em,
        // and text that needs shaping is the other scan's job.
        Assert.Null(ComplexScripts.FindUnmeasuredInFile(Docx("latin1.docx", "Ça été über Straße niño"), "docx"));
        Assert.Null(ComplexScripts.FindUnmeasuredInFile(Docx("korean.docx", "한국어 문서"), "docx"));
        Assert.Null(ComplexScripts.FindUnmeasuredInFile(Docx("japanese.docx", "日本語のテキスト"), "docx"));
        Assert.Null(ComplexScripts.FindUnmeasuredInFile(Docx("chinese.docx", "中文文档"), "docx"));
        Assert.Null(ComplexScripts.FindUnmeasuredInFile(Docx("fullwidth.docx", "ＡＢＣ"), "docx"));
        Assert.Null(ComplexScripts.FindUnmeasuredInFile(Docx("arabic.docx", "مرحبا بالعالم"), "docx"));
        Assert.Null(ComplexScripts.FindInFile(Docx("russian-2.docx", "Отчёт"), "docx"));
    }

    [Fact]
    public void A_lone_symbol_keeps_rhwp()
    {
        // A Greek letter or a unit between spaces (α, Ω, μ in a Korean report) draws fine on its own: only letters
        // inside a word overlap, so only they send a document away from rhwp.
        var folder = fx.NewFolder();
        string Text(string name, string text)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        Assert.Null(ComplexScripts.FindUnmeasuredInFile(Text("symbols.md", "각도 α = 30°, 저항 10 Ω, 두께 5 μm"), "md"));
        Assert.Equal("Greek", ComplexScripts.FindUnmeasuredInFile(Text("word.md", "결과: Αναφορά"), "md"));
        Assert.Equal("Cyrillic", ComplexScripts.FindUnmeasuredInFile(Text("short.md", "Да"), "md"));
    }

    [Fact]
    public void An_hwpx_stays_with_rhwp_for_unmeasured_letters()
    {
        // rhwp is the most faithful renderer for HWPX: Cyrillic in one only goes elsewhere when it needs shaping.
        var path = Path.Combine(fx.NewFolder(), "report.hwpx");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("Contents/section0.xml").Open());
            writer.Write("<hs:sec xmlns:hs=\"http://www.hancom.co.kr/hwpml/2011/section\"><hp:t xmlns:hp=\"x\">보고서 Отчёт</hp:t></hs:sec>");
        }
        Assert.Equal("Cyrillic", ComplexScripts.FindUnmeasuredInFile(path, "hwpx"));
        Assert.Null(new RhwpConverter().ScanScripts(path, "hwpx").WithoutWidths);
    }

    [Fact]
    public void A_character_reference_outside_unicode_is_skipped()
    {
        // &#1114112; (0x110000) and RTF \u-99999 (still negative past +0x10000) name no code point: a malformed
        // reference before a document's letters must not lose both answers of the scan to an exception.
        var folder = fx.NewFolder();
        string Text(string name, string text)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        var html = ComplexScripts.FindBothInFile(Text("bad-ref.html", "<p>&#1114112; &#x5E9;&#x5DC;</p>"), "html");
        Assert.Equal("Hebrew", html.Shaping);

        var rtf = ComplexScripts.FindBothInFile(Text("bad-ref.rtf", @"{\rtf1 \u-99999? ᒈ\u1513?\u1500?}"), "rtf");
        Assert.Equal("Hebrew", rtf.Shaping);
    }

    [Fact]
    public void Variation_selectors_are_not_unmeasured_text()
    {
        // U+FE0F picks an emoji's picture form (❤️, ✔️), U+E0100 an ideograph's registered variant (葛󠄀): the
        // zero-width mark rides on a letter rhwp measures, so it must not reroute the document.
        var folder = fx.NewFolder();
        var builder = new DocxBuilder();
        builder.Paragraph(DocxBuilder.P(DocxBuilder.R("Déjà vu ❤️ ✔️")));
        var docx = builder.Save(Path.Combine(folder, "emoji.docx"));
        var txt = Path.Combine(folder, "ivs.txt");
        File.WriteAllText(txt, "葛\U000E0100の本文", new UTF8Encoding(false));

        Assert.Null(ComplexScripts.FindBothInFile(docx, "docx").Unmeasured);
        Assert.Null(ComplexScripts.FindBothInFile(txt, "txt").Unmeasured);
    }

    [Fact]
    public void Both_answers_come_from_one_scan()
    {
        // Cyrillic before Arabic: the scan remembers the first unmeasured script while it looks on for shaping
        // text, so the file keeps both answers.
        var path = Path.Combine(fx.NewFolder(), "mixed.txt");
        File.WriteAllText(path, "Отчёт مرحبا", new UTF8Encoding(false));

        var (shaping, unmeasured) = ComplexScripts.FindBothInFile(path, "txt");
        Assert.Equal("Arabic", shaping);
        Assert.Equal("Cyrillic", unmeasured);
    }

    [Fact]
    public async Task Scripts_are_found_in_hwpx_sections()
    {
        var folder = fx.NewFolder();
        var txt = Path.Combine(folder, "tamil.txt");
        await File.WriteAllTextAsync(txt, "தமிழ் மொழி\n한글 문단", TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([txt], new Preset { TargetFormat = "hwpx" });
        Assert.Equal(JobState.Completed, job.State);

        Assert.Equal("Tamil", ComplexScripts.FindInFile(job.Outputs.Single(), "hwpx"));
        Assert.Null(ComplexScripts.FindInFile(await fx.MakeHwpxAsync(fx.NewFolder()), "hwpx"));
    }

    [Fact]
    public void Rhwp_says_it_draws_pdf_text_unshaped()
    {
        var rhwp = fx.Converters.Single(c => c.Id == "rhwp");
        Assert.All(rhwp.Edges.Where(e => e.To == "pdf"), e => Assert.True(e.Unshaped));
        Assert.All(rhwp.Edges.Where(e => e.To != "pdf"), e => Assert.False(e.Unshaped));
        Assert.IsAssignableFrom<ITextShapingCheck>(rhwp);
    }

    [Fact]
    public void A_file_is_scanned_again_once_its_text_changed()
    {
        // A file converted twice in a session — a watch folder, a document saved again — is scanned again:
        // an answer cached on the path would route its new text the old way.
        var path = Path.Combine(fx.NewFolder(), "report.md");
        File.WriteAllText(path, "A plain English report.", new UTF8Encoding(false));
        var rhwp = new RhwpConverter();

        var clean = rhwp.ScanScripts(path, "md");
        Assert.Null(clean.NeedsShaping);
        Assert.Null(clean.WithoutWidths);

        File.WriteAllText(path, "مرحبا بالعالم", new UTF8Encoding(false));
        Assert.Equal("Arabic", rhwp.ScanScripts(path, "md").NeedsShaping);
    }

    [Fact]
    public async Task A_gujarati_document_goes_to_libreoffice_or_is_refused_with_the_reason()
    {
        var available = fx.Converters.Where(c => fx.Catalog.StatusOf(c).IsAvailable).Select(c => c.Id).ToHashSet();
        Assert.SkipUnless(available.Contains("rhwp") || available.Contains("libreoffice"), "neither rhwp nor LibreOffice is available");
        var builder = new DocxBuilder();
        builder.Paragraph(DocxBuilder.P(DocxBuilder.R("સૌરાષ્ટ્ર ઘરખેડ ગણોત વહીવટ")));
        var docx = builder.Save(Path.Combine(fx.NewFolder(), "gujarati.docx"));

        var job = await fx.ConvertAsync([docx], new Preset { TargetFormat = "pdf" });

        var file = Assert.Single(job.Files);
        if (available.Contains("libreoffice"))
        {
            Assert.Equal(FileState.Done, file.State);
        }
        else
        {
            Assert.Equal(FileState.Failed, file.State);
            Assert.Equal("error.needs_shaping", file.ErrorKey);
            Assert.Equal("Gujarati", file.ErrorDetail);
        }
    }

    // ───────────────────────── Reading PDFs ─────────────────────────

    /// <summary>
    /// Text laid out like rhwp did: one glyph per character, a placeholder glyph (a dotted circle, here mapped to
    /// <paramref name="placeholder"/>) before every mark, bases overlapping the marks.
    /// </summary>
    private static void Unshaped(GlyphPdfBuilder pdf, string text, double x, double y, string placeholder, double size = 14)
    {
        foreach (var word in text.Split(' '))
        {
            foreach (var c in word)
            {
                if (char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark)
                {
                    pdf.Glyph(placeholder, x, y, 0.6 * size, size);
                    x += 0.6 * size;
                    var spacing = char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.SpacingCombiningMark;
                    pdf.Glyph(c.ToString(), x, y, spacing ? 0.27 * size : 0, size);
                    x += spacing ? 0.27 * size : 0;
                }
                else
                {
                    pdf.Glyph(c.ToString(), x - 0.1 * size, y, 0.55 * size, size);
                    x += 0.45 * size;
                }
            }
            x += 1.2 * size;
        }
    }

    [Fact]
    public void Text_drawn_without_shaping_is_read_in_its_logical_order()
    {
        // Issue #185's PDF: Gujarati from rhwp, its dotted circles mapped to U+0002; Hindi with them mapped to a vowel sign.
        var pdf = new GlyphPdfBuilder();
        Unshaped(pdf, "સૌરાષ્ટ્ર ઘરખેડ ગણોત", 72, 100, "\u0002");
        Unshaped(pdf, "भाषा में दस्तावेज़", 72, 140, "\u093F");
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "unshaped.pdf"));

        Assert.Equal("સૌરાષ્ટ્ર ઘરખેડ ગણોત\r\n\r\nभाषा में दस्तावेज़", PlainText(path));
    }

    [Fact]
    public void Actual_text_replaces_the_glyphs_it_covers()
    {
        // LibreOffice: a conjunct drawn as one glyph and a vowel sign drawn before its consonant carry their text.
        var pdf = new GlyphPdfBuilder();
        var x = 72.0;
        pdf.Glyph("ર", x, 100, 7).Glyph("\u0ABE", x += 7, 100, 4);
        pdf.ActualText("ષ્ટ્ર", p => p.Glyph("ષ", x += 4, 100, 12));
        x += 12 + 4;
        pdf.ActualText("નિ", p => p.Glyph("\u0ABF", x, 100, 3).Glyph("ન", x + 3, 100, 8));
        pdf.Glyph("ય", x += 11, 100, 8).Glyph("મ", x + 8, 100, 9);
        // Latin text keeps working on the same page, with an ActualText for a ligature.
        pdf.Run("Office ", 72, 130, 6);
        pdf.ActualText("fi", p => p.Glyph("ﬁ", 72 + 7 * 6, 130, 6));
        pdf.Run("le", 72 + 8 * 6, 130, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "actualtext.pdf"));

        Assert.Equal("રાષ્ટ્ર નિયમ\r\n\r\nOffice file", PlainText(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Actual_text_covers_dots_drawn_high_above_the_line(bool dotsFirst)
    {
        // Issue #1657: Nastaleeq dots have no width and sit up to 1.6 em above the line; their own text means nothing.
        var pdf = new GlyphPdfBuilder();
        pdf.ActualText("فر", p =>
        {
            if (dotsFirst)
                p.Glyph("?", 306, 88, 0);
            p.Glyph(">", 300, 100, 0);
            if (!dotsFirst)
                p.Glyph("?", 306, 88, 0);
            p.Glyph("فر", 300, 100, 12);
        });
        pdf.Run(Backwards("اہم"), 282, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "nastaleeq-dots.pdf"));

        Assert.Equal("فراہم", PlainText(path));
    }

    [Fact]
    public void Actual_text_over_a_latin_letter_without_a_width_on_another_line_is_refused()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.ActualText("label", p => p.Run("FIRST", 72, 100, 6).Glyph("A", 72, 112, 0));
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "latin-lines.pdf"));

        Assert.Equal("FIRST A", PlainText(path));
    }

    [Fact]
    public void Actual_text_over_an_urdu_letter_without_a_width_on_another_line_is_refused()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.ActualText("عنوان", p => p.Run(Backwards("پہلی"), 300, 100, 6).Glyph("ب", 300, 145, 0));
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-lines.pdf"));

        Assert.Equal("پہلی\r\n\r\nب", PlainText(path));
    }

    [Fact]
    public void Actual_text_over_two_lines_does_not_replace_their_glyphs()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.ActualText("label", p => p.Run(Backwards("پہلی"), 300, 100, 6).Run(Backwards("دوسری"), 294, 115, 6));
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "two-lines.pdf"));

        Assert.Equal("پہلی دوسری", PlainText(path));
    }

    [Fact]
    public void Vowel_signs_drawn_before_their_consonant_follow_it()
    {
        // Word's PDFs keep the visual order of ि and give no ActualText: ि क → कि.
        var pdf = new GlyphPdfBuilder();
        var x = 72.0;
        pdf.Glyph("\u093F", x, 100, 3).Glyph("क", x + 3, 100, 8).Glyph("स", x + 11, 100, 8).Glyph("\u0940", x + 19, 100, 3);
        x += 30;
        pdf.Glyph("\u093F", x, 100, 3).Glyph("ह", x + 3, 100, 7).Glyph("न्", x + 10, 100, 5).Glyph("द", x + 15, 100, 7).Glyph("\u0940", x + 22, 100, 3);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "prebase.pdf"));

        Assert.Equal("किसी हिन्दी", PlainText(path));
    }

    /// <summary>
    /// A right-to-left line as Word and LibreOffice draw it: words from the right edge leftwards, the glyphs of each
    /// word left to right (so an Arabic word's letters are reversed in the stream), numbers left to right.
    /// </summary>
    /// <returns>The left edge of the last word.</returns>
    private static double RightToLeft(GlyphPdfBuilder pdf, IEnumerable<string> words, double right, double y, double advance = 6)
    {
        var x = right + advance;
        foreach (var word in words)
        {
            x -= advance; // the space between words
            var visual = ComplexScripts.Direction(word) < 0 ? new string([.. word.Reverse()]) : word;
            x -= visual.Length * advance;
            pdf.Run(visual, x, y, advance);
        }
        return x;
    }

    /// <summary>A number with its sign as right-to-left text draws it: the digits first, then what stands on their left and right.</summary>
    private static GlyphPdfBuilder Marker(GlyphPdfBuilder pdf, string drawn, double x, double y)
    {
        foreach (var i in Enumerable.Range(0, drawn.Length).OrderBy(i => char.IsDigit(drawn[i]) ? 0 : 1))
            pdf.Run(drawn[i].ToString(), x + 8 * i, y, 8);
        return pdf;
    }

    [Fact]
    public async Task Arabic_is_read_from_right_to_left_into_a_right_to_left_paragraph()
    {
        // Issue #202: Arabic PDF → DOCX. A two-line paragraph with a number and an English word in it, a short one with
        // harakat (marks after their letter in the stream), then an English paragraph.
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["هذا", "نص", "عربي", "للاختبار", "مع", "كلمة", "English", "في", "الوسط", "والرقم", "وهذه", "جملة", "طويلة", "جدا"], 523, 100);
        // The second line ends the sentence: "2024." shows as ".2024" left of the last Arabic word.
        var end = RightToLeft(pdf, ["اللغة", "العربية", "جميلة", "2024"], 523, 115);
        pdf.Glyph(".", end - 6, 115, 6);
        // مُحَمَّد in visual order: د, م with fatha and shadda, ح with fatha, م with damma.
        pdf.Glyph("د", 470, 160, 6).Glyph("م", 476, 160, 6).Glyph("\u064E", 476, 160, 0).Glyph("\u0651", 476, 160, 0)
            .Glyph("ح", 482, 160, 6).Glyph("\u064E", 482, 160, 0).Glyph("م", 488, 160, 6).Glyph("\u064F", 488, 160, 0);
        pdf.Run("Plain English paragraph.", 72, 200, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "arabic.pdf"));

        Assert.Equal(
            "هذا نص عربي للاختبار مع كلمة English في الوسط والرقم وهذه جملة طويلة جدا اللغة العربية جميلة 2024.\r\n\r\n" +
            "مُحَمَّد\r\n\r\nPlain English paragraph.", PlainText(path));

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "docx" });
        Assert.Equal(JobState.Completed, job.State);
        var docx = job.Outputs.Single();
        ValidPackage(docx);
        var paragraphs = Body(docx).Descendants(W + "p").Where(p => p.Descendants(W + "t").Any()).ToList();
        Assert.Equal(3, paragraphs.Count);
        bool Bidi(XElement p) => p.Element(W + "pPr")?.Element(W + "bidi") is not null;
        Assert.Equal([true, true, false], paragraphs.Select(Bidi));
        // Arabic runs are right to left (Word then uses their complex script font and size), English ones are not.
        var runs = paragraphs[0].Descendants(W + "r").Where(r => r.Element(W + "t") is not null).ToList();
        Assert.All(runs.Where(r => ComplexScripts.Direction(r.Element(W + "t")!.Value) < 0), r => Assert.NotNull(r.Element(W + "rPr")?.Element(W + "rtl")));
        Assert.Empty(paragraphs[2].Descendants(W + "rtl"));
    }

    [Fact]
    public void Letters_that_slope_down_to_the_line_stay_in_their_word()
    {
        // Nastaleeq (Noto Nastaliq Urdu, Gulzar, Urdu Typesetting): a word's first letters are drawn above the line.
        // The line above is close enough for the ت to be nearer to it.
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["المعلومات", "موافقة"], 330, 86);
        pdf.Run(Backwards("دستخط"), 300, 100, 6)
            .Glyph("م", 264, 100, 6).Glyph("ی", 270, 99, 6).Glyph("س", 276, 94.5, 6).Glyph("ق", 282, 93, 6).Glyph("ت", 288, 88.5, 6).Glyph("َ", 288, 88.5, 0)
            .Run(Backwards("منظوری"), 222, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "nastaleeq-slope.pdf"));

        Assert.Equal("المعلومات موافقة دستخط تَقسیم منظوری", string.Join(' ', PlainText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }

    [Fact]
    public void A_tall_word_keeps_the_letters_far_above_the_line()
    {
        var pdf = new GlyphPdfBuilder();
        var tall = Backwards("مستقبلین");
        for (var i = 0; i < tall.Length; i++)
            pdf.Glyph(tall[i].ToString(), 252 + 6 * i, 100 - 4 * i, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "tall-word.pdf"));

        Assert.Equal("مستقبلین", PlainText(path));
    }

    [Fact]
    public void A_page_with_sloping_letters_is_not_turned_around()
    {
        // A ے that reaches back under its word comes out before the letter it follows, as if the word stood backwards.
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["ےک", "ےہ", "ےس"], 330, 100);
        pdf.Glyph("ر", 240, 100, 6).Glyph("پ", 246, 94, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "slope-direction.pdf"));

        Assert.Equal("ےک ےہ ےس پر", PlainText(path));
    }

    [Fact]
    public void A_sloping_word_leaves_hebrew_drawn_in_reading_order_as_it_is()
    {
        var pdf = new GlyphPdfBuilder();
        var x = 72.0;
        foreach (var word in "מרכז הספורט בירושלים הפתוח".Split(' '))
        {
            pdf.Run(word, x, 100, 6);
            x += (word.Length + 1) * 6;
        }
        pdf.Glyph("م", 240, 200, 6).Glyph("ت", 246, 195, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "slope-hebrew.pdf"));

        Assert.Equal("מרכז הספורט בירושלים הפתוח\r\n\r\nتم", PlainText(path));
    }

    [Fact]
    public void A_letter_a_hair_above_the_line_does_not_turn_a_page_drawn_in_reading_order_around()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run("البطولة", 72, 100, 6).Glyph("ا", 120, 100, 6).Glyph("ل", 126, 99.9, 6).Run("مفتوحة", 132, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "forward-rounding.pdf"));

        Assert.Equal("البطولة المفتوحة", PlainText(path));
    }

    [Theory]
    [InlineData("نعم", "لا", 2)]
    [InlineData("دبي", "الشارقة", 1)]
    [InlineData("כן", "לא", 0)] // only Arabic script slopes
    public void Two_labels_at_different_heights_stay_apart(string lower, string upper, double gap)
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards(lower), 230, 100, 6).Run(Backwards(upper), 230 + 6 * lower.Length + gap, 91, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "labels.pdf"));

        Assert.Equal(new[] { lower, upper }.Order(), PlainText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Order());
    }

    [Fact]
    public void A_label_whose_ink_is_all_above_another_one_stays_apart()
    {
        // The labels of two points; the أ has no gap of its own before its ink.
        var pdf = new GlyphPdfBuilder();
        pdf.Clear("ب", 200, 100, 12).Glyph("أ", 213, 91, 3);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "labels-points.pdf"));

        Assert.Equal(new[] { "أ", "ب" }.Order(), PlainText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Order());
    }

    [Fact]
    public void Spaced_letters_that_slope_stay_in_their_word()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Glyph("ت", 240, 100, 12).Glyph("ح", 253, 95, 12).Glyph("ت", 266, 90, 12);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "spaced-slope.pdf"));

        Assert.Equal("تحت", PlainText(path));
    }

    [Fact]
    public void A_label_a_little_above_the_end_of_another_one_stays_apart()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("دبي"), 230, 100, 6).Run(Backwards("الشارقة"), 249, 95, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "labels-close.pdf"));

        Assert.Equal("الشارقة دبي", PlainText(path));
    }

    [Fact]
    public void A_label_of_one_glyph_above_the_end_of_another_one_stays_apart()
    {
        // لا is one glyph: no next letter tells that it stands level, only the gap before its ink.
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("نعم"), 230, 100, 12).Clear("لا", 266, 91, 12);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "labels-glyph.pdf"));

        Assert.Equal(new[] { "نعم", "لا" }.Order(), PlainText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Order());
    }

    [Theory]
    [InlineData("سلام", 0)]
    [InlineData("م", 5)] // a word that slopes
    public void A_mark_drawn_before_its_letter_does_not_go_to_the_word_before_it(string word, double rise)
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards(word), 276, 105, 6).Glyph("ت", 276 + 6 * word.Length, 105 - rise, 6).Glyph("َ", 290, 160, 0).Glyph("ب", 290, 160, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "mark-first.pdf"));

        Assert.Equal("ت" + word + "\r\n\r\nبَ", PlainText(path));
    }

    [Theory]
    [InlineData(88)]
    [InlineData(91)]
    [InlineData(109)]
    [InlineData(112)]
    public void A_short_line_close_to_a_long_one_stays_a_line(double y)
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("ہے"), 318, y, 6);
        RightToLeft(pdf, ["دستخط", "منظوری", "تقسیم"], 330, 100);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "close-lines.pdf"));

        var words = PlainText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(y < 100 ? ["ہے", "دستخط", "منظوری", "تقسیم"] : ["دستخط", "منظوری", "تقسیم", "ہے"], words);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Urdu_words_that_touch_stay_apart_at_a_space_glyph(double spaceWidth)
    {
        // Nastaleeq spaces may have no advance, or overlap the words on both sides (3 points is 0.25 em).
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("پر"), 300, 100, 6)
            .Glyph(" ", 300 - spaceWidth / 2, 100, spaceWidth)
            .Run(Backwards("دستخط"), 270, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-space.pdf"));

        Assert.Equal("پر دستخط", PlainText(path));
    }

    [Fact]
    public void A_very_long_row_of_urdu_words_is_read_quickly()
    {
        var pdf = new GlyphPdfBuilder();
        const int words = 12_000;
        for (var i = 0; i < words; i++)
            pdf.Run(Backwards("پر"), 12 * (words - i), 100, 6).Glyph(" ", 12 * (words - i), 100, 0);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-long-row.pdf"));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var text = PlainText(path);
        Assert.Equal(words, text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w == "پر"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"{watch.Elapsed}");
    }

    [Fact]
    public void A_separately_drawn_full_stop_joins_its_word_without_a_space_glyph()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("دستخط"), 300, 100, 6).Glyph(".", 294, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-stop.pdf"));

        Assert.Equal("دستخط.", PlainText(path));
    }

    [Fact]
    public void A_suffix_drawn_before_its_prefix_joins_without_a_space_glyph()
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["شعبہ", "مالی"], 420, 100);
        pdf.Run("ance", 324, 100, 6).Run("Fin", 306, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-suffix.pdf"));

        Assert.Equal("شعبہ مالی Finance", PlainText(path));
    }

    [Fact]
    public void A_space_between_overlapping_clusters_keeps_only_the_nearest_boundary()
    {
        // The fatha on ں reaches across و. The space belongs between و and پر, leaving و and ں joined.
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("پر"), 300.6, 100, 6)
            .Glyph(" ", 300.6, 100, 0)
            .Glyph("و", 300, 100, 0.6)
            .Glyph("ں", 294, 100, 6)
            .Glyph("َ", 299.8, 100, 1);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-overlap.pdf"));

        Assert.Equal("پر وںَ", PlainText(path));
    }

    [Fact]
    public void A_wide_mark_does_not_move_the_space_to_the_next_boundary()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("پر"), 300.6, 100, 6)
            .Glyph(" ", 300.6, 100, 0)
            .Glyph("و", 300, 100, 0.48)
            .Glyph("ں", 294, 100, 6)
            .Glyph("َ", 299.8, 100, 1.4);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-wide-mark.pdf"));

        Assert.Equal("پر وںَ", PlainText(path));
    }

    [Fact]
    public void Words_a_space_sets_free_do_not_turn_the_page_around()
    {
        // رد is a word, and also در backwards.
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("رد"), 300, 100, 6).Glyph(" ", 300, 100, 0).Run(Backwards("عمل"), 282, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-direction.pdf"));

        Assert.Equal("رد عمل", PlainText(path));
    }

    [Fact]
    public void A_space_at_the_edge_of_a_gap_does_not_split_the_pieces_beside_it()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("پر"), 300.6, 100, 6).Glyph("و", 300, 100, 0.6).Glyph(" ", 300, 100, 0).Run(Backwards("دستخط"), 264, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-gap-edge.pdf"));

        Assert.Equal("پرو دستخط", PlainText(path));
    }

    [Fact]
    public void A_space_at_the_end_of_a_line_does_not_split_its_last_word()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("پر"), 300.6, 100, 6).Glyph("و", 300, 100, 0.6).Glyph(" ", 300, 100, 0);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-line-end.pdf"));

        Assert.Equal("پرو", PlainText(path));
    }

    [Fact]
    public void A_space_under_a_full_stop_does_not_split_the_word_before_it()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("دع"), 300.6, 100, 6).Glyph("ا", 300, 100, 0.6).Glyph(" ", 298, 100, 3).Glyph(".", 298, 100, 2);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-stop-after-narrow.pdf"));

        Assert.Equal("دعا.", PlainText(path));
    }

    [Fact]
    public void A_space_over_a_one_letter_word_still_splits_it_off()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("علم"), 300, 100, 6).Glyph(" ", 298, 100, 3).Glyph("و", 298, 100, 2)
            .Glyph(" ", 294, 100, 4).Run(Backwards("ادب"), 276, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-one-letter.pdf"));

        Assert.Equal("علم و ادب", PlainText(path));
    }

    [Fact]
    public void A_space_over_a_small_sign_between_touching_words_still_splits_them()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("جاتا"), 302, 100, 6).Glyph("*", 300, 100, 2).Glyph(" ", 299.4, 100, 3).Run(Backwards("ہے"), 288, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-space-over-sign.pdf"));

        Assert.Equal("جاتا* ہے", PlainText(path));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(2.4, 2)] // Arabic Typesetting
    public void A_space_drawn_under_a_full_stop_does_not_take_it_off_its_word(double spaceWidth, double stopWidth)
    {
        // Word draws the space after a sentence at the full stop's own place.
        var pdf = new GlyphPdfBuilder();
        var end = RightToLeft(pdf, ["منظوری", "دی", "2024"], 420, 100);
        pdf.Glyph(" ", end - stopWidth, 100, spaceWidth).Glyph(".", end - stopWidth, 100, stopWidth);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-space-under-stop.pdf"));

        Assert.Equal("منظوری دی 2024.", PlainText(path));
    }

    [Fact]
    public void A_space_glyph_with_ink_inside_a_word_leaves_it_whole()
    {
        // Word names the stroke before س a space: السنوي is drawn نوي, the stroke, الس.
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("نوي"), 300, 100, 6).DrawnSpace(318, 100).Run(Backwards("الس"), 318, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "ink-in-word.pdf"));

        Assert.Equal("السنوي", PlainText(path));
    }

    [Fact]
    public void Words_apart_on_the_page_split_where_every_space_draws_a_box()
    {
        // A font without a space glyph shows its empty box instead. Drawn left to right, gaps of 2 points (a sixth of an
        // em) don't split the words by themselves: the box has to.
        var pdf = new GlyphPdfBuilder();
        pdf.Run("Filee", 228, 100, 6).DrawnSpace(259, 100)
            .Run(Backwards("السنوي"), 260, 100, 6).DrawnSpace(297, 100)
            .Run(Backwards("التقرير"), 298, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "box-spaces.pdf"));

        Assert.Equal("التقرير السنوي Filee", PlainText(path));
    }

    [Fact]
    public void A_space_from_actual_text_keeps_touching_urdu_words_apart()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run(Backwards("پر"), 300, 100, 6);
        pdf.ActualText(" ", p => p.Glyph("x", 300, 100, 0));
        pdf.Run(Backwards("دستخط"), 270, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-actual-space.pdf"));

        Assert.Equal("پر دستخط", PlainText(path));
    }

    [Fact]
    public async Task Latin_and_urdu_bracket_pairs_keep_their_own_direction_in_one_paragraph()
    {
        var pdf = new GlyphPdfBuilder();
        // (DDF) is drawn in Latin order. The Urdu pair's ToUnicode entries name the glyphs as drawn.
        RightToLeft(pdf, ["یہ", "اہم", "سرکاری", "مالی", "امور", "(DDF)", "Finance", "Director", "Deputy", ")مالی(", "شعبہ", "کے", "لیے"], 523, 100);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-brackets.pdf"));

        const string expected = "یہ اہم سرکاری مالی امور Deputy Director Finance (DDF) (مالی) شعبہ کے لیے";
        Assert.Equal(expected, PlainText(path));

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "docx" });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(expected, string.Concat(Body(job.Outputs.Single()).Descendants(W + "t").Select(t => t.Value)));
    }

    [Fact]
    public void Two_latin_groups_in_a_row_leave_an_urdu_pair_to_be_turned()
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["یہ", "اہم", "سرکاری", "امور", "(HR)", "(DDF)", "Finance", ")مالی(", "شعبہ"], 523, 100);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-two-groups.pdf"));

        Assert.Equal("یہ اہم سرکاری امور Finance (DDF) (HR) (مالی) شعبہ", PlainText(path));
    }

    [Theory]
    [InlineData(")1(", "(25)", "(1)")] // the marker's brackets and the amount's as Word leaves them
    [InlineData("(1)", ")25(", "(1)")]
    [InlineData(")1", "(25)", "1)")]
    public void The_brackets_of_a_right_to_left_marker_do_not_change_how_those_of_its_amount_are_read(string marker, string amount, string read)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, marker.Replace('1', (char)('0' + i)), 505, 78 + 22 * i);
            RightToLeft(pdf, ["رسوم", "التوصيل", "إلى", "الموقع", amount], 465, 78 + 22 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list-brackets.pdf"));

        Assert.StartsWith($"{read}\tرسوم التوصيل إلى الموقع (25)\r\n", PlainText(path));
    }

    [Theory]
    [InlineData("Total: AED 25 - 50")]
    [InlineData("Tel: 04 555 7777")]
    [InlineData("Total: (25.00) (5%)")]
    [InlineData("-1")]
    [InlineData(".75")]
    public void Numbers_of_a_right_to_left_item_right_above_a_latin_line_keep_their_order(string amount)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["رسوم", "التوصيل", "إلى", "الموقع", .. i < 3 ? [] : (string[])[.. amount.Contains(':') ? [] : (string[])["عند", "التسليم"], .. amount.Split(' ').Reverse()]], 490, 84 + 16 * i, advance: 8);
        }
        pdf.Run("Additional fees apply for deliveries outside the city.", 72, 148, 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-above-latin.pdf"));

        var text = PlainText(path);
        Assert.Contains(amount, text);
        Assert.StartsWith("1.\tرسوم التوصيل إلى الموقع\r\n\r\n2.\tرسوم", text);
    }

    [Fact]
    public void Numbers_in_a_row_of_latin_and_right_to_left_text_keep_their_order()
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            pdf.Run("Delivery charges", 72, 84 + 16 * i, 8);
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["التوصيل", "7777", "555", "04"], 465, 84 + 16 * i, advance: 8);
        }
        for (var i = 0; i < 20; i++)
            pdf.Run("The fees apply to all deliveries of this year.", 72, 180 + 16 * i, 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-latin-row.pdf"));

        Assert.Equal(4, PlainText(path).Split("04 555 7777").Length);
    }

    [Theory]
    [InlineData(72, 8)] // English text beside the list
    [InlineData(300, 5)] // a small note under it
    public void A_latin_line_that_cannot_join_a_right_to_left_item_leaves_its_marker(double left, double advance)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["التوصيل", "7777", "555", "04"], 490, 84 + 16 * i, advance: 8);
        }
        pdf.Run("Delivery fees", left, 146, advance, advance == 8 ? 12 : 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-latin-apart.pdf"));

        Assert.Contains("3.\tالتوصيل", PlainText(path));
    }

    [Theory]
    [InlineData("kg 20 - 10", "10 - kg 20")]
    [InlineData("USD 15 .2024", "2024. USD 15")]
    [InlineData("AED ٤٥٠ ٢", "٢ AED ٤٥٠")]
    [InlineData("AED 3 250", "250 AED 3")] // three times
    [InlineData("AED 4 250.00-", "-250.00 AED 4")]
    public void Numbers_before_a_latin_word_keep_their_order_in_right_to_left_text(string drawn, string read)
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["وزن", "الحديد", .. drawn.Split(' ').Reverse(), "حسب", "العقد"], 490, 100, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-unit.pdf"));

        Assert.Equal($"وزن الحديد {read} حسب العقد", PlainText(path));
    }

    [Theory]
    [InlineData("(1,250.00)")]
    [InlineData(": -1")]
    [InlineData(": .75")]
    [InlineData("، -1")]
    [InlineData(") 2 450.50")]
    public void An_amount_between_a_long_right_to_left_item_and_a_note_stays_as_it_is(string amount)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, [.. Enumerable.Repeat("شخصية", i * 3)], 490, 84 + 16 * i, advance: 8);
        }
        var right = 490.0;
        foreach (var part in amount.Split(' ').Reverse())
        {
            pdf.Run(part, right - 8 * part.Length, 148, 8);
            right -= 8 * part.Length + 4;
        }
        RightToLeft(pdf, ["خصم", "(نقدا)"], 490, 164, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amount-note.pdf"));

        Assert.Contains(amount, PlainText(path));
    }

    [Fact]
    public void An_urdu_pair_around_a_latin_abbreviation_is_still_turned()
    {
        // The Urdu pair's ToUnicode entries name the glyphs as drawn; its second bracket stands next to (DDF).
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["یہ", "اہم", "سرکاری", ")مالی", "(DDF)", "(Finance", "شعبہ"], 523, 100);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "urdu-nested-brackets.pdf"));

        Assert.Equal("یہ اہم سرکاری (مالی Finance (DDF)) شعبہ", PlainText(path));
    }

    [Theory]
    // Issue #979, as Chrome (Skia) and LibreOffice leave them: the glyph drawn at the left of "(3)" stands for ")".
    [InlineData(")3(", "البطولة المفتوحة (3) في الرياض")]
    // As engines leave them whose ToUnicode entries name the glyph drawn: "(" at the left, so the paragraph reads ")3(".
    [InlineData("(3)", "البطولة المفتوحة (3) في الرياض")]
    public void Brackets_around_a_number_stay_around_it_in_right_to_left_text(string drawn, string expected)
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["البطولة", "المفتوحة", drawn, "في", "الرياض"], 523, 100);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "brackets.pdf"));

        Assert.Equal(expected, PlainText(path));
    }

    [Fact]
    public void Punctuation_around_latin_words_and_numbers_goes_to_the_side_it_is_read_on()
    {
        // The brackets belong to the Arabic around them (drawn from the right: "(" then the Latin words left to right),
        // a percent sign to its number, and two numbers read from the right like the text.
        var pdf = new GlyphPdfBuilder();
        var end = RightToLeft(pdf, ["الفريق", "يضم", "Pace(", ")Robo", "50%", "جديد", ",10", "20"], 523, 100);
        pdf.Glyph(".", end - 6, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "neutrals.pdf"));

        Assert.Equal("الفريق يضم (Robo Pace) 50% جديد 10, 20.", PlainText(path));
    }

    [Fact]
    public void Brackets_around_an_arabic_word_in_english_text_stay_around_it()
    {
        // Left to right the bracket pair stays outside the Arabic word: "(" at its left, ")" at its right.
        var pdf = new GlyphPdfBuilder();
        pdf.Run("Open", 72, 100, 6);
        pdf.Run("(" + Backwards("البطولة") + ")", 102, 100, 6);
        pdf.Run("tournament", 162, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "ltr-brackets.pdf"));

        Assert.Equal("Open (البطولة) tournament", PlainText(path));
    }

    [Fact]
    public void Presentation_forms_become_letters()
    {
        // Some engines map their glyphs to the positional forms: البطولة drawn left to right from its last letter, then
        // the lam-alef ligature on its left.
        var pdf = new GlyphPdfBuilder();
        pdf.Run("ﺔﻟﻮﻄﺒﻟﺍ", 300, 100, 6);
        pdf.Run("ﻻ", 280, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "forms.pdf"));

        Assert.Equal("البطولة لا", PlainText(path));
    }

    [Theory]
    [InlineData("البطولة المفتوحة في الرياض")]
    [InlineData("قيمة الفاتورة كاملة")] // no common word: the letters that only end a word tell
    [InlineData("گزارش فروش در این شرکت به ریال")] // Persian: no ة or ى, the common words tell
    [InlineData("یہ منصوبہ اب مکمل ہو چکا ہے اور سب لوگ بہت خوش ہیں")] // Urdu: اب is Persian با from the other side
    [InlineData("نیا ہے")]
    [InlineData("یہ نیا تھا")]
    [InlineData("ماں")]
    [InlineData("رد عمل ہے")]
    [InlineData("موسم نم ہے")]
    [InlineData("با تو")]
    [InlineData("این کتاب")]
    [InlineData("نیا ہے\nبا تو")] // an Urdu and a Persian line on one page
    [InlineData("מרכז הספורט בירושלים הפתוח")] // Hebrew: the final forms tell
    [InlineData("فريق RoboPace يضم 8 مهندسين في المدرسة")]
    public void Text_drawn_left_to_right_in_reading_order_is_not_turned_around(string text)
    {
        // rhwp (no right-to-left layout) draws characters left to right as they come: reading them from the right would
        // give ةلوطبلا for البطولة.
        var pdf = new GlyphPdfBuilder();
        var y = 100.0;
        foreach (var line in text.Split('\n'))
        {
            var x = 72.0;
            foreach (var word in line.Split(' '))
            {
                pdf.Run(word, x, y, 6);
                x += (word.Length + 1) * 6;
            }
            y += 60;
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "forward.pdf"));

        Assert.Equal(text.Replace("\n", "\r\n\r\n", StringComparison.Ordinal), PlainText(path));
    }

    [Theory]
    [InlineData("البطولة المفتوحة في الرياض")]
    [InlineData("قيمة الفاتورة كاملة")]
    [InlineData("گزارش فروش در این شرکت به ریال")]
    [InlineData("یہ منصوبہ اب مکمل ہو چکا ہے اور سب لوگ بہت خوش ہیں")]
    [InlineData("نیا ہے")]
    [InlineData("یہ نیا تھا")]
    [InlineData("اب کام بند کرو")] // no letter that only Urdu uses
    [InlineData("ہوم ورک")] // ورک is کرو backwards: کرو stays out of the common words
    [InlineData("کامیون ماک")] // ماک is کام backwards: کام never counts backwards
    [InlineData("ماں")]
    [InlineData("رد عمل ہے")]
    [InlineData("موسم نم ہے")]
    [InlineData("با تو")]
    [InlineData("این کتاب")]
    [InlineData("نیا ہے\nبا تو")]
    [InlineData("מרכז הספורט בירושלים הפתוח")]
    public void Text_drawn_visually_is_not_taken_for_text_drawn_forward(string text)
    {
        var pdf = new GlyphPdfBuilder();
        var y = 100.0;
        foreach (var line in text.Split('\n'))
        {
            RightToLeft(pdf, line.Split(' '), 523, y);
            y += 60;
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "visual.pdf"));

        Assert.Equal(text.Replace("\n", "\r\n\r\n", StringComparison.Ordinal), PlainText(path));
    }

    [Fact]
    public void The_parts_of_a_tabbed_right_to_left_row_read_from_the_right()
    {
        // A form: a label at the right, its value far to the left of it (a tab), both right to left.
        var pdf = new GlyphPdfBuilder();
        for (var row = 0; row < 3; row++)
        {
            RightToLeft(pdf, ["اسم", "الشركة"], 523, 100 + row * 40, advance: 12);
            RightToLeft(pdf, ["شركة", "الرياض"], 200, 100 + row * 40, advance: 12);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "tabbed.pdf"));

        Assert.StartsWith("اسم الشركة\tشركة الرياض", PlainText(path));
    }

    [Theory]
    [InlineData(".1", ".2", "1.", "2.", 40)]
    [InlineData(".1", ".2", "1.", "2.", 17)] // too close to its text for a column gap
    [InlineData("۔1", "۔2", "1۔", "2۔", 40)]
    [InlineData(")1(", ")2(", "(1)", "(2)", 17)]
    [InlineData(".١", ".٢", "١.", "٢.", 40)]
    [InlineData("-1", "-2", "1-", "2-", 40)]
    [InlineData("•", "•", "•", "•", 40)]
    public async Task Numbers_of_a_right_to_left_list_stay_with_their_items(string first, string second, string one, string two, double gap)
    {
        // Letters 8 pt apart in boxes of 12 pt leave a space of a third of an em, as in real text.
        // Issue #1657: the numbers stood in paragraphs of their own, or an item ran on into the next one.
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["يقدم", "هذا", "السجل", "معلومات", "عن", "الصلاحيات", "المالية", "في", "المؤسسة"], 523, 100, advance: 8);
        Marker(pdf, first, 505, 122);
        RightToLeft(pdf, ["هل", "منحت", "هذه", "الصلاحية", "بموجب", "قرار", "مكتوب", "من", "الجهة"], 505 - gap, 122, advance: 8);
        RightToLeft(pdf, ["حتى", "يكتمل", "السجل."], 505 - gap, 138, advance: 8);
        Marker(pdf, second, 505, 160);
        RightToLeft(pdf, ["تفاصيل", "الشيك."], 505 - gap, 160, advance: 8);
        Marker(pdf, second.Replace('2', '3').Replace('٢', '٣'), 505, 182);
        RightToLeft(pdf, ["أسماء", "الموقعين."], 505 - gap, 182, advance: 8);
        RightToLeft(pdf, ["يجب", "إيداع", "نسخة", "في", "المكتب."], 523, 204, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list.pdf"));

        Assert.Equal([
            "يقدم هذا السجل معلومات عن الصلاحيات المالية في المؤسسة",
            one + "\tهل منحت هذه الصلاحية بموجب قرار مكتوب من الجهة حتى يكتمل السجل.",
            two + "\tتفاصيل الشيك.",
            two.Replace('2', '3').Replace('٢', '٣') + "\tأسماء الموقعين.",
            "يجب إيداع نسخة في المكتب.",
        ], PlainText(path).Split("\r\n\r\n"));

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "docx" });
        var items = Body(job.Outputs.Single()).Descendants(W + "p").Where(p => p.Descendants(W + "tab").Any(t => t.Parent!.Name == W + "r")).ToList();
        Assert.Equal(3, items.Count);
        Assert.All(items, p => Assert.NotNull(p.Element(W + "pPr")!.Element(W + "bidi")));
        Assert.NotNull(items[0].Element(W + "pPr")!.Element(W + "ind")?.Attribute(W + "hanging"));
    }

    [Fact]
    public async Task An_item_of_a_right_to_left_list_with_mostly_latin_text_stays_right_to_left()
    {
        var pdf = new GlyphPdfBuilder();
        Marker(pdf, "۔7", 505, 100);
        RightToLeft(pdf, ["Finance", "Director", "Deputy", "Commissioner", "اور"], 470, 100, advance: 8);
        RightToLeft(pdf, ["کے", "درمیان", "تقسیم۔"], 470, 116, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list-latin.pdf"));

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "docx" });

        var paragraph = Assert.Single(Body(job.Outputs.Single()).Descendants(W + "p"), p => p.Descendants(W + "t").Any());
        Assert.NotNull(paragraph.Element(W + "pPr")!.Element(W + "bidi"));
        Assert.StartsWith("7۔", string.Concat(paragraph.Descendants(W + "t").Select(t => t.Value)));
    }

    [Fact]
    public async Task An_english_line_with_an_arabic_word_and_a_number_at_its_end_stays_left_to_right()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run("The", 72, 100, 6).Run("word", 96, 100, 6).Run(Backwards("كتاب"), 126, 100, 6).Run("is", 156, 100, 6).Run("explained", 174, 100, 6).Run("(3)", 244, 100, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "english-number.pdf"));

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "docx" });

        Assert.Equal("The word كتاب is explained (3)", PlainText(path));
        Assert.Empty(Body(job.Outputs.Single()).Descendants(W + "bidi"));
    }

    [Fact]
    public void A_right_to_left_list_does_not_tab_the_rows_around_it()
    {
        // The rows under the list start where its number does, and the gap of the list says nothing about theirs.
        var pdf = new GlyphPdfBuilder();
        Marker(pdf, "۔1", 505, 100);
        RightToLeft(pdf, ["تفاصيل", "الشيك"], 465, 100, advance: 8);
        pdf.Run("2021", 505, 142, 8);
        RightToLeft(pdf, ["رقم", "الملف"], 465, 142, advance: 8);
        pdf.Run("-5", 505, 182, 8);
        RightToLeft(pdf, ["درجة", "الحرارة"], 499, 182, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-rows.pdf"));

        Assert.Equal(["1۔\tتفاصيل الشيك", "رقم الملف", "2021", "5- درجة الحرارة"], PlainText(path).Split("\r\n\r\n"));
    }

    [Fact]
    public void An_amount_in_brackets_keeps_the_tabs_of_its_column()
    {
        // An invoice without lines: only the row of the discount has a gap wide enough to tell the column by itself.
        var pdf = new GlyphPdfBuilder();
        Marker(pdf, "(25)", 450, 100).Run("145", 450, 118, 8).Run("3045", 450, 136, 8);
        RightToLeft(pdf, ["الخصم"], 360, 100, advance: 8);
        RightToLeft(pdf, ["إجمالي", "ضريبة", "القيمة", "المضافة"], 405, 118, advance: 8);
        RightToLeft(pdf, ["المبلغ", "الإجمالي", "بعد", "الضريبة"], 410, 136, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-invoice.pdf"));

        Assert.Equal(["(25)\tالخصم", "145\tإجمالي ضريبة القيمة المضافة", "3045\tالمبلغ الإجمالي بعد الضريبة"], PlainText(path).Split("\r\n\r\n"));
    }

    [Fact]
    public void A_number_in_brackets_at_the_start_of_a_wrapped_line_stays_in_its_paragraph()
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["يلتزم", "الطرف", "الثاني", "بأحكام", "القانون", "الاتحادي", "رقم"], 523, 100, advance: 8);
        RightToLeft(pdf, [")15(", "لسنة", "2020", "بشأن", "حماية", "المستهلك."], 523, 116, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-citation.pdf"));

        Assert.Equal("يلتزم الطرف الثاني بأحكام القانون الاتحادي رقم (15) لسنة 2020 بشأن حماية المستهلك.", PlainText(path));
    }

    [Theory]
    [InlineData(".3", "3.", 4)]
    [InlineData("۔3", "3۔", 4)]
    [InlineData(".3", "3.", 12)] // justified: every gap is as wide as a tab
    public void A_section_number_at_the_start_of_a_wrapped_line_stays_in_its_paragraph(string drawn, string number, double gap)
    {
        var pdf = new GlyphPdfBuilder();
        void Line(string[] words, double top)
        {
            var right = 523.0;
            foreach (var word in words)
            {
                Marker(pdf, char.IsLetter(word[0]) ? Backwards(word) : word, right - 8 * word.Length, top);
                right -= 8 * word.Length + gap;
            }
        }
        Line(["تطبق", "الشروط", "الواردة", "في", "المادة", "رقم"], 100);
        Line([drawn, "ويلتزم", "الموظف", "بتقديم", "الطلب", "مكتوبا"], 116);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-section.pdf"));

        Assert.Equal($"تطبق الشروط الواردة في المادة رقم {number} ويلتزم الموظف بتقديم الطلب مكتوبا", PlainText(path));
    }

    [Fact]
    public void A_section_number_before_the_only_word_of_a_justified_line_stays_in_its_paragraph()
    {
        // A narrow column: one ordinary space takes all the room that is left in the line.
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["مراجعة", "البنود"], 523, 100, advance: 8);
        Marker(pdf, ".3", 507, 116).Run(Backwards("المستندات"), 419, 116, 8);
        RightToLeft(pdf, ["المطلوبة", "هنا."], 523, 132, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-narrow.pdf"));

        Assert.Equal("مراجعة البنود 3. المستندات المطلوبة هنا.", PlainText(path));
    }

    [Theory]
    [InlineData(3)] // two paragraphs that wrap at the same place
    [InlineData(2)] // the second one ends on the line with the number
    [InlineData(0)] // the page number stands in line with the text
    [InlineData(-1)] // a bullet whose text starts where the number's does
    public void A_wrapped_section_number_stays_in_its_paragraph_whatever_else_the_page_numbers(int secondParagraphLines)
    {
        var pdf = new GlyphPdfBuilder();
        void Paragraph(string number, double top, int lines)
        {
            RightToLeft(pdf, ["تطبق", "الشروط", "الواردة", "في", "المادة", "رقم"], 523, top, advance: 8);
            Marker(pdf, number, 523 - 8 * number.Length, top + 16);
            RightToLeft(pdf, ["ويلتزم", "الموظف", "بتقديم", "الطلب"], 485, top + 16, advance: 8); // two spaces after the full stop
            if (lines == 3)
                RightToLeft(pdf, ["مكتوبا", "إلى", "الإدارة."], 523, top + 32, advance: 8);
        }
        Paragraph(".12", 100, secondParagraphLines < 0 ? 2 : 3);
        if (secondParagraphLines > 0)
            Paragraph(".15", 180, secondParagraphLines);
        else if (secondParagraphLines < 0)
        {
            pdf.Run("•", 515, 180, 8);
            RightToLeft(pdf, ["صورة", "شخصية"], 485, 180, advance: 8);
        }
        else
            Marker(pdf, ")1(", 499, 700);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-sections.pdf"));

        const string start = "تطبق الشروط الواردة في المادة رقم 12. ويلتزم الموظف بتقديم الطلب";
        const string paragraph = start + " مكتوبا إلى الإدارة.";
        var paragraphs = PlainText(path).Split("\r\n\r\n");
        Assert.Equal(2, paragraphs.Length);
        Assert.Equal(secondParagraphLines < 0 ? start : paragraph, paragraphs[0]);
        if (secondParagraphLines > 0)
            Assert.Equal((secondParagraphLines == 3 ? paragraph : start).Replace("12", "15"), paragraphs[1]);
    }

    [Fact]
    public void A_list_typed_with_a_space_after_its_numbers_keeps_its_wrapped_lines()
    {
        // Typed by hand, without a tab or a hanging indent: the second line of an item starts under its number.
        var pdf = new GlyphPdfBuilder();
        void Item(string number, string[] first, string[]? second, double top)
        {
            Marker(pdf, number, 523 - 8 * number.Length, top);
            RightToLeft(pdf, first, 523 - 8 * number.Length - 10, top, advance: 8);
            if (second is not null)
                RightToLeft(pdf, second, 523, top + 16, advance: 8);
        }
        Item(".1", ["هل", "منحت", "هذه", "الصلاحية", "بموجب", "قرار", "مكتوب", "من", "الجهة", "المختصة"], ["حتى", "يكتمل", "السجل."], 100);
        Item(".2", ["تفاصيل", "الشيك."], null, 132);
        Item(".3", ["اسم", "الجهة", "التي", "وافقت", "على", "القرار", "وتاريخه", "ورقم", "الملف", "وجميع"], ["المستندات", "المؤيدة."], 148);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-typed-list.pdf"));

        var paragraphs = PlainText(path).Split("\r\n\r\n");

        Assert.Equal(3, paragraphs.Length);
        Assert.EndsWith("حتى يكتمل السجل.", paragraphs[0]);
        Assert.EndsWith("المستندات المؤيدة.", paragraphs[2]);
    }

    [Fact]
    public void The_numbers_of_a_long_right_to_left_list_with_a_wide_tab_are_no_column()
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["يلتزم", "الطرف", "الثاني", "بتقديم", "جميع", "المستندات", "المطلوبة", "إلى", "الإدارة", "المختصة"], 523, 100, advance: 8);
        for (var i = 1; i <= 6; i++)
        {
            Marker(pdf, $".{i}", 507, 116 + 16 * i);
            RightToLeft(pdf, ["صورة", "عن", "جواز", "السفر"], 470, 116 + 16 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-wide-tab.pdf"));

        Assert.Equal(Enumerable.Range(1, 6).Select(i => $"{i}.\tصورة عن جواز السفر"), PlainText(path).Split("\r\n\r\n").Skip(1));
    }

    [Theory]
    [InlineData(1, "", "1125")]
    [InlineData(0.5, "", "1125")] // centred
    [InlineData(1, "AED", "1125")]
    [InlineData(1, "", "-")] // no charge
    [InlineData(1, "", "-26")] // counts down to the next one
    public void Discounts_in_a_column_of_amounts_keep_their_minus_sign(double align, string currency, string second)
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["يلتزم", "الطرف", "الثاني", "بتقديم", "جميع", "المستندات", "المطلوبة", "إلى", "الإدارة", "المختصة"], 523, 100, advance: 8);
        string[] amounts = ["1245", second, "-25", "-10", "1250", "1360"];
        for (var i = 0; i < amounts.Length; i++)
        {
            Marker(pdf, amounts[i], 491 + align * (32 - 8 * amounts[i].Length), 132 + 16 * i);
            if (currency.Length > 0 && amounts[i][0] != '-')
                pdf.Run(currency, 460, 132 + 16 * i, 8);
            RightToLeft(pdf, ["خصم", "على", "المواد"], 420, 132 + 16 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-discounts.pdf"));

        var text = PlainText(path);
        Assert.Contains("-25", text);
        Assert.Contains("-10", text);
    }

    [Theory]
    [InlineData(".75", ".25")]
    [InlineData(".5", ".6")]
    [InlineData(".1", ".2", ".3")]
    [InlineData(".75", "1.5", ".50")]
    [InlineData("75", "-1", "-2")]
    [InlineData("-1", "-2")]
    [InlineData("-1", "-2", "-3")]
    [InlineData("72", "-1", "-2")]
    [InlineData("-1", "-2", "-1", "-2")]
    [InlineData("-1", "-2.50", "-2")]
    [InlineData("(1)", "(2)")]
    public void Amounts_drawn_from_their_sign_on_stay_as_they_are(params string[] amounts)
    {
        // "-1" for a discount and for item "1-" look the same, but the sign of an item is drawn after its number.
        var pdf = new GlyphPdfBuilder();
        for (var i = 0; i < amounts.Length; i++)
        {
            pdf.Run(amounts[i], 377 - 8 * amounts[i].Length, 100 + 14 * i, 8);
            RightToLeft(pdf, ["خصم", "على", "التوصيل"], 287, 100 + 14 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amounts-sign-first.pdf"));

        Assert.Equal(amounts, PlainText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Any(char.IsDigit)));
    }

    [Theory]
    [InlineData(false, ".75")]
    [InlineData(false, ".50", ".51")]
    [InlineData(false, ".5", ".6", ".7")]
    [InlineData(false, ".1", ".2")]
    [InlineData(false, "1.50", ".75", "2.25")]
    [InlineData(false, "-1", "-2")]
    [InlineData(false, "75", "-1", "-2")]
    [InlineData(false, "-١", "-٢")]
    [InlineData(false, "-1", "-2", "72")]
    [InlineData(false, ".01", ".02", ".03")]
    [InlineData(false, ".1", "1.50", ".2", "1.20", ".3", "3.30")]
    [InlineData(false, "-1", "15", "-2", "12", "-3")]
    [InlineData(true, "-1", "-2", "-3")]
    [InlineData(true, ".1", ".2", ".3")]
    public void Amounts_with_their_sign_in_a_cell_of_its_own_stay_as_they_are(bool space, params string[] amounts)
    {
        // The cell on the right, with the digits, is drawn first. Word ends each cell with a space.
        var pdf = new GlyphPdfBuilder();
        for (var i = 0; i < amounts.Length; i++)
        {
            var digits = amounts[i].TrimStart('.', '-');
            var (right, y) = (377 - 8 * digits.Length, 100 + 14 * i);
            pdf.Run(digits, right, y, 8);
            if (space)
                pdf.DrawnSpace(379, y);
            pdf.Run(amounts[i][..^digits.Length], right - 8 * (amounts[i].Length - digits.Length), y, 8);
            RightToLeft(pdf, ["خصم", "على", "التوصيل"], 287, y, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amounts-in-two-cells.pdf"));

        Assert.Equal(amounts, PlainText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Any(char.IsDigit)));
    }

    [Theory]
    [InlineData(3, "-1")]
    [InlineData(3, "-1", "-2")]
    [InlineData(2, ".3")]
    [InlineData(3, ".4")]
    [InlineData(3, ".4", ".5")]
    [InlineData(9, "-", ".11")] // no charge
    public void A_list_above_a_table_does_not_make_its_amounts_list_numbers(int items, params string[] amounts)
    {
        Assert.All([523, 490, 340, 0], heading => // flush with the numbers or with the text, centred, or only a gap
        {
            var text = ListAndAmounts(items, heading, amounts);
            Assert.All(amounts.Where(a => a != "-"), a => Assert.DoesNotContain($"{a[1..]}{a[0]}\tخصم", text));
        });
    }

    [Theory]
    [InlineData("-25")]
    [InlineData(".75")]
    public void A_short_line_with_a_dash_right_above_an_amount_is_no_item(string amount)
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Glyph("-", 515, 100, 8);
        RightToLeft(pdf, ["صورة", "شخصية"], 490, 100, advance: 8);
        Marker(pdf, amount, 490 - 8 * amount.Length, 116);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amount-under-item.pdf"));

        Assert.Equal($"صورة شخصية - {amount}", PlainText(path)); // the dash may belong to the amount
    }

    [Fact]
    public void A_numbered_heading_right_below_a_right_to_left_list_does_not_join_its_last_item()
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["صورة", "عن", "جواز", "السفر"], 485, 84 + 16 * i, advance: 8);
        }
        pdf.Glyph("2", 515, 148, 8);
        RightToLeft(pdf, ["أحكام", "ختامية"], 485, 148, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list-heading.pdf"));

        Assert.Contains("3.\tصورة عن جواز السفر", PlainText(path).Split("\r\n\r\n"));
    }

    [Theory]
    [InlineData("-25")]
    [InlineData(".75")]
    public void An_amount_right_under_a_full_line_of_a_right_to_left_item_stays_as_it_is(string amount)
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Glyph("-", 515, 100, 8);
        RightToLeft(pdf, [.. Enumerable.Repeat("شخصية", 9)], 490, 100, advance: 8);
        pdf.Run(amount, 490 - 8 * amount.Length, 116, 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amount-under-full-line.pdf"));

        Assert.Equal(amount, PlainText(path).Split("\r\n\r\n")[^1]);
    }

    [Theory]
    [InlineData("-25", "AED")]
    [InlineData(".75", "AED")]
    [InlineData("AED", "-25")]
    [InlineData("AED", "(25)")]
    [InlineData("AED", "2", "450.50")]
    [InlineData("25", "-", "50")]
    [InlineData("\u2212", "25")]
    [InlineData("25.00", "%")]
    [InlineData("04", "555", "1256")]
    [InlineData("(04)555-1234")]
    [InlineData("(25)USD")]
    [InlineData("(25)(USD)")]
    [InlineData("AED", "3", "٤٥٦")]
    [InlineData(",75", "AED")]
    [InlineData(".NET", "9")]
    public void An_amount_of_more_than_a_number_right_under_a_right_to_left_item_stays_as_it_is(params string[] parts)
    {
        int[] lengths = parts[0] == ".NET" ? [2] : [2, 9]; // under a full line it may also be the end of a sentence
        Assert.All(lengths, words =>
        {
            var pdf = new GlyphPdfBuilder();
            pdf.Glyph("-", 515, 100, 8);
            RightToLeft(pdf, [.. Enumerable.Repeat("شخصية", words)], 490, 100, advance: 8);
            var right = 490.0;
            foreach (var part in parts.Reverse())
            {
                pdf.Run(part, right - 8 * part.Length, 116, 8);
                right -= 8 * part.Length + 4;
            }
            var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-currency-under-item.pdf"));

            Assert.EndsWith(string.Join(' ', parts), PlainText(path));
        });
    }

    [Theory]
    [InlineData("AED", "2", "450.50")]
    [InlineData("04", "555", "7711")]
    [InlineData("(25)")]
    public void An_amount_after_a_Latin_label_in_a_right_to_left_item_stays_as_it_is(params string[] parts)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 0; i < 3; i++)
        {
            Marker(pdf, $".{i + 1}", 515, 100 + 16 * i);
            RightToLeft(pdf, ["رسوم"], 490, 100 + 16 * i, advance: 8);
            var left = 200.0;
            foreach (var part in (string[])["Installation", "charges:", .. parts])
            {
                pdf.Run(part, left, 100 + 16 * i, 8);
                left += 8 * part.Length + 4;
            }
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-latin-label.pdf"));

        Assert.Equal(3, PlainText(path).Split("Installation charges: " + string.Join(' ', parts)).Length - 1);
    }

    [Theory]
    [InlineData(")3(", "(25.00)", 2)]
    [InlineData(".3", ".75", 9)]
    [InlineData(".3", "-25 AED", 9)]
    [InlineData("-", ": -1", 2)]
    [InlineData(".3", "(25.00)", 2, "(نقدا)")]
    [InlineData(".3", "(25.00)", 2, "«نقدا»")]
    public void An_amount_right_under_a_right_to_left_item_stays_as_it_is_whatever_its_marker(string marker, string amount, int words, string word = "شخصية")
    {
        var pdf = new GlyphPdfBuilder();
        var y = 100;
        for (var i = 1; marker != "-" && i < 3; i++, y += 16)
        {
            Marker(pdf, marker.Replace('3', (char)('0' + i)), 523 - 8 * marker.Length, y);
            RightToLeft(pdf, ["صورة", "شخصية"], 490, y, advance: 8);
        }
        Marker(pdf, marker, 523 - 8 * marker.Length, y);
        RightToLeft(pdf, [.. Enumerable.Repeat(word, words)], 490, y, advance: 8);
        if (words > 2)
            RightToLeft(pdf, ["صورة", "شخصية"], 490, y += 16, advance: 8);
        var right = 490.0;
        foreach (var part in amount.Split(' ').Reverse())
        {
            pdf.Run(part, right - 8 * part.Length, y + 16, 8);
            right -= 8 * part.Length + 4;
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amount-any-marker.pdf"));

        Assert.EndsWith(amount, PlainText(path));
    }

    [Theory]
    [InlineData("درهم", "2", "450.50")]
    [InlineData("درهم", "-25.00")]
    [InlineData("درهم", ".75")]
    [InlineData("ريال", "1", "250", "000")]
    [InlineData("خصم", "AED", "25", "-", "50")]
    public void An_amount_with_an_Arabic_currency_between_a_right_to_left_item_and_an_English_line_stays_as_it_is(string word, params string[] parts)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["صورة", "شخصية"], 490, 84 + 16 * i, advance: 8);
        }
        RightToLeft(pdf, [word], 490, 148, advance: 8);
        var right = 490.0 - 8 * word.Length - 4;
        foreach (var part in parts.Reverse())
        {
            pdf.Run(part, right - 8 * part.Length, 148, 8);
            right -= 8 * part.Length + 4;
        }
        pdf.Run("Offer", 334, 164, 8);
        pdf.Run("valid", 378, 164, 8);
        pdf.Run("this", 422, 164, 8);
        pdf.Run("May.", 458, 164, 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amount-arabic-currency.pdf"));

        var text = PlainText(path);
        Assert.Contains("3.\tصورة شخصية", text);
        Assert.EndsWith($"{string.Join(' ', parts)} {word} Offer valid this May.", text);
    }

    [Fact]
    public void Amounts_that_touch_an_Arabic_word_between_a_right_to_left_item_and_an_English_line_stay_as_they_are()
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["صورة", "شخصية"], 490, 84 + 16 * i, advance: 8);
        }
        pdf.Run("10", 414, 148, 8);
        pdf.Run("-", 436, 148, 8);
        pdf.Run(Backwards("درهم") + "20", 450, 148, 8);
        pdf.Run("Offer", 370, 164, 8);
        pdf.Run("valid", 414, 164, 8);
        pdf.Run("May.", 458, 164, 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amount-touches-word.pdf"));

        Assert.EndsWith("10 - 20درهم Offer valid May.", PlainText(path));
    }

    [Theory]
    [InlineData("۲", "۴۵۰٫۵۰")]
    [InlineData("۱", "۲۵۰", "۰۰۰")]
    public void Groups_of_Persian_digits_right_under_a_short_right_to_left_item_keep_their_order(params string[] groups)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["هزینه", "ارسال"], 490, 84 + 16 * i, advance: 8);
        }
        var right = 490.0;
        foreach (var group in groups.Reverse())
        {
            pdf.Run(group, right - 8 * group.Length, 148, 8);
            right -= 8 * group.Length + 4;
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-persian-groups.pdf"));

        var text = PlainText(path);
        Assert.Contains("3.\tهزینه ارسال", text);
        Assert.EndsWith(string.Join(' ', groups), text);
    }

    [Theory]
    [InlineData("2 450.50")]
    [InlineData("-25")]
    [InlineData("AED 25 - 50")]
    public void An_amount_in_the_row_of_a_mostly_Latin_item_stays_as_it_is(string amount)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            var y = 84 + 16 * i;
            Marker(pdf, $".{i}", 507, y);
            RightToLeft(pdf, ["كاميرا"], 490, y, advance: 8);
            pdf.Run("Canon", 286, y, 8);
            pdf.Run("digital", 330, y, 8);
            pdf.Run("camera", 390, y, 8);
            var left = 72.0;
            foreach (var part in amount.Split(' '))
            {
                Marker(pdf, part, left, y);
                left += 8 * part.Length + 4;
            }
        }
        for (var i = 0; i < 6; i++)
            RightToLeft(pdf, [.. Enumerable.Repeat("شخصية", 9)], 523, 164 + 16 * i, advance: 8); // no gutter between the columns
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-row-amount.pdf"));

        Assert.Equal(3, PlainText(path).Split(amount).Length - 1);
    }

    [Fact]
    public void The_full_stop_of_a_line_below_a_right_to_left_list_and_a_Latin_line_stays_at_its_end()
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["رسوم", "التوصيل"], 490, 84 + 16 * i);
        }
        RightToLeft(pdf, ["standard", "9001:2015", "ISO"], 523, 148);
        var end = RightToLeft(pdf, ["تطبق", "رسوم", "إضافية", "حسب", "الاتفاق"], 523, 164);
        pdf.Glyph(".", end - 6, 164, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-stop-below-latin.pdf"));

        Assert.EndsWith("تطبق رسوم إضافية حسب الاتفاق.", PlainText(path));
    }

    [Theory]
    [InlineData("25 - 50 درهم")]
    [InlineData("Offer valid May.")]
    public void A_line_between_mostly_Latin_items_of_a_right_to_left_list_reads_as_it_would_without_the_list(string between)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            var y = 84 + 32 * i;
            Marker(pdf, $"۔{i}", 507, y);
            RightToLeft(pdf, ["كاميرا", "camera", "digital", "Canon"], 465, y);
            string[] words = between.Split(' '); // right-to-left words are drawn from the right
            RightToLeft(pdf, between[0] == 'O' ? words.Reverse() : words, 465, y + 16);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-between.pdf"));

        Assert.Equal(3, PlainText(path).Split(between).Length - 1);
    }

    [Theory]
    [InlineData("AED 25.00", "-", "AED 50.00")]
    [InlineData("AED 25.00", "–", "AED 50.00")]
    [InlineData("AED 25.00", "*", "per delivery")]
    [InlineData("AED 25.00", "·", "12 = AED 300.00")]
    [InlineData("AED", "-", "25.00 per delivery")]
    public void A_sign_after_a_price_at_the_end_of_a_mixed_line_is_no_bullet(string price, string sign, string next)
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["الخدمات", "الإضافية", "المتاحة"], 523, 80);
        RightToLeft(pdf, ["رسوم", "التوصيل"], 138, 116);
        RightToLeft(pdf, price.Split(' ').Reverse(), 144 + 6 * price.Length, 116);
        pdf.Run(sign, 161 + 6 * price.Length, 116, 6); // three spaces
        RightToLeft(pdf, next.Split(' ').Reverse(), 72 + 6 * next.Length, 132);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-price-sign.pdf"));

        Assert.EndsWith($"{price} {sign}\r\n{next}", PlainText(path));
    }

    [Fact]
    public void A_minus_apart_from_its_amount_in_an_item_with_a_dash_stays_in_front_of_it()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Glyph("-", 513, 116, 6);
        RightToLeft(pdf, ["خصم", "التوصيل"], 496, 116);
        pdf.Run("-", 404, 116, 6);
        pdf.Run("25", 415, 116, 6);
        pdf.Run("Delivery", 404, 132, 6);
        pdf.Run("discount", 457, 132, 6);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-dash-minus.pdf"));

        Assert.Contains("- 25 خصم التوصيل", PlainText(path));
    }

    [Theory]
    [InlineData(".75")]
    [InlineData("-25.00")]
    [InlineData("2 450.50")]
    [InlineData("AED 25 - 50")]
    public void A_price_across_the_row_of_a_right_to_left_item_with_its_translation_below_stays_as_it_is(string amount)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            Marker(pdf, $".{i}", 513, 84 + 16 * i);
            RightToLeft(pdf, ["رسوم", "التوصيل"], 496, 84 + 16 * i, advance: 5); // too close to the number for a row of its own
        }
        var left = 204.0;
        foreach (var part in amount.Split(' '))
        {
            pdf.Run(part, left, 132, 7);
            left += 7 * part.Length + 3;
        }
        pdf.Run("Delivery", 433, 148, 5);
        pdf.Run("fee", 481, 148, 5);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-price-translation.pdf"));

        Assert.Contains(amount, PlainText(path));
    }

    [Fact]
    public void Groups_of_Arabic_digits_that_end_a_right_to_left_item_keep_their_order()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Glyph("-", 540, 100, 8);
        RightToLeft(pdf, [.. Enumerable.Repeat("شخصية", 9)], 490, 100, advance: 8);
        RightToLeft(pdf, ["شخصية"], 490, 116, advance: 8);
        pdf.Run("١٢٣", 466, 132, 8);
        pdf.Run("٤٥٦", 438, 132, 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-arabic-digit-groups.pdf"));

        Assert.EndsWith("١٢٣ ٤٥٦", PlainText(path));
    }

    [Fact]
    public void A_price_almost_in_line_with_a_right_to_left_list_right_above_does_not_go_on_with_it()
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 4; i++)
        {
            Marker(pdf, $".{i}", i < 4 ? 507 : 506.6, 84 + 16 * i);
            RightToLeft(pdf, ["صورة", "عن", "جواز", "السفر"], i < 4 ? 485 : 487, 84 + 16 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list-and-price.pdf"));

        Assert.DoesNotContain("4.\t", PlainText(path));
    }

    [Theory]
    [InlineData('-')]
    [InlineData('.')]
    public void An_amount_that_nearly_lines_up_with_the_list_above_it_is_no_list_number(char sign)
    {
        // The sign stands in a cell of its own, 0.15 pt off; the digits only seem to line up, because they differ in width.
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 3; i++)
        {
            pdf.Run($"{i}", 515, 84 + 16 * i, 8);
            pdf.Run($"{sign}", i < 3 ? 507 : 506.85, 84 + 16 * i, 8);
            RightToLeft(pdf, ["صورة", "شخصية"], 490, 84 + 16 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amount-off-list.pdf"));

        Assert.DoesNotContain($"3{sign}\t", PlainText(path));
    }

    [Theory]
    [InlineData("1.0", "1.1")]
    [InlineData("10", "11")]
    [InlineData("10%", "11%")]
    [InlineData(".10", ".11")]
    [InlineData("10.A", "11.A")]
    public void Prices_below_a_right_to_left_list_are_not_its_missing_numbers(string first, string second)
    {
        // ".12" would be item 12 if the two prices stood for items 10 and 11.
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 9; i++)
        {
            Marker(pdf, $".{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["صورة", "شخصية"], 480, 84 + 16 * i, advance: 8);
        }
        foreach (var (price, y) in new[] { (first, 244), (second, 260), (".12", 276) })
        {
            if (price == ".12")
                Marker(pdf, price, 499, y); // its point stands in a cell of its own
            else
                pdf.Run(price, 523 - 8 * price.Length, y, 8);
            RightToLeft(pdf, ["سعر", "الدقيقة"], 480, y, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-prices-below-list.pdf"));

        Assert.DoesNotContain("12.\t", PlainText(path));
        Assert.Contains("9.\tصورة شخصية", PlainText(path));
    }

    private string ListAndAmounts(int items, double heading, string[] amounts)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 0; i < items; i++)
        {
            Marker(pdf, $"{amounts[^1][0]}{i + 1}", 507, 100 + 16 * i);
            RightToLeft(pdf, ["صورة", "شخصية"], 490, 100 + 16 * i, advance: 8);
        }
        if (heading > 0)
            RightToLeft(pdf, ["أسعار", "المكالمات"], heading, 100 + 16 * items, advance: 8);
        var top = 100 + 16 * items + (heading > 0 ? 16 : 32);
        for (var i = 0; i < amounts.Length; i++)
        {
            Marker(pdf, amounts[i], 507, top + 16 * i);
            RightToLeft(pdf, ["خصم", "على", "التوصيل"], 490, top + 16 * i, advance: 8);
        }
        return PlainText(pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list-and-amounts.pdf")));
    }

    [Theory]
    [InlineData(1, "250", "-25", "50", "-26", "249")]
    [InlineData(1, "250", "-25", "-26", "50", "249")]
    [InlineData(1, "250", "-24", "-25", "-26", "175")]
    [InlineData(1, "-12", "-13", "-25")] // with their total
    [InlineData(1, "50", "15", "-1", "-2", "5")] // from 1, as a list does
    [InlineData(1, "75", "-2", "-1", "-3")]
    [InlineData(1, "75", "-1", "-1", "-2")]
    [InlineData(1, "75", "-1", "-25", "-2", "-28")]
    [InlineData(0.5, "75", "-1", "-25", "-2", "-28")] // centred
    [InlineData(1, "5.25", "-1", "-2", "2.25")]
    [InlineData(1, "75", "-1", "-2", "72 AED")]
    [InlineData(1, "75", "-1", "-2", "72 درهم")]
    [InlineData(1, "-1", "-2", "-1", "-2")] // the same discounts twice
    [InlineData(1, "-1", "-2", "-", "72")] // no charge
    [InlineData(0.5, "-1", "-2", "-", "72")]
    [InlineData(0, "75", "-1", "-2", "AED 72")]
    [InlineData(1, ".75", "1.5", ".50", "2.75")]
    [InlineData(1, ".75", ".25", ".50")]
    [InlineData(1, ".1", ".2", ".03")]
    [InlineData(1, "-1", "-", "-2", "-3")]
    public void Discounts_one_apart_are_no_list_numbers(double align, params string[] amounts)
    {
        string[][] labels = [["قيمة", "السلع", "المشتراة"], ["خصم", "على", "المشتريات"], ["رسوم", "توصيل", "الطلب"], ["خصم", "على", "التوصيل"], ["إجمالي", "قيمة", "الفاتورة"]];
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["البيان"], 287, 100, advance: 8);
        RightToLeft(pdf, ["المبلغ"], 377, 100, advance: 8);
        for (var i = 0; i < amounts.Length; i++)
        {
            Marker(pdf, amounts[i], 353 + align * (24 - 8 * amounts[i].Length), 114 + 14 * i);
            RightToLeft(pdf, labels[i], 287, 114 + 14 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-discounts-one-apart.pdf"));

        var words = PlainText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(amounts.SelectMany(a => a.Split(' ')).Where(w => w.Any(char.IsDigit)), words.Where(w => w.Any(char.IsDigit)));
    }

    [Fact]
    public void A_right_to_left_list_keeps_its_two_digit_numbers_that_stick_out()
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 12; i++)
        {
            Marker(pdf, $"-{i}", 507, 84 + 16 * i);
            RightToLeft(pdf, ["صورة", "عن", "جواز", "السفر"], 485, 84 + 16 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list-two-digits.pdf"));

        Assert.Equal(Enumerable.Range(1, 12).Select(i => $"{i}-\tصورة عن جواز السفر"), PlainText(path).Split("\r\n\r\n"));
    }

    [Theory]
    [InlineData("-", "", "9-", "12-")]
    [InlineData(".", "", "9.", "12.")]
    [InlineData(")", "", "9)", "12)")]
    [InlineData(")", "(", "(9)", "(12)")]
    public void A_right_to_left_list_ends_before_a_number_that_touches_its_text(string left, string right, string ninth, string twelfth)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 1; i <= 12; i++)
        {
            var number = $"{left}{i}{right}";
            Marker(pdf, number, i == 10 ? 485 : 531 - 8 * number.Length, 84 + 16 * i);
            RightToLeft(pdf, ["صورة", "عن", "جواز", "السفر"], 485, 84 + 16 * i, advance: 8);
        }
        Marker(pdf, "-1", 507, 780); // the page number
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list-full-tab.pdf"));

        var text = PlainText(path);
        Assert.Contains($"{ninth}\tصورة", text);
        Assert.DoesNotContain($"{twelfth}\t", text); // as in prices, "10.A" and ".12"
        Assert.Contains($"{twelfth} صورة", text);
    }

    [Fact]
    public void A_wrapped_number_in_line_with_right_to_left_lists_leaves_their_numbers()
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["تطبق", "الشروط", "الواردة", "في", "المادة", "رقم"], 523, 84, advance: 8);
        Marker(pdf, ")15(", 491, 100);
        RightToLeft(pdf, ["من", "القانون"], 487, 100, advance: 8); // the space of a sentence
        string[] numbers = [")1(", ")2(", ")3(", "", ")1(", ")2(", ")3("]; // two lists, a heading between them
        for (var i = 0; i < numbers.Length; i++)
        {
            Marker(pdf, numbers[i], 499, 140 + 16 * i);
            RightToLeft(pdf, numbers[i].Length > 0 ? ["صورة", "عن", "جواز", "السفر"] : ["المرفقات"], numbers[i].Length > 0 ? 480 : 523, 140 + 16 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list-wrapped.pdf"));

        Assert.Equal(["(1)", "(2)", "(3)", "(1)", "(2)", "(3)"], PlainText(path).Split("\r\n\r\n").Where(t => t.Contains('\t')).Select(t => t.Split('\t')[0]));
    }

    [Fact]
    public void The_number_of_the_next_section_right_below_a_right_to_left_list_leaves_its_numbers()
    {
        var pdf = new GlyphPdfBuilder();
        string[] numbers = [".1", ".2", ".3", "2.2"];
        for (var i = 0; i < numbers.Length; i++)
        {
            Marker(pdf, numbers[i], 523 - 8 * numbers[i].Length, 100 + 14 * i);
            RightToLeft(pdf, ["صورة", "عن", "جواز", "السفر"], 480, 100 + 14 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-sections.pdf"));

        var text = PlainText(path);
        Assert.Contains("1.\tصورة", text);
        Assert.Contains("3.\tصورة", text);
    }

    [Theory]
    [InlineData("-1", "-2", "-3", "-", "-")]
    [InlineData("-", "-", "-1", "-2", "-3")]
    public void Dashes_in_line_with_a_right_to_left_list_leave_its_numbers(params string[] markers)
    {
        var pdf = new GlyphPdfBuilder();
        for (var i = 0; i < markers.Length; i++)
        {
            Marker(pdf, markers[i], 523 - 8 * markers[i].Length, 100 + 14 * i);
            RightToLeft(pdf, ["صورة", "عن", "جواز", "السفر"], 480, 100 + 14 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-dashes.pdf"));

        var text = PlainText(path);
        Assert.All(["1-\tصورة", "2-\tصورة", "3-\tصورة"], item => Assert.Contains(item, text));
    }

    [Fact]
    public void A_date_in_line_with_a_right_to_left_list_leaves_its_numbers()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run("2026", 507, 60, 8);
        RightToLeft(pdf, ["التاريخ"], 480, 60, advance: 8);
        string[][] items = [["صورة", "عن", "جواز", "السفر"], ["صورة", "شخصية"], ["عقد", "العمل"]];
        for (var i = 0; i < items.Length; i++)
        {
            Marker(pdf, $"-{i + 1}", 507, 116 + 16 * i);
            RightToLeft(pdf, items[i], 485, 116 + 16 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-list-date.pdf"));

        var text = PlainText(path);
        Assert.Contains("1-\tصورة عن جواز السفر", text);
        Assert.Contains("3-\tعقد العمل", text);
    }

    [Fact]
    public void A_list_right_under_a_full_line_keeps_its_first_item()
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["يجب", "تقديم", "المستندات", "التالية"], 523, 100, advance: 8);
        Marker(pdf, ".1", 507, 116);
        RightToLeft(pdf, ["صورة", "عن", "جواز", "السفر"], 490, 116, advance: 8);
        Marker(pdf, ".2", 507, 132);
        RightToLeft(pdf, ["صورة", "شخصية"], 490, 132, advance: 8);
        Marker(pdf, ".3", 507, 148);
        RightToLeft(pdf, ["إثبات", "العنوان"], 490, 148, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-intro.pdf"));

        Assert.Equal(["يجب تقديم المستندات التالية", "1.\tصورة عن جواز السفر", "2.\tصورة شخصية", "3.\tإثبات العنوان"], PlainText(path).Split("\r\n\r\n"));
    }

    [Theory]
    [InlineData(24, 16)] // the first line is indented
    [InlineData(0, 28)] // double line spacing
    public void A_wrapped_section_number_stays_in_an_indented_or_widely_spaced_paragraph(double indent, double pitch)
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, indent > 0 ? ["تطبق", "الشروط", "الواردة", "في"] : ["تطبق", "الشروط", "الواردة", "في", "رقم"], 523 - indent, 100, advance: 8);
        Marker(pdf, ".3", 507, 100 + pitch);
        RightToLeft(pdf, ["ويلتزم", "الموظف", "بتقديم"], 493, 100 + pitch, advance: 8); // two spaces after the full stop
        RightToLeft(pdf, ["الطلب", "مكتوبا", "إلى", "الإدارة"], 523, 100 + 2 * pitch, advance: 8);
        RightToLeft(pdf, ["قبل", "نهاية", "الشهر."], 523, 100 + 3 * pitch, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-indented.pdf"));

        Assert.Equal($"تطبق الشروط الواردة في {(indent > 0 ? "" : "رقم ")}3. ويلتزم الموظف بتقديم الطلب مكتوبا إلى الإدارة قبل نهاية الشهر.", PlainText(path));
    }

    [Fact]
    public void A_wrapped_section_number_stays_in_its_bullet()
    {
        var pdf = new GlyphPdfBuilder();
        pdf.Run("•", 515, 100, 8);
        RightToLeft(pdf, ["تطبق", "الشروط", "الواردة", "في", "المادة"], 498, 100, advance: 8);
        Marker(pdf, ".3", 482, 116);
        RightToLeft(pdf, ["ويلتزم", "الموظف", "بتقديم"], 468, 116, advance: 8); // two spaces after the full stop
        RightToLeft(pdf, ["الطلب", "مكتوبا."], 498, 132, advance: 8);
        pdf.Run("•", 515, 148, 8);
        RightToLeft(pdf, ["صورة", "شخصية"], 498, 148, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-bullet-section.pdf"));

        Assert.Equal(["•\tتطبق الشروط الواردة في المادة 3. ويلتزم الموظف بتقديم الطلب مكتوبا.", "•\tصورة شخصية"], PlainText(path).Split("\r\n\r\n"));
    }

    [Fact]
    public void Numbers_of_two_digits_leave_little_of_the_tab_and_still_start_their_items()
    {
        var pdf = new GlyphPdfBuilder();
        string[] items = ["تأكيد الحجز", "بيانات المسافر", "تفاصيل الرحلة", "المراجعة"];
        for (var i = 0; i < items.Length; i++)
        {
            var number = $"۔{i + 8}";
            Marker(pdf, number, 523 - 8 * number.Length, 100 + 16 * i);
            RightToLeft(pdf, items[i].Split(' '), 490, 100 + 16 * i, advance: 8);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-ten.pdf"));

        Assert.Equal(["8۔\tتأكيد الحجز", "9۔\tبيانات المسافر", "10۔\tتفاصيل الرحلة", "11۔\tالمراجعة"], PlainText(path).Split("\r\n\r\n"));
    }

    [Theory]
    [InlineData("توريد وتركيب الأبواب الخشبية")]
    [InlineData("توريد الأبواب")]
    public void An_item_of_a_right_to_left_list_keeps_its_tab_and_its_amount(string item)
    {
        var pdf = new GlyphPdfBuilder();
        Marker(pdf, "۔1", 505, 100);
        RightToLeft(pdf, item.Split(' '), 488, 100, advance: 8);
        pdf.Run("500", 72, 100, 8);
        RightToLeft(pdf, ["حسب", "المخططات."], 488, 116, advance: 8);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "rtl-amount.pdf"));

        Assert.Equal($"1۔\t{item}\t500 حسب المخططات.", PlainText(path));
    }

    [Fact]
    public async Task Word_output_reads_the_same_as_the_text()
    {
        // PDF → DOCX goes through the same reader.
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, ["البطولة", ")3(", "في", "الرياض"], 523, 100);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "docx.pdf"));

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "docx" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("البطولة (3) في الرياض", string.Concat(Body(job.Outputs.Single()).Descendants(W + "t").Select(t => t.Value)));
    }

    private static string Backwards(string text) => new([.. text.Reverse()]);

    /// <summary>A package of the given parts.</summary>
    private static string Package(string name, params (string Part, string Xml)[] parts)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("filee-scan-").FullName, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (part, xml) in parts)
        {
            using var writer = new StreamWriter(zip.CreateEntry(part).Open());
            writer.Write(xml);
        }
        return path;
    }

    private static string Nested(int levels, string inner) =>
        string.Concat(Enumerable.Repeat("<a>", levels)) + inner + string.Concat(Enumerable.Repeat("</a>", levels));

    [Fact]
    public void The_scan_of_masters_and_number_formats_keeps_the_xml_limits()
    {
        const string Box = "<sp><t>تقرير</t></sp>";
        var levels = BoundedXml.MaxElementDepth + 1;

        // Within the limits the text is found, so the ones below find nothing because of the limits.
        Assert.Equal("Arabic", ComplexScripts.FindInFile(Package("fine.pptx", ("ppt/slideMasters/slideMaster1.xml", Nested(10, Box))), "pptx"));
        Assert.Null(ComplexScripts.FindInFile(Package("deep.pptx", ("ppt/slideMasters/slideMaster1.xml", Nested(levels, Box))), "pptx"));
        Assert.Null(ComplexScripts.FindInFile(Package("deep.potx", ("ppt/slideLayouts/slideLayout1.xml", Nested(levels, Box))), "potx"));
        Assert.Null(ComplexScripts.FindInFile(Package("dtd.pptx", ("ppt/slideMasters/slideMaster1.xml", "<!DOCTYPE a [<!ENTITY e \"x\">]><a>" + Box + "</a>")), "pptx"));
        Assert.Null(ComplexScripts.FindInFile(Package("deep.xlsx", ("xl/styles.xml", Nested(levels, "<numFmt formatCode=\"0 &quot;ریال&quot;\"/>"))), "xlsx"));
    }

    [Fact]
    public void The_scan_stops_at_the_size_a_reader_would_refuse()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("filee-scan-").FullName, "bomb.docx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var stream = zip.CreateEntry("word/document.xml", CompressionLevel.Fastest).Open())
        {
            var spaces = new byte[1024 * 1024];
            Array.Fill(spaces, (byte)' ');
            for (var written = 0L; written <= BoundedXml.MaxPartBytes; written += spaces.Length)
                stream.Write(spaces);
            stream.Write(Encoding.UTF8.GetBytes("تقرير"));
        }

        Assert.Null(ComplexScripts.FindInFile(path, "docx"));
    }
}
