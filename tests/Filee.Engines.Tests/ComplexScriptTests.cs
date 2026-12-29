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
