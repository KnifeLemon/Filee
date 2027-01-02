// Borderless tables in PDF → DOCX (#138): whitespace-aligned columns and horizontal-rule-only tables become real
// Word tables, while ordinary prose stays prose. PDFs are built here in code; no sample design files are shipped.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using UglyToad.PdfPig.Writer;
using static Filee.Engines.Tests.DocxAssert;

namespace Filee.Engines.Tests;

public class PdfBorderlessTableTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<string> ToDocxAsync(string pdf)
    {
        var job = await fx.ConvertAsync([pdf], new Preset { TargetFormat = "docx" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = job.Outputs.Single();
        ValidPackage(output);
        return output;
    }

    private static List<string> CellTexts(HTable table) =>
        table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks.OfType<HParagraph>()).Select(TextOf).ToList();

    [Fact]
    public async Task Whitespace_aligned_columns_become_a_word_table()
    {
        var pdf = new PdfBuilder().NewPage();
        var font = pdf.Font();
        pdf.Line("Quarterly supply report", 13, pdf.Font(bold: true), 50, 60);
        string[] xs = ["Item", "Qty", "Amount"];
        pdf.Line(xs[0], 10, font, 50, 100);
        pdf.Line(xs[1], 10, font, 260, 100);
        pdf.Line(xs[2], 10, font, 380, 100);
        var rows = new[]
        {
            ("Paper", "12", "120.00"),
            ("Ink", "7", "84.50"),
            ("Thread", "30", "45.00"),
            ("Total", "49", "249.50"),
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var y = 120 + i * 16;
            pdf.Line(rows[i].Item1, 10, font, 50, y);
            pdf.Line(rows[i].Item2, 10, font, 260, y);
            pdf.Line(rows[i].Item3, 10, font, 380, y);
        }
        var docx = await ToDocxAsync(pdf.Save(Path.Combine(fx.NewFolder(), "whitespace.pdf")));
        var table = Assert.Single(ReadBack(docx).Sections[0].Blocks.OfType<HTable>());
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(5, table.Rows.Count);
        Assert.Contains("Paper", CellTexts(table));
        Assert.Contains("249.50", CellTexts(table));
        Assert.Contains("Quarterly supply report", ReadBack(docx).Sections[0].Blocks.OfType<HParagraph>().Select(TextOf));
    }

    [Fact]
    public async Task Horizontal_rules_only_keep_header_lines_and_right_aligned_numbers()
    {
        var pdf = new PdfBuilder().NewPage();
        var font = pdf.Font();
        pdf.Rule(50, 90, 545, 90);
        pdf.Line("Item", 10, font, 50, 104);
        pdf.Line("Qty", 10, font, 270, 104);
        pdf.Line("Unit Price", 10, font, 390, 104);
        pdf.Line("Subtotal", 10, font, 535 - pdf.Width("Subtotal", 10, font), 104);
        pdf.Rule(50, 114, 545, 114);
        var rows = new[]
        {
            ("USB-C cable 1m", "3", "8.90", "26.70"),
            ("Wireless mouse", "1", "24.50", "24.50"),
            ("Mechanical keyboard", "2", "89.00", "178.00"),
            ("Monitor stand", "1", "42.00", "42.00"),
            ("HDMI adapter", "4", "12.30", "49.20"),
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var y = 132 + i * 20;
            pdf.Line(rows[i].Item1, 10, font, 50, y);
            Right(pdf, rows[i].Item2, 320, font, y);
            Right(pdf, rows[i].Item3, 430, font, y);
            Right(pdf, rows[i].Item4, 535, font, y);
        }
        pdf.Rule(50, 218, 545, 218);
        var docx = await ToDocxAsync(pdf.Save(Path.Combine(fx.NewFolder(), "horizontal.pdf")));
        var table = Assert.Single(ReadBack(docx).Sections[0].Blocks.OfType<HTable>());
        Assert.Equal(4, table.ColumnCount);
        Assert.Equal(6, table.Rows.Count);
        var texts = CellTexts(table);
        Assert.Contains("Item", texts);
        Assert.Contains("USB-C cable 1m", texts);
        Assert.Contains("178.00", texts);
        // The rows split by rules keep those horizontal lines in the Word table.
        Assert.Contains(table.Rows.SelectMany(r => r.Cells), c => c.Borders is { } b && (b.Top != HBorder.None || b.Bottom != HBorder.None));
        var numbers = table.Rows.Select(r => r.Cells.Last()).ToList();
        Assert.Contains(numbers, c => c.Blocks.OfType<HParagraph>().Any(p => p.Format.Align == HAlign.Right));
    }

    private static void Right(PdfBuilder pdf, string text, double right, PdfDocumentBuilder.AddedFont font, double y) =>
        pdf.Line(text, 10, font, right - pdf.Width(text, 10, font), y);

    [Fact]
    public async Task Whitespace_aligned_columns_with_chinese_text_become_a_word_table()
    {
        var fontFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "malgun.ttf");
        Assert.SkipUnless(File.Exists(fontFile), "no font with Han characters (Malgun Gothic) on this system");
        var pdf = new PdfBuilder().NewPage();
        var han = pdf.TrueType(await File.ReadAllBytesAsync(fontFile, TestContext.Current.CancellationToken));
        string[] xs = ["大同公司", "金一", "1234"];
        pdf.Line(xs[0], 10, han, 50, 100);
        pdf.Line(xs[1], 10, han, 190, 100);
        pdf.Line(xs[2], 10, han, 320, 100);
        var rows = new[]
        {
            ("東方大學", "李三", "5678"),
            ("南方大學", "王五", "9012"),
            ("北方大學", "趙六", "3456"),
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var y = 120 + i * 16;
            pdf.Line(rows[i].Item1, 10, han, 50, y);
            pdf.Line(rows[i].Item2, 10, han, 190, y);
            pdf.Line(rows[i].Item3, 10, han, 320, y);
        }
        var docx = await ToDocxAsync(pdf.Save(Path.Combine(fx.NewFolder(), "chinese.pdf")));
        var table = Assert.Single(ReadBack(docx).Sections[0].Blocks.OfType<HTable>());
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(4, table.Rows.Count);
        Assert.Contains("東方大學", CellTexts(table));
        Assert.Contains("5678", CellTexts(table));
    }

    [Fact]
    public async Task Financial_statement_with_group_rules_becomes_a_word_table()
    {
        var pdf = new PdfBuilder().NewPage();
        var regular = pdf.Font();
        var bold = pdf.Font(bold: true);
        pdf.Rule(50, 90, 545, 90);
        pdf.Line("Description", 10, bold, 50, 104);
        Right(pdf, "2025", 450, bold, 104);
        Right(pdf, "2026", 545, bold, 104);
        pdf.Rule(50, 114, 545, 114);
        pdf.Line("Revenue", 10, bold, 50, 132);
        pdf.Line("Product sales", 10, regular, 70, 148);
        Right(pdf, "1,240", 450, regular, 148);
        Right(pdf, "1,385", 545, regular, 148);
        pdf.Line("Service income", 10, regular, 70, 164);
        Right(pdf, "610", 450, regular, 164);
        Right(pdf, "702", 545, regular, 164);
        pdf.Rule(50, 174, 545, 174);
        pdf.Line("Total revenue", 10, bold, 50, 190);
        Right(pdf, "1,850", 450, bold, 190);
        Right(pdf, "2,087", 545, bold, 190);
        pdf.Rule(50, 202, 545, 202);
        pdf.Rule(50, 204, 545, 204); // double rule under the total
        var docx = await ToDocxAsync(pdf.Save(Path.Combine(fx.NewFolder(), "financial.pdf")));
        var table = Assert.Single(ReadBack(docx).Sections[0].Blocks.OfType<HTable>());
        Assert.Equal(3, table.ColumnCount);
        var texts = CellTexts(table);
        Assert.Contains("Description", texts);
        Assert.Contains("Product sales", texts);
        Assert.Contains("1,240", texts);
        Assert.Contains("1,385", texts);
    }

    [Fact]
    public async Task Leading_zero_codes_stay_literal_text_in_the_word_table()
    {
        var pdf = new PdfBuilder().NewPage();
        var font = pdf.Font();
        var rows = new[]
        {
            ("Batch", "Planned", "Shipped"),
            ("A1", "12", "10"),
            ("B2", "07", "07"),
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var y = 100 + i * 18;
            pdf.Line(rows[i].Item1, 10, font, 50, y);
            pdf.Line(rows[i].Item2, 10, font, 220, y);
            pdf.Line(rows[i].Item3, 10, font, 360, y);
        }
        var docx = await ToDocxAsync(pdf.Save(Path.Combine(fx.NewFolder(), "leading-zero.pdf")));
        var table = Assert.Single(ReadBack(docx).Sections[0].Blocks.OfType<HTable>());
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(3, table.Rows.Count);
        var texts = CellTexts(table);
        Assert.Contains("B2", texts);
        Assert.Equal(2, texts.Count(t => t == "07"));
    }

    [Fact]
    public async Task Borderless_table_continuing_on_the_next_page_becomes_one_table()
    {
        var pdf = new PdfBuilder().NewPage();
        var font = pdf.Font();
        void Header()
        {
            pdf.Line("Name", 10, font, 50, 100);
            pdf.Line("Dept", 10, font, 220, 100);
            pdf.Line("Code", 10, font, 360, 100);
        }
        void Row(int i)
        {
            var y = 120 + i * 18;
            pdf.Line("A" + i, 10, font, 50, y);
            pdf.Line("B" + i, 10, font, 220, y);
            pdf.Line("C" + i, 10, font, 360, y);
        }
        Header();
        for (var i = 0; i < 4; i++)
            Row(i);
        pdf.NewPage();
        Header(); // repeated header on the continuation page
        for (var i = 4; i < 8; i++)
            Row(i);
        var pdfPath = pdf.Save(Path.Combine(fx.NewFolder(), "multipage.pdf"));
        var raw = Filee.Engines.Pdf.PdfDocumentReader.Read(pdfPath, Path.Combine(fx.NewFolder(), "media"));
        var rawBlocks = string.Join(", ", raw.Sections[0].Blocks.Select(b => b is HTable t ? $"TBL(borderless={t.Borderless},rows={t.Rows.Count})" : b is HParagraph p ? $"P(break={p.PageBreakBefore},txt={TextOf(p)})" : b.GetType().Name));
        var docx = await ToDocxAsync(pdfPath);
        var tables = ReadBack(docx).Sections[0].Blocks.OfType<HTable>().ToList();
        Assert.True(tables.Count == 1, rawBlocks);
        var table = tables[0];
        Assert.Equal(3, table.ColumnCount);
        Assert.True(table.Rows.Count == 9, $"rows={table.Rows.Count} first={string.Join("/", table.Rows[0].Cells.SelectMany(c => c.Blocks.OfType<HParagraph>()).Select(TextOf))}");
        Assert.Contains("A7", CellTexts(table));
    }

    [Fact]
    public async Task Wrapped_cell_lines_stay_in_one_table_row()
    {
        var pdf = new PdfBuilder().NewPage();
        var font = pdf.Font();
        pdf.Line("Name", 10, font, 50, 100);
        pdf.Line("Dept", 10, font, 240, 100);
        pdf.Line("Code", 10, font, 380, 100);
        pdf.Line("Paper stock", 10, font, 50, 120);
        pdf.Line("Supply", 10, font, 240, 120);
        pdf.Line("A1", 10, font, 380, 120);
        pdf.Line("and toner", 10, font, 50, 134); // wrapped second line of the first cell
        pdf.Line("Warehouse", 10, font, 50, 154);
        pdf.Line("Storage", 10, font, 240, 154);
        pdf.Line("B2", 10, font, 380, 154);
        pdf.Line("Ink", 10, font, 50, 174);
        pdf.Line("Supply", 10, font, 240, 174);
        pdf.Line("C3", 10, font, 380, 174);
        var docx = await ToDocxAsync(pdf.Save(Path.Combine(fx.NewFolder(), "wrapped.pdf")));
        var table = Assert.Single(ReadBack(docx).Sections[0].Blocks.OfType<HTable>());
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(4, table.Rows.Count);
        var firstCell = table.Rows[1].Cells[0];
        var lines = firstCell.Blocks.OfType<HParagraph>().Select(TextOf).ToList();
        Assert.Contains(lines, t => t.Contains("Paper stock"));
        Assert.Contains(lines, t => t.Contains("and toner"));
    }

    [Fact]
    public async Task Dense_pdf_rows_let_word_size_their_height()
    {
        var pdf = new PdfBuilder().NewPage();
        var font = pdf.Font();
        for (var i = 0; i < 6; i++)
        {
            var y = 100 + i * 13;
            pdf.Line("A" + i, 10, font, 50, y);
            pdf.Line("B" + i, 10, font, 220, y);
            pdf.Line("C" + i, 10, font, 360, y);
        }
        var docx = await ToDocxAsync(pdf.Save(Path.Combine(fx.NewFolder(), "dense.pdf")));
        var table = Assert.Single(ReadBack(docx).Sections[0].Blocks.OfType<HTable>());
        Assert.All(table.Rows, r => Assert.Null(r.Height));
        ValidPackage(docx);
    }

    [Fact]
    public async Task Ordinary_paragraphs_do_not_become_a_table()
    {
        var pdf = new PdfBuilder().NewPage();
        pdf.Paragraph(
            "The quarterly report describes the work done by the team across all regions during the period. " +
            "Each section explains the changes made to the products, the schedule of the deliveries, and the " +
            "results of the checks carried out before the final release of the documents to the partners. " +
            "Further details are available in the appendix at the end of this document for careful review.",
            11, pdf.Font(), 50, 80, 495, 15);
        var docx = await ToDocxAsync(pdf.Save(Path.Combine(fx.NewFolder(), "prose.pdf")));
        Assert.Empty(ReadBack(docx).Sections[0].Blocks.OfType<HTable>());
    }
}
