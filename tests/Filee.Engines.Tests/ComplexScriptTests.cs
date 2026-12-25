// PDF → DOCX / TXT with text that needs shaping: Arabic, Hebrew, the Indic scripts, Thai, ... (issues #185 Gujarati and
// #202 Arabic). The reader takes ActualText, keeps marks with their letters in content-stream order, reads right-to-left
// words and lines from the right and marks such paragraphs right to left.
// The PDFs are written glyph by glyph (GlyphPdfBuilder) the way the shaping engines leave them.

using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Pdf;
using static Filee.Engines.Tests.DocxAssert;

namespace Filee.Engines.Tests;

public class ComplexScriptTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static string PlainText(string pdf) => PdfDocumentReader.PlainText(PdfDocumentReader.ReadText(pdf)).Trim();

    // ───────────────────────── Reading PDFs ─────────────────────────

    /// <summary>
    /// Text laid out as rhwp drew it for older versions of Filee: one glyph per character, a placeholder glyph (a dotted
    /// circle, here mapped to <paramref name="placeholder"/>) before every mark, bases overlapping the marks.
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
    [InlineData("מרכז הספורט בירושלים הפתוח")] // Hebrew: the final forms tell
    [InlineData("فريق RoboPace يضم 8 مهندسين في المدرسة")]
    public void Text_drawn_left_to_right_in_reading_order_is_not_turned_around(string text)
    {
        // rhwp (no right-to-left layout) draws characters left to right as they come: reading them from the right would
        // give ةلوطبلا for البطولة.
        var pdf = new GlyphPdfBuilder();
        var x = 72.0;
        foreach (var word in text.Split(' '))
        {
            pdf.Run(word, x, 100, 6);
            x += (word.Length + 1) * 6;
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "forward.pdf"));

        Assert.Equal(text, PlainText(path));
    }

    [Theory]
    [InlineData("البطولة المفتوحة في الرياض")]
    [InlineData("قيمة الفاتورة كاملة")]
    [InlineData("گزارش فروش در این شرکت به ریال")]
    [InlineData("מרכז הספורט בירושלים הפתוח")]
    public void Text_drawn_visually_is_not_taken_for_text_drawn_forward(string text)
    {
        var pdf = new GlyphPdfBuilder();
        RightToLeft(pdf, text.Split(' '), 523, 100);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "visual.pdf"));

        Assert.Equal(text, PlainText(path));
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

}
