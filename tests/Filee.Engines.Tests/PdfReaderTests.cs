// PDF → DOCX / HWPX / TXT / Markdown with the built-in PDF reader (PdfPig): paragraphs in reading order (two-column
// pages too), headings from font sizes, bold / italic / colour, links, pictures (JPEG kept as it is; next to a
// Markdown file in "<name>_files"), repeated headers, footers, page numbers and logos left out, scanned pages as page
// pictures, turned (/Rotate) and cropped pages read as they are shown, and a clear error for password-protected files.
// The test PDFs use the standard 14 fonts, so no installed font is needed (only the Korean test embeds one, if any).

using System.IO.Compression;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Pdf;
using ImageMagick;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics.Colors;
using UglyToad.PdfPig.PdfFonts;
using static Filee.Engines.Tests.DocxAssert;

namespace Filee.Engines.Tests;

public class PdfReaderTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string First =
        "Filee converts files on your own computer. This paragraph is long enough to wrap over several lines, so the reader " +
        "has to join the lines again into one paragraph without losing or doubling any of the words in it.";
    private const string Second =
        "The second page continues the report with more details. Headers and footers repeat on every page and are left out.";

    private async Task<ConversionJob> RunAsync(string input, string target) =>
        await fx.ConvertAsync([input], new Preset { TargetFormat = target });

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await RunAsync(input, target);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job.Outputs.Single();
    }

    /// <summary>Two A4 pages: title, headings, wrapped paragraphs, coloured and italic words, a link, two pictures, and a running header and footer.</summary>
    private static string Report(string folder)
    {
        var pdf = new PdfBuilder();
        for (var page = 1; page <= 2; page++)
        {
            pdf.NewPage();
            var regular = pdf.Font();
            var bold = pdf.Font(bold: true);
            pdf.Line("Filee Quarterly Report", 9, regular, 50, 30);
            pdf.Line($"Page {page}", 9, regular, 280, 815);
            if (page == 1)
            {
                pdf.Line("Annual Report 2026", 24, bold, 50, 90);
                pdf.Line("1. Introduction", 16, bold, 50, 135);
                var y = pdf.Paragraph(First, 11, regular, 50, 165, 495, 14);
                pdf.Line("Warning", 11, bold, 50, y + 12, (255, 0, 0));
                pdf.Line(" this line is italic", 11, pdf.Font(italic: true), 50 + pdf.Width("Warning", 11, bold), y + 12);
                pdf.Line("Visit https://example.com", 11, regular, 50, y + 40);
                pdf.Link("https://example.com/", 50, y + 30, 150, 14);
                pdf.Picture(PdfBuilder.Photo(folder, "photo.jpg", MagickFormat.Jpeg), 50, y + 60, 200, 120);
                pdf.Picture(PdfBuilder.Photo(folder, "chart.png", MagickFormat.Png, 100, 100), 300, y + 60, 100, 100);
            }
            else
            {
                pdf.Line("2. Details", 16, bold, 50, 90);
                pdf.Paragraph(Second, 11, regular, 50, 120, 495, 14);
            }
        }
        return pdf.Save(Path.Combine(folder, "report.pdf"));
    }

    [Fact]
    public async Task Pdf_to_docx_keeps_paragraphs_headings_formatting_links_and_pictures()
    {
        var docx = await ConvertAsync(Report(fx.NewFolder()), "docx");

        ValidPackage(docx);
        var model = ReadBack(docx);
        var paragraphs = Paragraphs(model.Sections.SelectMany(s => s.Blocks)).Where(p => TextOf(p).Length > 0).ToList();
        Assert.Equal(["Annual Report 2026", "1. Introduction", First, "Warning this line is italic", "Visit https://example.com", "2. Details", Second],
            paragraphs.Select(p => TextOf(p).Trim()));
        // Heading levels by size: 24 pt → 1, 16 pt → 2; body text is no heading.
        Assert.Equal([1, 2, 0, 0, 0, 2, 0], paragraphs.Select(p => p.HeadingLevel));

        var warning = paragraphs[3].Inlines.OfType<HText>().ToList();
        Assert.Equal((true, "#FF0000"), (warning[0].Format.Bold, warning[0].Format.Color));
        Assert.True(warning[^1].Format.Italic);
        Assert.Equal("Arial", warning[0].Format.Font); // Helvetica, as Word knows it
        Assert.Equal((1100, "#000000"), (paragraphs[2].Inlines.OfType<HText>().First().Format.Size, paragraphs[2].Inlines.OfType<HText>().First().Format.Color));
        Assert.Equal("https://example.com/", paragraphs[4].Inlines.OfType<HLink>().Single().Target);

        // The second page starts on a new page; the running header and footer are gone.
        Assert.True(paragraphs[5].PageBreakBefore);
        var allText = string.Concat(Paragraphs(model.Sections.SelectMany(s => s.Blocks)).Select(TextOf));
        Assert.DoesNotContain("Quarterly", allText);
        Assert.DoesNotContain("Page 1", allText);

        // A4 page; pictures at their size, the JPEG kept as it was.
        Assert.Equal((59500, 84200), (model.Sections[0].Page!.Width, model.Sections[0].Page!.Height));
        var pictures = Paragraphs(model.Sections.SelectMany(s => s.Blocks)).SelectMany(p => p.Inlines).OfType<HImage>().ToList();
        Assert.Equal([(20000, 12000), (10000, 10000)], pictures.Select(p => (p.Width!.Value, p.Height!.Value)));
        using (var zip = ZipFile.OpenRead(docx))
        {
            Assert.Single(zip.Entries, e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal) && e.FullName.EndsWith(".jpg", StringComparison.Ordinal));
            Assert.Single(zip.Entries, e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal) && e.FullName.EndsWith(".png", StringComparison.Ordinal));
        }
        if (await ConvertibleByLibreOfficeAsync(fx, docx) is { } pages)
            Assert.Equal(2, pages);
    }

    [Fact]
    public async Task Two_column_pages_are_read_column_by_column()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        pdf.Line("Two Column Layout", 20, pdf.Font(bold: true), 50, 70);
        static string Text(string label) => $"{label} paragraph of the column: it has enough words to wrap over a few lines inside its narrow column of text.";
        var left = pdf.Paragraph(Text("Left first"), 10, body, 50, 110, 230, 13);
        pdf.Paragraph(Text("Left second"), 10, body, 50, left + 10, 230, 13);
        var right = pdf.Paragraph(Text("Right first"), 10, body, 315, 110, 230, 13);
        right = pdf.Paragraph(Text("Right second"), 10, body, 315, right + 10, 230, 13);
        pdf.Paragraph("A closing paragraph spans both columns again at the end of the page, below everything else.", 10, body, 50, right + 40, 495, 13);
        var path = pdf.Save(Path.Combine(dir, "columns.pdf"));

        var txt = await ConvertAsync(path, "txt");

        var text = await File.ReadAllTextAsync(txt, TestContext.Current.CancellationToken);
        var order = new[] { "Two Column Layout", "Left first", "Left second", "Right first", "Right second", "A closing paragraph" }
            .Select(s => text.IndexOf(s, StringComparison.Ordinal)).ToList();
        Assert.All(order, index => Assert.True(index >= 0, text));
        Assert.Equal(order.OrderBy(i => i), order);
        // One paragraph per line, separated by empty lines.
        Assert.Contains(Text("Left first") + "\r\n\r\n" + Text("Left second"), text);
    }

    [Fact]
    public async Task A_tall_glyph_box_in_a_lower_line_does_not_put_it_before_the_line_above()
    {
        // #1829: the formula letters of the WPS PDF have font boxes reaching far above their glyphs; the top of the
        // line box put "(3)" before "(2)" above it.
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        pdf.Line("(1) First question", 12, body, 50, 100);
        pdf.Line("(2) Second question", 12, body, 50, 120);
        pdf.Line("(3) Third question with a tall glyph", 12, body, 50, 140);
        pdf.Line("(", 60, body, 50 + pdf.Width("(3) Third question with a tall glyph", 12, body) + 4, 140);
        var path = pdf.Save(Path.Combine(dir, "tall.pdf"));

        var text = await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken);

        var order = new[] { "(1) First", "(2) Second", "(3) Third" }.Select(s => text.IndexOf(s, StringComparison.Ordinal)).ToList();
        Assert.All(order, index => Assert.True(index >= 0, text));
        Assert.Equal(order.OrderBy(i => i), order);
    }

    /// <summary>
    /// Page 5 of the RFP in #38: a schedule laid out with tab stops, an address block of short lines, and a form whose
    /// labels are short and long.
    /// </summary>
    private static string Schedule(string folder)
    {
        var pdf = new PdfBuilder().NewPage(612, 792);
        var body = pdf.Font();
        pdf.Paragraph("E. PROPOSED SCHEDULE OF ACTIVITIES: the dates below may change. This paragraph is long enough to wrap, so the page has a full text width.",
            12, body, 54, 60, 500, 15);
        string[][] rows = [["1.", "RFP Published", "08/14/2026"], ["2.", "Proposal Submission", "10/16/2026"], ["3.", "Proposal Selection", "10/19/2026"]];
        for (var r = 0; r < rows.Length; r++)
        {
            pdf.Line(rows[r][0], 12, body, 76.5, 110 + r * 14.6);
            pdf.Line(rows[r][1], 12, body, 108, 110 + r * 14.6);
            pdf.Line(rows[r][2], 12, body, 432, 110 + r * 14.6);
        }
        pdf.Paragraph("F. INQUIRIES: Send all inquiries (transmittal by E-Mail preferred) to the address below, which is the only one.", 12, body, 54, 170, 500, 15);
        string[] address = ["WESTAR", "1880 Willamette Falls Drive, Ste. 200E", "West Linn, Oregon 97068", "Attn: Jeffrey P. Gabler"];
        for (var l = 0; l < address.Length; l++)
            pdf.Line(address[l], 12, body, 144, 215 + l * 14.6);
        string[][] form = [["Name:", "JEFFREY P. GABLER"], ["Organization:", "WESTAR COUNCIL"], ["Phone:", "503-657-4838"]];
        for (var r = 0; r < form.Length; r++)
        {
            pdf.Line(form[r][0], 11, body, 72, 300 + r * 14);
            pdf.Line(form[r][1], 11, body, 176, 300 + r * 14);
        }
        return pdf.Save(Path.Combine(folder, "schedule.pdf"));
    }

    /// <summary>Text with tabs as \t and line breaks as \n.</summary>
    private static string Shown(HParagraph paragraph) => string.Concat(paragraph.Inlines.SelectMany(i => i is HLink link ? link.Content : [i])
        .Select(i => i switch { HText t => t.Text, HTab => "\t", HLineBreak => "\n", _ => "" }));

    [Fact]
    public async Task Tabbed_rows_and_line_breaks_are_kept()
    {
        var path = Schedule(fx.NewFolder());

        var docx = await ConvertAsync(path, "docx");

        ValidPackage(docx);
        var paragraphs = Paragraphs(ReadBack(docx).Sections.SelectMany(s => s.Blocks)).Where(p => TextOf(p).Length > 0).ToList();
        Assert.Equal([
            "1.\tRFP Published\t08/14/2026", "2.\tProposal Submission\t10/16/2026", "3.\tProposal Selection\t10/19/2026",
            "1880 Willamette Falls Drive, Ste. 200E\nWest Linn, Oregon 97068",
            "Name:\tJEFFREY P. GABLER", "Organization:\tWESTAR COUNCIL", "Phone:\t503-657-4838",
        ], paragraphs.Select(Shown).Where(t => t.Contains('\t') || t.Contains('\n')));
        // The tab stops sit where the parts start in the PDF, from the text's left edge (54 pt): 108 - 54 and 432 - 54.
        var row = paragraphs.Single(p => Shown(p).StartsWith("1.\t", StringComparison.Ordinal));
        Assert.Equal([5400, 37800], row.Format.Tabs!.Select(t => t.Position));
        Assert.All(row.Format.Tabs!, t => Assert.Equal(HTabKind.Left, t.Kind));
        // The street and the town stay apart; the short lines around them are paragraphs of their own.
        Assert.Contains(paragraphs, p => Shown(p) == "WESTAR");
        Assert.Contains(paragraphs, p => Shown(p) == "Attn: Jeffrey P. Gabler");

        var text = await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken);
        Assert.Contains("1.\tRFP Published\t08/14/2026\r\n\r\n2.\tProposal Submission", text);
        Assert.Contains("Ste. 200E\r\nWest Linn", text);
    }

    [Fact]
    public async Task Table_of_contents_entries_are_paragraphs_with_a_right_tab_with_dot_leader()
    {
        var pdf = new PdfBuilder().NewPage();
        var regular = pdf.Font();
        var bold = pdf.Font(bold: true);
        pdf.Line("Contents", 18, bold, 54, 80);
        string[] titles = ["1.1 Purpose", "1.2 Scope", "2.1 Design"];
        for (var i = 0; i < titles.Length; i++)
            pdf.Line(titles[i] + new string('.', 40) + (i + 1), 12, regular, 54, 130 + i * 20);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "contents.pdf"));

        var docx = await ConvertAsync(path, "docx");

        ValidPackage(docx);
        var paragraphs = Paragraphs(ReadBack(docx).Sections.SelectMany(s => s.Blocks)).Where(p => TextOf(p).Length > 0).ToList();
        // One paragraph per entry: the dots are a tab leader, not text, and the entries are no headings.
        var entries = paragraphs.Where(p => Shown(p).Contains('\t')).ToList();
        Assert.Equal(["1.1 Purpose\t1", "1.2 Scope\t2", "2.1 Design\t3"], entries.Select(Shown));
        Assert.All(entries, p =>
        {
            Assert.Equal(0, p.HeadingLevel);
            var tab = Assert.Single(p.Format.Tabs!);
            Assert.Equal(HTabKind.Right, tab.Kind);
            Assert.Equal("DOT", tab.Leader);
        });
        Assert.Equal(1, paragraphs.Single(p => TextOf(p) == "Contents").HeadingLevel);
    }

    [Fact]
    public async Task A_larger_line_under_a_paragraph_starts_its_own_paragraph()
    {
        var pdf = new PdfBuilder().NewPage();
        var regular = pdf.Font();
        var bold = pdf.Font(bold: true);
        var y = pdf.Paragraph(First, 12, regular, 54, 100, 495, 14.4);
        // 14 pt right below 12 pt text: close enough for a line of the paragraph, but a different size.
        pdf.Line("2.1.3 Design", 14, bold, 54, y + 2);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "heading.pdf"));

        var docx = await ConvertAsync(path, "docx");

        var paragraphs = Paragraphs(ReadBack(docx).Sections.SelectMany(s => s.Blocks)).Where(p => TextOf(p).Length > 0).ToList();
        Assert.Equal([First, "2.1.3 Design"], paragraphs.Select(p => TextOf(p).Trim()));
    }

    [Fact]
    public async Task One_larger_word_in_a_line_does_not_split_the_paragraph()
    {
        // 10.5 pt text (五号) with one 12 pt word (小四) on its second line: an emphasised word or a name, common in Chinese Word documents.
        const double Body = 10.5, Large = 12, X = 54, Max = 495;
        var pdf = new PdfBuilder().NewPage();
        var regular = pdf.Font();
        var text = $"{First} {Second}";

        // Wrap by hand (PdfBuilder.Paragraph draws a whole paragraph in one size).
        var lines = new List<string>();
        var current = "";
        foreach (var word in text.Split(' '))
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (current.Length > 0 && pdf.Width(candidate, Body, regular) > Max)
            {
                lines.Add(current);
                current = word;
            }
            else
            {
                current = candidate;
            }
        }
        lines.Add(current);
        Assert.True(lines.Count >= 3, "the paragraph needs at least three lines");

        for (var i = 0; i < lines.Count; i++)
        {
            var y = 100 + i * 14.0;
            if (i != 1)
            {
                pdf.Line(lines[i], Body, regular, X, y);
                continue;
            }
            // The middle word of the second line is 12 pt; the rest of the line stays 10.5 pt.
            var words = lines[i].Split(' ');
            var at = words.Length / 2;
            var before = string.Join(' ', words[..at]);
            var large = " " + words[at];
            var after = " " + string.Join(' ', words[(at + 1)..]);
            var x = X;
            pdf.Line(before, Body, regular, x, y);
            x += pdf.Width(before, Body, regular);
            pdf.Line(large, Large, regular, x, y);
            x += pdf.Width(large, Large, regular);
            pdf.Line(after, Body, regular, x, y);
        }
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "larger-word.pdf"));

        var docx = await ConvertAsync(path, "docx");

        var paragraphs = Paragraphs(ReadBack(docx).Sections.SelectMany(s => s.Blocks)).Where(p => TextOf(p).Length > 0).ToList();
        Assert.Equal([text], paragraphs.Select(p => TextOf(p).Trim()));
    }

    [Fact]
    public async Task Fixed_line_spacing_wider_than_1_9_em_stays_one_paragraph()
    {
        var pdf = new PdfBuilder().NewPage();
        var text = $"{First} {Second} {First}";
        pdf.Paragraph(text, 12, pdf.Font(), 54, 100, 495, 23); // 23 pt for 12 pt text, as a fixed line spacing of 1.92 em
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "spaced.pdf"));

        var docx = await ConvertAsync(path, "docx");

        var paragraphs = Paragraphs(ReadBack(docx).Sections.SelectMany(s => s.Blocks)).Where(p => TextOf(p).Length > 0).ToList();
        Assert.Equal([text], paragraphs.Select(p => TextOf(p).Trim()));
    }

    [Fact]
    public async Task Scanned_pages_become_page_pictures()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Picture(PdfBuilder.Photo(dir, "scan.jpg", MagickFormat.Jpeg, 595, 842), 0, 0, 595, 842);
        pdf.NewPage().Line("Text after the scan", 12, pdf.Font(), 50, 80);
        var path = pdf.Save(Path.Combine(dir, "scan.pdf"));

        var docx = await ConvertAsync(path, "docx");

        ValidPackage(docx);
        var section = Assert.Single(ReadBack(docx).Sections);
        var scan = section.Blocks.OfType<HParagraph>().First().Inlines.OfType<HImage>().Single();
        Assert.Equal((59500, 84200), (scan.Width, scan.Height));
        Assert.Equal(new HAnchor("PAPER", "LEFT", 0, "PAPER", "TOP", 0, "BEHIND_TEXT", true), scan.Anchor);
        var text = section.Blocks.OfType<HParagraph>().Single(p => TextOf(p) == "Text after the scan");
        Assert.True(text.PageBreakBefore);

        // Nothing to extract as text from the scan, but the text page still is.
        Assert.Equal("Text after the scan\r\n", await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A landscape page (842 × 595) with a heading, a ruled 3 × 2 table, a picture and a paragraph, 80 pt from the left
    /// edge, written as <see cref="PdfBuilder.Turn"/> turns it.
    /// </summary>
    private static string LandscapePage(string folder, int rotate, bool drawTurned = true, double inset = 0)
    {
        var pdf = new PdfBuilder().NewPage(842, 595);
        var regular = pdf.Font();
        pdf.Line("Supplier comparison", 16, pdf.Font(bold: true), 80, 90);
        double[] xs = [80, 300, 520, 760];
        double[] ys = [120, 145, 170];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        string[][] cells = [["Supplier", "A", "B"], ["Price", "100", "200"]];
        for (var r = 0; r < 2; r++)
        {
            for (var c = 0; c < 3; c++)
                pdf.Line(cells[r][c], 10, regular, xs[c] + 4, ys[r] + 16);
        }
        pdf.Picture(PdfBuilder.Photo(folder, "product.png", MagickFormat.Png, 150, 100), 80, 200, 150, 100);
        pdf.Line("Prices include delivery.", 11, regular, 80, 340);
        var path = pdf.Save(Path.Combine(folder, $"landscape-{rotate}.pdf"));
        PdfBuilder.Turn(path, rotate, drawTurned, inset);
        return path;
    }

    /// <summary>
    /// Issue #740: printer drivers write a landscape page as a portrait page with turned content and /Rotate. Such a
    /// page was taken for a scan and came out as one picture without text.
    /// </summary>
    [Theory]
    [InlineData(90, 0)]
    [InlineData(270, 0)]
    [InlineData(90, 40)]
    [InlineData(0, 40)]
    public async Task Turned_and_cropped_pages_keep_their_text_tables_and_pictures(int rotate, double inset)
    {
        var path = LandscapePage(fx.NewFolder(), rotate, inset: inset);

        var docx = await ConvertAsync(path, "docx");

        ValidPackage(docx);
        var section = Assert.Single(ReadBack(docx).Sections);
        // The page as it is shown: landscape, less the cropped edges; the left margin is measured from the crop box.
        var size = (Width: (int)((842 - 2 * inset) * 100), Height: (int)((595 - 2 * inset) * 100));
        Assert.Equal(size, (section.Page!.Width, section.Page!.Height));
        Assert.Equal((int)((80 - inset) * 100), section.Page.Left);
        var blocks = section.Blocks.Where(b => b is HTable || (b is HParagraph p && (TextOf(p).Trim().Length > 0 || p.Inlines.OfType<HImage>().Any()))).ToList();
        Assert.Equal("Supplier comparison", TextOf(Assert.IsType<HParagraph>(blocks[0])).Trim());
        var table = Assert.IsType<HTable>(blocks[1]);
        Assert.Equal([["Supplier", "A", "B"], ["Price", "100", "200"]],
            table.Rows.Select(r => r.Cells.Select(c => string.Concat(Paragraphs(c.Blocks).Select(TextOf)).Trim()).ToArray()));
        var picture = Assert.Single(Assert.IsType<HParagraph>(blocks[2]).Inlines.OfType<HImage>());
        Assert.Equal((15000, 10000), (picture.Width, picture.Height));
        Assert.Equal("Prices include delivery.", TextOf(Assert.IsType<HParagraph>(blocks[3])).Trim());
        Assert.Equal(4, blocks.Count);

        var hwpx = await ConvertAsync(path, "hwpx");
        HwpxAssert.ValidPackage(hwpx, expectImages: 1);
        Assert.Contains("Supplier comparison", HwpxAssert.Xml(hwpx).Value);

        var text = await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken);
        Assert.Contains("Supplier comparison", text);
        Assert.Contains("Prices include delivery.", text);
    }

    [Fact]
    public async Task Page_turned_in_a_viewer_with_sideways_text_stays_a_page_picture()
    {
        var path = LandscapePage(fx.NewFolder(), 90, drawTurned: false);

        var docx = await ConvertAsync(path, "docx");

        var section = Assert.Single(ReadBack(docx).Sections);
        var scan = section.Blocks.OfType<HParagraph>().Single().Inlines.OfType<HImage>().Single();
        // The landscape page turned by 90° is shown upright, 595 wide and 842 high.
        Assert.Equal((59500, 84200), (scan.Width, scan.Height));
    }

    /// <summary>
    /// A designed résumé: white text on a dark band drawn as vectors. A text page never keeps its vector background,
    /// so the white text would come out invisible on the white paper: it is written in the automatic colour instead,
    /// as text that can be read and edited (plain text reads it as before).
    /// </summary>
    [Fact]
    public async Task Light_text_that_needs_its_background_is_written_in_the_automatic_colour()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Bar(0, 0, 595, 120, (52, 58, 75));
        pdf.Line("Jane Doe", 20, pdf.Font(bold: true), 50, 60, (255, 255, 255));
        pdf.Line("jane@example.com | 555-1234", 11, pdf.Font(), 50, 90, (255, 255, 255));
        pdf.Line("Experience", 14, pdf.Font(bold: true), 50, 160);
        var path = pdf.Save(Path.Combine(dir, "resume.pdf"));

        var docx = await ConvertAsync(path, "docx");

        ValidPackage(docx);
        var section = Assert.Single(ReadBack(docx).Sections);
        Assert.DoesNotContain(section.Blocks, b => b is HParagraph p && p.Inlines.OfType<HImage>().Any());
        var paragraphs = Paragraphs(section.Blocks).ToList();
        Assert.Equal(["Jane Doe", "jane@example.com | 555-1234", "Experience"], paragraphs.Select(p => TextOf(p).Trim()));
        // White words are no longer white (Word's automatic colour, read back as black); dark words keep theirs.
        Assert.All(paragraphs.Take(2).SelectMany(p => p.Inlines.OfType<HText>()), t => Assert.True(t.Format.Color is null or "#000000", t.Format.Color));
        Assert.Equal("#000000", paragraphs[2].Inlines.OfType<HText>().First().Format.Color);

        var text = await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken);
        Assert.Contains("Jane Doe", text);
    }

    /// <summary>
    /// A ruled table on a dark page background: its cells have no fill of their own and the background isn't kept, so
    /// their white words would be invisible on the white paper.
    /// </summary>
    [Fact]
    public async Task White_text_in_cells_without_a_fill_is_written_in_the_automatic_colour()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Bar(0, 0, 595, 842, (30, 34, 45));
        double[] xs = [50, 200, 350];
        double[] ys = [110, 130, 150];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        string[][] cells = [["Name", "Format"], ["Report", "PDF"]];
        for (var r = 0; r < 2; r++)
        {
            for (var c = 0; c < 2; c++)
                pdf.Line(cells[r][c], 10, pdf.Font(), xs[c] + 4, ys[r] + 14, (255, 255, 255));
        }
        pdf.Line("Everything was converted on this computer; nothing was uploaded anywhere.", 11, pdf.Font(), 50, 200, (255, 255, 255));
        var path = pdf.Save(Path.Combine(dir, "dark.pdf"));

        var docx = await ConvertAsync(path, "docx");

        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        Assert.Equal(cells, table.Rows.Select(r => r.Cells.Select(c => string.Concat(Paragraphs(c.Blocks).Select(TextOf)).Trim()).ToArray()));
        var texts = table.Rows.SelectMany(r => r.Cells).Where(c => c.Fill is null).SelectMany(c => Paragraphs(c.Blocks)).SelectMany(p => p.Inlines.OfType<HText>()).ToList();
        Assert.NotEmpty(texts);
        Assert.All(texts, t => Assert.True(t.Format.Color is null or "#000000", t.Format.Color));
    }

    /// <summary>
    /// A word whose letters differ in colour (a dark label glued to a white entry: CJK text without spaces is one
    /// word to the extractor) is split into runs of one colour each, so no colour paints over the other.
    /// </summary>
    [Fact]
    public void Letters_of_one_word_with_differing_colours_are_split_into_runs()
    {
        Letter Letter(char value, IColor? fill, int sequence) => new(value.ToString(),
            new PdfRectangle(sequence * 10, 100, sequence * 10 + 8, 108), new PdfRectangle(sequence * 10, 100, sequence * 10 + 8, 108),
            new PdfPoint(sequence * 10, 100), new PdfPoint(sequence * 10 + 8, 100), 8, 11, null! as FontDetails,
            TextRenderingMode.Fill, null, fill, 11, sequence);

        var run1 = PdfDocumentReader.ColourRuns([Letter('被', new GrayColor(0), 0), Letter('保', new GrayColor(0), 1)]);
        Assert.Single(run1);
        var runs = PdfDocumentReader.ColourRuns([Letter('人', new GrayColor(0), 0), Letter('：', new GrayColor(0), 1),
            Letter('定', new GrayColor(1), 2), Letter('位', new GrayColor(1), 3)]);
        Assert.Equal(2, runs.Count);
        Assert.Equal([0, 1], runs[0].Select(l => l.TextSequence));
        Assert.Equal([2, 3], runs[1].Select(l => l.TextSequence));
    }

    /// <summary>
    /// White text on the plain white paper, with no dark filled rectangle behind it (a placeholder under a stamp or
    /// a signature line, say), was drawn not to be seen: it stays white instead of turning into readable text the
    /// PDF never showed.
    /// </summary>
    [Fact]
    public async Task White_text_without_a_dark_cover_stays_white()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Line("To be stamped by the client", 11, pdf.Font(), 50, 100, (255, 255, 255));
        pdf.Line("Shown on the page", 11, pdf.Font(), 50, 130);
        var path = pdf.Save(Path.Combine(dir, "placeholder.pdf"));

        var docx = await ConvertAsync(path, "docx");

        ValidPackage(docx);
        var section = Assert.Single(ReadBack(docx).Sections);
        var texts = Paragraphs(section.Blocks).SelectMany(p => p.Inlines.OfType<HText>()).ToList();
        Assert.Contains(texts, t => t.Text.Trim() == "To be stamped by the client" && t.Format.Color == "#FFFFFF");
        Assert.Contains(texts, t => t.Text.Trim() == "Shown on the page");
    }

    /// <summary>White text on a picture or a coloured shape shows in the PDF, so it must show without them too.</summary>
    [Fact]
    public async Task White_text_on_a_picture_or_a_coloured_band_is_written_in_the_automatic_colour()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Picture(PdfBuilder.Photo(dir, "photo", MagickFormat.Jpeg), 40, 80, 300, 60);
        pdf.Bar(40, 200, 300, 40, (240, 140, 40));
        pdf.Line("On a photo", 11, pdf.Font(), 60, 110, (255, 255, 255));
        pdf.Line("On an orange band", 11, pdf.Font(), 60, 222, (255, 255, 255));
        pdf.Line("Plain text", 11, pdf.Font(), 60, 300);

        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "cover.pdf")), "docx");

        var texts = Paragraphs(Assert.Single(ReadBack(docx).Sections).Blocks).SelectMany(p => p.Inlines.OfType<HText>()).ToList();
        Assert.Contains(texts, t => t.Text.Contains("photo"));
        Assert.Contains(texts, t => t.Text.Contains("orange"));
        Assert.All(texts, t => Assert.NotEqual("#FFFFFF", t.Format.Color));
    }

    [Fact]
    public async Task A_word_in_two_colours_stays_one_word()
    {
        var pdf = new PdfBuilder().NewPage();
        pdf.Line("The logo says Fil", 11, pdf.Font(), 50, 100);
        pdf.Line("ee here", 11, pdf.Font(), 50 + pdf.Width("The logo says Fil", 11, pdf.Font()), 100, (200, 0, 0));
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "logo.pdf"));

        var texts = Paragraphs(Assert.Single(ReadBack(await ConvertAsync(path, "docx")).Sections).Blocks)
            .SelectMany(p => p.Inlines.OfType<HText>()).ToList();

        Assert.Equal("The logo says Filee here", string.Concat(texts.Select(t => t.Text)).Trim());
        Assert.Contains(texts, t => t.Text.StartsWith("ee") && t.Format.Color == "#C80000");
        Assert.Contains("says Filee here", await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Only_a_line_as_long_as_the_words_above_it_underlines_them()
    {
        var pdf = new PdfBuilder().NewPage();
        pdf.Line("Running head", 11, pdf.Font(), 50, 60);
        pdf.Rule(50, 63, 545, 63);
        pdf.Line("Signed here", 11, pdf.Font(), 50, 200);
        pdf.Rule(50, 203, 50 + pdf.Width("Signed here", 11, pdf.Font()), 203);
        pdf.Line("Plain text", 11, pdf.Font(), 50, 300);

        var docx = await ConvertAsync(pdf.Save(Path.Combine(fx.NewFolder(), "lines.pdf")), "docx");

        var texts = Paragraphs(Assert.Single(ReadBack(docx).Sections).Blocks).SelectMany(p => p.Inlines.OfType<HText>()).ToList();
        Assert.Contains(texts, t => t.Text.Contains("Signed") && t.Format.Underline == true);
        Assert.DoesNotContain(texts, t => !t.Text.Contains("Signed") && t.Format.Underline == true);
    }

    /// <summary>
    /// The white words of a shaded table header sit on a fill the table keeps, so they are left alone: the table
    /// stays a table (not a page picture) and its header keeps its fill.
    /// </summary>
    [Fact]
    public async Task White_header_text_of_a_ruled_table_keeps_its_colour_and_fill()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        double[] xs = [50, 200, 350, 545];
        double[] ys = [110, 130, 150, 170];
        pdf.Bar(xs[0], ys[0], xs[^1] - xs[0], ys[1] - ys[0], (31, 78, 121));
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        string[][] cells = [["Name", "Format", "Size"], ["Report", "PDF", "120 KB"], ["Photo", "JPEG", "2.4 MB"]];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
                pdf.Line(cells[r][c], 10, pdf.Font(bold: r == 0), xs[c] + 4, ys[r] + 14, r == 0 ? (255, 255, 255) : null);
        }
        pdf.Line("Everything was converted on this computer; nothing was uploaded anywhere.", 11, body, 50, 200);
        var path = pdf.Save(Path.Combine(dir, "table.pdf"));

        var docx = await ConvertAsync(path, "docx");

        ValidPackage(docx);
        var blocks = ReadBack(docx).Sections.SelectMany(s => s.Blocks).Where(b => b is HTable || (b is HParagraph p && TextOf(p).Trim().Length > 0)).ToList();
        Assert.Equal(2, blocks.Count);
        var table = Assert.IsType<HTable>(blocks[0]);
        Assert.StartsWith("Everything was converted", TextOf(Assert.IsType<HParagraph>(blocks[1])).Trim());
        Assert.Equal(cells, table.Rows.Select(r => r.Cells.Select(c => string.Concat(Paragraphs(c.Blocks).Select(TextOf)).Trim()).ToArray()));
        var header = Paragraphs(table.Rows[0].Cells[0].Blocks).Single().Inlines.OfType<HText>().First();
        Assert.Equal((true, "#FFFFFF"), (header.Format.Bold, header.Format.Color));
        Assert.All(table.Rows[0].Cells, c => Assert.Equal("#1F4E79", c.Fill));
        Assert.All(table.Rows.Skip(1).SelectMany(r => r.Cells), c => Assert.Null(c.Fill));
    }

    [Fact]
    public async Task Pdf_to_hwpx_goes_through_the_document_model()
    {
        Assert.Equal("hwpx-writer", Assert.Single(fx.Catalog.CreatePlanner().Plan("pdf", "hwpx")!.Steps).Converter.Id);
        Assert.Equal("pdf-text", Assert.Single(fx.Catalog.CreatePlanner().Plan("pdf", "txt")!.Steps).Converter.Id);

        var hwpx = await ConvertAsync(Report(fx.NewFolder()), "hwpx");

        HwpxAssert.ValidPackage(hwpx, expectImages: 2);
        Assert.Contains("Annual Report 2026", HwpxAssert.Xml(hwpx).Value);
        HwpxAssert.RenderWithRhwp(fx, hwpx, "pdf-report");
    }

    /// <summary>Picture links of a Markdown file, as written by MarkdownWriter: <c>![](&lt;report_files/img0001.jpg&gt;)</c>.</summary>
    private static List<string> PictureLinks(string markdown) =>
        [.. Regex.Matches(markdown, @"!\[\]\(<([^>]+)>\)").Select(m => m.Groups[1].Value)];

    [Fact]
    public async Task Pdf_to_markdown_saves_the_pictures_next_to_it()
    {
        Assert.Equal("pdf-text", Assert.Single(fx.Catalog.CreatePlanner().Plan("pdf", "md")!.Steps).Converter.Id);
        var dir = fx.NewFolder();
        var path = Report(dir);

        var md = await ConvertAsync(path, "md");

        Assert.Equal(Path.Combine(dir, "report.md"), md);
        var markdown = await File.ReadAllTextAsync(md, TestContext.Current.CancellationToken);
        Assert.StartsWith("# Annual Report 2026\n\n## 1. Introduction\n\n" + First + "\n\n", markdown, StringComparison.Ordinal);
        Assert.Contains("## 2. Details\n\n" + Second, markdown);
        Assert.Contains("**Warning**", markdown);
        Assert.Contains("(<https://example.com/>)", markdown);
        // No running header, footer or page number; no quote marks from the PDF's indents.
        Assert.DoesNotContain("Quarterly", markdown);
        Assert.DoesNotContain("Page", markdown);
        Assert.DoesNotContain("> ", markdown);

        // The pictures are files in "report_files", linked relatively; the JPEG is the PDF's own.
        var links = PictureLinks(markdown);
        Assert.Equal(["report_files/img0001.jpg", "report_files/img0002.png"], links);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(dir, "photo.jpg"), TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(Path.Combine(dir, "report_files", "img0001.jpg"), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Path.Combine(dir, "report_files", "img0002.png")));

        // Converted again: a new Markdown file gets a new folder instead of writing into the first one.
        var again = await ConvertAsync(path, "md");
        Assert.Equal(Path.Combine(dir, "report (2).md"), again);
        var second = PictureLinks(await File.ReadAllTextAsync(again, TestContext.Current.CancellationToken));
        Assert.Equal(["report_files%20%282%29/img0001.jpg", "report_files%20%282%29/img0002.png"], second);
        Assert.All(second, link => Assert.True(File.Exists(Path.Combine(dir, Uri.UnescapeDataString(link)))));
    }

    [Fact]
    public async Task Pdf_to_markdown_can_leave_out_the_pictures()
    {
        var dir = fx.NewFolder();
        var path = Report(dir);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "md", Document = { LeaveOutPictures = true } });

        Assert.Equal(JobState.Completed, job.State);
        var markdown = await File.ReadAllTextAsync(job.Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Contains("# Annual Report 2026", markdown);
        Assert.Contains(Second, markdown);
        Assert.DoesNotContain("![", markdown);
        Assert.Empty(Directory.GetDirectories(dir));
    }

    /// <summary>
    /// Eight pages of a book: a running head per chapter (three and five pages), roman page numbers, a logo in the
    /// corner of every page, a larger heading at the top of three pages and a photo on page 2.
    /// </summary>
    private static string Book(string folder)
    {
        var pdf = new PdfBuilder();
        var logo = PdfBuilder.Photo(folder, "logo.png", MagickFormat.Png, 60, 30);
        string[] roman = ["i", "ii", "iii", "iv", "v", "vi", "vii", "viii"];
        for (var page = 1; page <= 8; page++)
        {
            pdf.NewPage();
            var regular = pdf.Font();
            pdf.Line(page <= 3 ? "Chapter One: Beginnings" : "Chapter Two: Results", 9, regular, 50, 30);
            pdf.Picture(logo, 485, 15, 60, 30);
            pdf.Line(roman[page - 1], 9, regular, 295, 815);
            if (page <= 3)
                pdf.Line("Overview", 16, pdf.Font(bold: true), 50, 75);
            pdf.Paragraph($"Body text of page {page} goes on long enough to be a real paragraph of the book.", 11, regular, 50, 120, 495, 14);
            if (page == 2)
                pdf.Picture(PdfBuilder.Photo(folder, "photo.jpg", MagickFormat.Jpeg), 50, 200, 200, 120);
        }
        return pdf.Save(Path.Combine(folder, "book.pdf"));
    }

    [Fact]
    public async Task Running_heads_per_chapter_roman_page_numbers_and_logos_are_left_out()
    {
        var dir = fx.NewFolder();

        var markdown = await File.ReadAllTextAsync(await ConvertAsync(Book(dir), "md"), TestContext.Current.CancellationToken);

        Assert.DoesNotContain("Chapter", markdown);
        Assert.DoesNotMatch(new Regex("^(i|ii|iii|iv|v|vi|vii|viii)$", RegexOptions.Multiline), markdown);
        // The heading at the top of three pages is larger than the body text: content, not a running head.
        Assert.Equal(3, Regex.Matches(markdown, "^# Overview$", RegexOptions.Multiline).Count);
        for (var page = 1; page <= 8; page++)
            Assert.Contains($"Body text of page {page} ", markdown);
        // Only the photo: the logo repeats in the corner of every page.
        Assert.Equal(["book_files/img0001.jpg"], PictureLinks(markdown));

        // The same for plain text (no pictures there anyway).
        var text = await File.ReadAllTextAsync(await ConvertAsync(Path.Combine(dir, "book.pdf"), "txt"), TestContext.Current.CancellationToken);
        Assert.DoesNotContain("Chapter", text);
        Assert.StartsWith("Overview\r\n\r\nBody text of page 1 ", text.TrimStart('﻿'), StringComparison.Ordinal);
    }

    /// <summary>Hangul needs an embedded font; the test uses Malgun Gothic when the system has it.</summary>
    [Fact]
    public async Task Korean_lines_join_into_one_paragraph()
    {
        var font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "malgun.ttf");
        Assert.SkipUnless(File.Exists(font), "no Hangul font (Malgun Gothic) on this system");
        const string Korean = "한글 문단도 읽을 수 있어야 합니다. 줄이 바뀌어도 한 문단으로 이어지고 단어 사이의 빈칸도 그대로 남습니다.";
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var hangul = pdf.TrueType(await File.ReadAllBytesAsync(font, TestContext.Current.CancellationToken));
        pdf.Line("Korean", 16, pdf.Font(bold: true), 50, 80);
        pdf.Paragraph(Korean, 11, hangul, 50, 110, 200, 16);
        var path = pdf.Save(Path.Combine(dir, "korean.pdf"));

        var text = await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken);

        Assert.Equal("Korean\r\n\r\n" + Korean + "\r\n", text.TrimStart('﻿'));
    }

    [Fact]
    public async Task Password_protected_pdf_fails_with_a_clear_message()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Line("Secret", 12, pdf.Font(), 50, 80);
        var path = pdf.Save(Path.Combine(dir, "locked.pdf"));
        PdfBuilder.Protect(path, "1234");

        var job = await RunAsync(path, "docx");

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("password", job.Files.Single().ErrorDetail, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Chinese has no spaces: a whole line is one word, and a form's gaps are those between its columns. The rows of the
    /// form and the numbered notes still stay apart, and a wrapped line still joins (#1311).
    /// </summary>
    [Fact]
    public async Task Chinese_form_rows_and_numbered_notes_stay_apart()
    {
        var font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "malgun.ttf");
        Assert.SkipUnless(File.Exists(font), "no font with Han characters (Malgun Gothic) on this system");
        var pdf = new PdfBuilder().NewPage();
        var han = pdf.TrueType(await File.ReadAllBytesAsync(font, TestContext.Current.CancellationToken));
        foreach (var (y, values) in new[] { (100, new[] { "大同公司", "金一", "1234" }), (122, ["東方大學", "李三", "5678"]) })
        {
            foreach (var (x, text) in new[] { 50, 170, 300 }.Zip(["甲方", "姓名", "電話"]))
                pdf.Line(text, 10, han, x, y);
            foreach (var (x, text) in new[] { 95, 215, 345 }.Zip(values))
                pdf.Line(text, 10, han, x, y);
        }
        // Lines of 40 characters wrap; the last line of each note is short.
        var full = string.Concat(Enumerable.Repeat("一二三四五六七八九十", 4));
        pdf.Line("注意", 10, han, 50, 170);
        pdf.Line("1." + full, 10, han, 50, 184);
        pdf.Line("大小中", 10, han, 50, 198);
        pdf.Line("2." + full, 10, han, 50, 212);
        pdf.Line("東西南北", 10, han, 50, 226);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "form.pdf"));

        var text1 = await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken);

        Assert.Equal(
        [
            "甲方\t大同公司\t姓名\t金一\t電話\t1234", "甲方\t東方大學\t姓名\t李三\t電話\t5678",
            "注意", "1." + full + "大小中", "2." + full + "東西南北",
        ], text1.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// A word that runs across a table's column edge (the wrapped texts of two cells joined without a space) is cut
    /// at the edge, so each side can go to the cell it belongs to. With no rule in its gaps, it stays one word.
    /// </summary>
    [Fact]
    public void A_word_across_a_column_edge_is_cut_at_the_edge()
    {
        Letter Letter(char value, double x, int sequence) => new(value.ToString(),
            new PdfRectangle(x, 100, x + 9, 108), new PdfRectangle(x, 100, x + 9, 108),
            new PdfPoint(x, 100), new PdfPoint(x + 9, 100), 9, 11, null! as FontDetails,
            TextRenderingMode.Fill, null, null, 11, sequence);

        var letters = new List<Letter> { Letter('信', 406, 0), Letter('用', 415, 1), Letter('期', 424, 2), Letter('限', 433, 3),
            Letter('式', 450, 4), Letter('下', 459, 5), Letter('扩', 468, 6), Letter('展', 477, 7) };
        var rule = new PdfDocumentReader.Rule(false, 448.8, 90, 290, 0.37, "#000000", false);
        var parts = PdfDocumentReader.SplitAtRules(letters, [rule]);
        Assert.Equal(2, parts.Count);
        Assert.Equal("信用期限", string.Concat(parts[0].Select(l => l.Value)));
        Assert.Equal("式下扩展", string.Concat(parts[1].Select(l => l.Value)));
        Assert.Single(PdfDocumentReader.SplitAtRules(letters, []));

        // Letters at an even distance are one text that runs on over the rule (the emoji line of #1311), not two cells'.
        var even = Enumerable.Range(0, 8).Select(i => Letter('口', 406 + i * 12, i)).ToList();
        var between = new PdfDocumentReader.Rule(false, 452.5, 90, 290, 0.37, "#000000", false);
        Assert.Same(even, Assert.Single(PdfDocumentReader.SplitAtRules(even, [between])));
    }

    /// <summary>
    /// A lone row of form fields under the title of a form has no second row to match against, but its wide gaps and
    /// its Han labels still give it tab stops: the fields stay on one line (#1311).
    /// </summary>
    [Fact]
    public async Task A_lone_row_of_form_fields_keeps_its_tab_stops()
    {
        var font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "malgun.ttf");
        Assert.SkipUnless(File.Exists(font), "no font with Han characters (Malgun Gothic) on this system");
        var pdf = new PdfBuilder().NewPage();
        var han = pdf.TrueType(await File.ReadAllBytesAsync(font, TestContext.Current.CancellationToken));
        pdf.Line("申請書", 14, han, 250, 120);
        pdf.Line("大同公司：ABC123456", 10, han, 50, 160);
        pdf.Line("李三：2025-11-10", 10, han, 300, 160);
        pdf.Line("電話：0411-8888", 10, han, 480, 160);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "loneform.pdf"));

        var text1 = await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken);

        Assert.Equal(
        [
            "申請書",
            "大同公司：ABC123456\t李三：2025-11-10\t電話：0411-8888",
        ], text1.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task A_title_set_wide_gets_no_tabs()
    {
        var font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "malgun.ttf");
        Assert.SkipUnless(File.Exists(font), "no font with Han characters (Malgun Gothic) on this system");
        var pdf = new PdfBuilder().NewPage();
        var han = pdf.TrueType(await File.ReadAllBytesAsync(font, TestContext.Current.CancellationToken));
        for (var i = 0; i < 3; i++)
            pdf.Line("申請書"[i].ToString(), 14, han, 200 + i * 60, 120);
        var path = pdf.Save(Path.Combine(fx.NewFolder(), "title.pdf"));

        Assert.DoesNotContain("\t", await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken));
    }

    /// <summary>TCPDF names the plain font it embeds "…,Italic" when a style is asked for: the page shows upright text (#1311).</summary>
    [Theory]
    [InlineData(0, 0, false, false)]
    [InlineData(3, 0, true, true)]
    [InlineData(0, 0.2, false, true)] // slanted by the program
    public async Task The_embedded_font_decides_about_bold_and_italic(int macStyle, double slant, bool bold, bool italic)
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        Assert.SkipUnless(File.Exists(file), "no Arial on this system");
        var path = Path.Combine(fx.NewFolder(), "named.pdf");
        var builder = new PdfBuilder().NewPage();
        builder.Line("Upright text", 20, builder.TrueType(await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken)), 50, 100);
        builder.Save(path);
        using (var document = PdfSharp.Pdf.IO.PdfReader.Open(path, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify))
        {
            foreach (var item in document.Internals.GetAllObjects().OfType<PdfSharp.Pdf.PdfDictionary>().ToList())
            {
                if (item.Elements.ContainsKey("/BaseFont"))
                    item.Elements.SetName("/BaseFont", "/AAAAAC+Arial,BoldItalic");
                if (item.Elements.GetObject("/FontFile2") is PdfSharp.Pdf.PdfDictionary embedded)
                {
                    var font = embedded.Stream.UnfilteredValue;
                    var head = Enumerable.Range(0, font[5]).Select(t => 12 + t * 16).Single(r => font.AsSpan(r, 4).SequenceEqual("head"u8));
                    font[System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(font.AsSpan(head + 8)) + 45] = (byte)macStyle;
                    embedded.Stream.Value = font;
                    embedded.Elements.Remove("/Filter");
                    embedded.Elements.SetInteger("/Length", font.Length);
                }
            }
            if (slant > 0)
                document.Pages[0].Contents.PrependContent().CreateStream(System.Text.Encoding.ASCII.GetBytes(
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"1 0 {slant} 1 0 0 cm\n")));
            document.Save(path);
        }

        var docx = ReadBack(await ConvertAsync(path, "docx"));

        var run = Paragraphs(docx.Sections.SelectMany(s => s.Blocks)).SelectMany(p => p.Inlines).OfType<HText>().First(t => t.Text.Contains("Upright"));
        Assert.Equal((bold, italic), (run.Format.Bold == true, run.Format.Italic == true));
    }

    [Theory]
    [InlineData("ABCDEF+TimesNewRomanPS-BoldMT", "Times New Roman")]
    [InlineData("Arial-BoldMT", "Arial")]
    [InlineData("Helvetica-Oblique", "Arial")]
    [InlineData("QWERTY+MalgunGothic,Bold", "Malgun Gothic")]
    [InlineData("NanumGothic", "NanumGothic")]
    [InlineData("AAAAAC+MicrosoftYaHei,Italic", "Microsoft YaHei")]
    [InlineData("TGNRPS+ArialUnicodeMS", "Arial Unicode MS")]
    [InlineData("RESVUN+NirmalaUI-Bold", "Nirmala UI")]
    [InlineData("BAAAAA+ArialMT", "Arial")]
    [InlineData("TraditionalArabic,Bold", "Traditional Arabic")]
    [InlineData("NotoSansGujarati-Regular", "Noto Sans Gujarati")]
    [InlineData("NotoNaskhArabicUI-Bold", "Noto Naskh Arabic UI")]
    [InlineData("NotoSansCJKkr-Regular", "Noto Sans CJK KR")]
    [InlineData("DejaVuSans-Bold", "DejaVu Sans")]
    [InlineData("LiberationSerif-Italic", "Liberation Serif")]
    [InlineData("Mangal", "Mangal")]
    [InlineData("F1", null)]
    [InlineData("T3Font_2", null)]
    public void Font_names_become_families(string postScript, string? family) =>
        Assert.Equal(family, PdfDocumentReader.FontFamily(postScript));

    /// <summary>
    /// A watermark the page's words sit on (drawn first, the text over it) floats behind the text anchored to its
    /// place on the paper: as an inline picture it would push the words of the page apart.
    /// </summary>
    [Fact]
    public async Task A_picture_the_text_sits_on_floats_behind_the_text()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        pdf.Picture(PdfBuilder.Photo(folder, "watermark.png", MagickFormat.Png, 300, 120), 100, 100, 300, 120);
        for (var y = 110; y <= 206; y += 12)
            pdf.Line("Watermarked goods line of text across the picture", 10, body, 110, y);
        pdf.Line("Text below the picture.", 10, body, 50, 260);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(folder, "watermark.pdf")), "docx");

        ValidPackage(docx);
        var model = ReadBack(docx);
        var pictures = model.Sections.SelectMany(s => s.Blocks).OfType<HParagraph>()
            .SelectMany(p => p.Inlines).OfType<HImage>().ToList();
        var watermark = Assert.Single(pictures);
        var anchor = watermark.Anchor;
        Assert.NotNull(anchor);
        Assert.Equal("BEHIND_TEXT", anchor.Wrap);
        Assert.True(anchor.AllowOverlap);
        Assert.Equal("PAPER", anchor.HorizontalRelativeTo);
        Assert.Equal(10000, anchor.HorizontalOffset);
        Assert.Equal((842 - 742) * 100, anchor.VerticalOffset); // distance from the paper top
        Assert.Equal((30000, 12000), (watermark.Width, watermark.Height));
        // The watermark pushes no text: it hangs out of an empty paragraph at the top of the page, so it stays on
        // its page however the text flows.
        Assert.All(model.Sections.SelectMany(s => s.Blocks).OfType<HParagraph>()
            .Where(p => p.Inlines.OfType<HImage>().Any()), p => Assert.Equal(0, TextOf(p).Trim().Length));
        var first = Assert.IsType<HParagraph>(Assert.Single(model.Sections).Blocks[0]);
        Assert.NotNull(first.Inlines.OfType<HImage>().Single());
        Assert.Contains("Text below the picture.", model.Sections.SelectMany(s => s.Blocks).OfType<HParagraph>().Select(TextOf));
    }

    /// <summary>
    /// A stamp set over a ruled table crosses its cells without belonging to one: as a paragraph it would drop out of
    /// the table to the reading order's place, so it floats in front of the table at its place on the paper.
    /// </summary>
    [Fact]
    public async Task A_stamp_set_over_a_table_floats_in_front_of_it()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        pdf.Rule(25, 100, 280, 100);
        pdf.Rule(25, 150, 280, 150);
        pdf.Rule(25, 200, 280, 200);
        pdf.Rule(25, 100, 25, 200);
        pdf.Rule(240, 100, 240, 200);
        pdf.Line("A", 10, body, 30, 145);
        pdf.Line("B", 10, body, 245, 145);
        pdf.Line("C", 10, body, 30, 195);
        pdf.Line("D", 10, body, 245, 195);
        pdf.Picture(PdfBuilder.Photo(folder, "stamp.png", MagickFormat.Png, 120, 30), 200, 130, 120, 30);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(folder, "over-table.pdf")), "docx");

        ValidPackage(docx);
        var model = ReadBack(docx);
        var blocks = model.Sections.SelectMany(s => s.Blocks).ToList();
        // The stamp hangs from the page's first block, so it stays on its page however the text flows.
        Assert.NotNull(Assert.IsType<HParagraph>(blocks[0]).Inlines.OfType<HImage>().SingleOrDefault());
        var table = Assert.IsType<HTable>(blocks[1]);
        Assert.Single(model.Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        Assert.Equal([["A", "B"], ["C", "D"]], table.Rows
            .Select(r => r.Cells.Select(c => string.Concat(Paragraphs(c.Blocks).Select(TextOf)).Trim()).ToArray()).ToArray());
        var stamp = Assert.Single(model.Sections.SelectMany(s => s.Blocks).OfType<HParagraph>()
            .SelectMany(p => p.Inlines).OfType<HImage>());
        var anchor = stamp.Anchor;
        Assert.NotNull(anchor);
        Assert.Equal("IN_FRONT_OF_TEXT", anchor.Wrap);
        Assert.Equal(20000, anchor.HorizontalOffset);
        Assert.Equal(13000, anchor.VerticalOffset); // distance from the paper top
        Assert.Equal((12000, 3000), (stamp.Width, stamp.Height));
    }

    /// <summary>
    /// A page packed to the bottom keeps the PDF's height in Word: its text lines get their exact distance from the
    /// PDF, for the flow otherwise takes a little more room than the PDF and the page's last block slips onto the next
    /// page (#2624). A page with room at the bottom keeps "at least", so its Word file stays easy to edit.
    /// </summary>
    [Fact]
    public async Task A_page_packed_to_the_bottom_gets_exact_line_distances()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        // Paragraphs from the top of the page down to its bottom margin (18 points): full to the bottom.
        for (var y = 72; y <= 790; y += 24)
            pdf.Line("A line of a page packed to the bottom", 10, body, 50, y);
        var pdfPath = pdf.Save(Path.Combine(folder, "packed.pdf"));
        var docx = await ConvertAsync(pdfPath, "docx");

        var paragraphs = Paragraphs(ReadBack(docx).Sections.SelectMany(s => s.Blocks)).ToList();
        var multi = paragraphs.Where(p => p.Inlines.OfType<HText>().Any() && TextOf(p).Length > 0).ToList();
        Assert.All(multi, p => Assert.Equal(HLineSpacingKind.Fixed, p.Format.LineSpacing!.Value.Kind));
        var distances = multi.Select(p => p.Format.LineSpacing!.Value.Value).Distinct().ToList();
        Assert.Equal([2400], distances);
    }

    /// <summary>
    /// Lines whose distance from the PDF is too tight for the font (tall glyphs, a larger word in the line) keep "at
    /// least" even on a packed page, so nothing is cut off; a single line has no distance to pin, and rows and pictures
    /// are not lines of a paragraph at all.
    /// </summary>
    [Fact]
    public async Task Tall_letters_and_pictures_on_a_packed_page_are_not_cut()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        pdf.Picture(PdfBuilder.Photo(folder, "figure.png", MagickFormat.Png, 200, 60), 100, 100, 200, 60);
        // A paragraph with a line distance of 10 points at 10 pt: too tight for the font, it keeps "at least".
        for (var y = 200; y <= 224; y += 8)
            pdf.Line("Tight lines of text", 10, body, 50, y);
        for (var y = 300; y <= 790; y += 24)
            pdf.Line("A line of a page packed to the bottom", 10, body, 50, y);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(folder, "tight.pdf")), "docx");

        var model = ReadBack(docx);
        var paragraphs = Paragraphs(model.Sections.SelectMany(s => s.Blocks)).ToList();
        // The picture keeps its place and is not cut: it stays an inline picture of its own paragraph.
        Assert.Contains(paragraphs, p => p.Inlines.OfType<HImage>().Any());
        Assert.DoesNotContain(paragraphs, p => p.Inlines.OfType<HImage>().Any() && p.Format.LineSpacing is { Kind: HLineSpacingKind.Fixed });
        // The tight paragraph keeps "at least": an exact distance would cut its glyphs.
        var tight = Assert.Single(paragraphs, p => TextOf(p).Contains("Tight lines"));
        Assert.Equal(HLineSpacingKind.AtLeast, tight.Format.LineSpacing!.Value.Kind);
    }

    /// <summary>
    /// A page with room at the bottom keeps "at least" (#2624), next to a full page of the same document that doesn't.
    /// </summary>
    [Fact]
    public async Task A_page_with_room_at_the_bottom_keeps_at_least()
    {
        var folder = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        for (var y = 72; y <= 790; y += 24)
            pdf.Line("A line of a full page", 10, body, 50, y);
        pdf.NewPage();
        for (var y = 72; y <= 300; y += 24)
            pdf.Line("A short last page", 10, pdf.Font(), 50, y);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(folder, "room.pdf")), "docx");

        var paragraphs = Paragraphs(ReadBack(docx).Sections.SelectMany(s => s.Blocks)).Where(p => TextOf(p).Length > 0).ToList();
        Assert.All(paragraphs.Where(p => TextOf(p).Contains("full page")), p => Assert.Equal(HLineSpacingKind.Fixed, p.Format.LineSpacing!.Value.Kind));
        var last = paragraphs.Where(p => TextOf(p).Contains("last page")).ToList();
        Assert.NotEmpty(last);
        Assert.All(last, p => Assert.Equal(HLineSpacingKind.AtLeast, p.Format.LineSpacing!.Value.Kind));
    }

    /// <summary>
    /// Word cuts off what sticks out of an exact line: letters that need more room than plain Latin ones get an exact
    /// distance only where it is there.
    /// </summary>
    [Theory]
    [InlineData("Plain letters", 1.0)]
    [InlineData("naïve", 1.15)]
    [InlineData("ÉTÉ", 1.15)]
    [InlineData("한글과 汉字", 1.15)]
    [InlineData("“Quotes” – and €", 1.0)]
    [InlineData("ภาษาไทย", double.PositiveInfinity)]
    [InlineData("العربية", double.PositiveInfinity)]
    [InlineData("हिन्दी", double.PositiveInfinity)]
    public void Exact_lines_leave_room_for_tall_letters(string text, double room) =>
        Assert.Equal(room, PdfDocumentReader.RoomForLetters(text));
}
