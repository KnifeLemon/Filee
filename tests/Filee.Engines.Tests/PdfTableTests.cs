// Ruled tables in PDF → DOCX / HWPX: grids drawn with lines (or thin filled bars) become real tables with the PDF's
// column widths, merged cells, borders, shading and the pictures in their cells, in reading order between the
// paragraphs around them. Boxes,
// underlines and empty grids stay what they were. The PDFs are drawn here with the standard 14 fonts.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using ImageMagick;
using static Filee.Engines.Tests.DocxAssert;

namespace Filee.Engines.Tests;

public class PdfTableTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job.Outputs.Single();
    }

    /// <summary>Text in a cell: 4 pt from its left edge, on a baseline 14 pt below the row's top.</summary>
    private static void Cell(PdfBuilder pdf, string text, double left, double top, bool bold = false) =>
        pdf.Line(text, 10, pdf.Font(bold), left + 4, top + 14);

    /// <summary>
    /// A small ruled table whose text uses two CIDs for each emoji: D83D and DE12 are the halves of a surrogate pair,
    /// and the ToUnicode map names each half on its own. This is how the PDF in #1311 stores its emoji; PdfPig turns
    /// both halves into U+FFFD and measures the line at twice its visible width.
    /// </summary>
    private static string SurrogateTable(string folder)
    {
        const int height = 842;
        double[] xs = [50, 150, 250, 350, 450, 550];
        double[] ys = [100, 120, 140, 160, 180, 200, 220];
        var content = new StringBuilder("q\n0 0 0 RG\n0.5 w\n");
        void Rule(double x1, double y1, double x2, double y2) =>
            content.Append(CultureInfo.InvariantCulture, $"{x1} {height - y1} m {x2} {height - y2} l S\n");
        foreach (var y in ys)
            Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            Rule(x, ys[0], x, ys[^1]);
        void Text(string font, string text, double x, double y) =>
            content.Append(CultureInfo.InvariantCulture, $"BT /{font} 10 Tf 1 0 0 1 {x} {height - y} Tm ({text}) Tj ET\n");
        for (var c = 0; c < 5; c++)
            Text("F2", c == 0 ? "Name" : ((char)('A' + c - 1)).ToString(), xs[c] + 4, ys[0] + 14);
        var surrogate = string.Concat(Enumerable.Repeat("D83DDE12", 40));
        for (var r = 1; r < 6; r++)
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 1 0 0 1 54 {height - (ys[r] + 14)} Tm <{surrogate}> Tj ET\n");
        content.Append("Q\n");

        static byte[] Stream(string data)
        {
            var bytes = Encoding.ASCII.GetBytes(data);
            return [.. Encoding.ASCII.GetBytes($"<< /Length {bytes.Length} >>\nstream\n"), .. bytes, .. Encoding.ASCII.GetBytes("\nendstream")];
        }
        const string cmap = """
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def
            /CMapName /Adobe-Identity-UCS def
            /CMapType 2 def
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            2 beginbfchar
            <D83D> <D83D>
            <DE12> <DE12>
            endbfchar
            endcmap
            CMapName currentdict /CMap defineresource pop
            end
            end
            """;
        List<byte[]> objects =
        [
            Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
            Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 9 0 R >>"),
            Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type0 /BaseFont /Helvetica /Encoding /Identity-H /DescendantFonts [6 0 R] /ToUnicode 8 0 R >>"),
            Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
            Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Helvetica /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 7 0 R /DW 500 >>"),
            Encoding.ASCII.GetBytes("<< /Type /FontDescriptor /FontName /Helvetica /Flags 32 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 >>"),
            Stream(cmap),
            Stream(content.ToString()),
        ];
        var output = new MemoryStream();
        void Append(string value) => output.Write(Encoding.ASCII.GetBytes(value));
        Append("%PDF-1.4\n");
        var offsets = new int[objects.Count + 1];
        for (var i = 1; i <= objects.Count; i++)
        {
            offsets[i] = (int)output.Position;
            Append($"{i} 0 obj\n");
            output.Write(objects[i - 1]);
            Append("\nendobj\n");
        }
        var xref = output.Position;
        Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= objects.Count; i++)
            Append($"{offsets[i]:D10} 00000 n \n");
        Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        var path = Path.Combine(folder, "surrogate-table.pdf");
        File.WriteAllBytes(path, output.ToArray());
        return path;
    }

    /// <summary>
    /// A paragraph, a 3 × 3 table with every rule drawn as a stroked line (a bold header row), and a paragraph after
    /// it. Columns are 150, 150 and 195 pt wide, rows 20 pt high.
    /// </summary>
    private static string SimpleTable(string folder)
    {
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        pdf.Paragraph("The files converted this week are listed in the table below, with their format and size.", 11, body, 50, 80, 495, 14);
        double[] xs = [50, 200, 350, 545];
        double[] ys = [110, 130, 150, 170];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        string[][] cells = [["Name", "Format", "Size"], ["Report", "PDF", "120 KB"], ["Photo", "JPEG", "2.4 MB"]];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
                Cell(pdf, cells[r][c], xs[c], ys[r], bold: r == 0);
        }
        pdf.Paragraph("Everything was converted on this computer; nothing was uploaded anywhere.", 11, body, 50, 200, 495, 14);
        return pdf.Save(Path.Combine(folder, "table.pdf"));
    }

    private static List<HBlock> Blocks(HDocument document) =>
        [.. document.Sections.SelectMany(s => s.Blocks).Where(b => b is HTable || (b is HParagraph p && TextOf(p).Trim().Length > 0))];

    private static string CellText(HCell cell) => string.Join("\n", Paragraphs(cell.Blocks).Select(TextOf).Select(t => t.Trim()).Where(t => t.Length > 0));

    private static string[][] Texts(HTable table) => [.. table.Rows.Select(r => r.Cells.Select(CellText).ToArray())];

    [Fact]
    public async Task Ruled_table_becomes_a_word_table_between_its_paragraphs()
    {
        var docx = await ConvertAsync(SimpleTable(fx.NewFolder()), "docx");

        ValidPackage(docx);
        var blocks = Blocks(ReadBack(docx));
        Assert.Equal(3, blocks.Count);
        Assert.StartsWith("The files converted", TextOf(Assert.IsType<HParagraph>(blocks[0])).Trim());
        Assert.StartsWith("Everything was converted", TextOf(Assert.IsType<HParagraph>(blocks[2])).Trim());

        var table = Assert.IsType<HTable>(blocks[1]);
        Assert.Equal([["Name", "Format", "Size"], ["Report", "PDF", "120 KB"], ["Photo", "JPEG", "2.4 MB"]], Texts(table));
        // Column widths from the rules (points × 100), rows at least as high as in the PDF.
        Assert.Equal([15000, 15000, 19500], table.ColumnWidths!.Select(w => (int)Math.Round(w / 100.0) * 100));
        Assert.All(table.Rows, r => Assert.InRange(r.Height ?? 0, 1900, 2100));
        // Every cell has its four borders; the header keeps its bold font.
        Assert.All(table.Rows.SelectMany(r => r.Cells), c =>
        {
            var borders = c.Borders ?? table.Borders ?? HBorders.Grid;
            Assert.All(new[] { borders.Left, borders.Right, borders.Top, borders.Bottom }, b => Assert.Equal(HBorderStyle.Solid, b.Style));
        });
        var header = Paragraphs(table.Rows[0].Cells[0].Blocks).Single().Inlines.OfType<HText>().First();
        Assert.Equal((true, "Arial", 1000), (header.Format.Bold, header.Format.Font, header.Format.Size));

        if (await ConvertibleByLibreOfficeAsync(fx, docx) is { } pages)
            Assert.Equal(1, pages);
    }

    [Fact]
    public async Task Ruled_table_reaches_hwpx_and_text_keeps_the_cells()
    {
        var path = SimpleTable(fx.NewFolder());

        var hwpx = await ConvertAsync(path, "hwpx");
        HwpxAssert.ValidPackage(hwpx);
        var model = HwpxReader.Read(hwpx, Path.Combine(Path.GetDirectoryName(hwpx)!, "readback-media"));
        var table = Assert.Single(model.Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        Assert.Equal([["Name", "Format", "Size"], ["Report", "PDF", "120 KB"], ["Photo", "JPEG", "2.4 MB"]], Texts(table));
        HwpxAssert.RenderWithRhwp(fx, hwpx, "pdf-table");

        // PDF → TXT has no tables: the cells stay text in reading order.
        var text = await File.ReadAllTextAsync(await ConvertAsync(path, "txt"), TestContext.Current.CancellationToken);
        Assert.True(text.IndexOf("Name", StringComparison.Ordinal) < text.IndexOf("2.4 MB", StringComparison.Ordinal), text);
    }

    [Fact]
    public async Task Missing_inner_rules_become_merged_cells()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        double[] xs = [50, 180, 310, 440];
        double[] ys = [100, 120, 140, 160];
        // Outer frame, the header's bottom rule, and the inner rules with the gaps that merge cells:
        // "Region and city" spans the first two columns, "North" the last two rows.
        pdf.Rule(50, 100, 440, 100).Rule(50, 160, 440, 160).Rule(50, 100, 50, 160).Rule(440, 100, 440, 160);
        pdf.Rule(50, 120, 440, 120);
        pdf.Rule(180, 140, 440, 140);
        pdf.Rule(180, 120, 180, 160);
        pdf.Rule(310, 100, 310, 160);
        Cell(pdf, "Region and city", xs[0], ys[0], bold: true);
        Cell(pdf, "Total", xs[2], ys[0], bold: true);
        Cell(pdf, "North", xs[0], ys[1]);
        Cell(pdf, "Seoul", xs[1], ys[1]);
        Cell(pdf, "10", xs[2], ys[1]);
        Cell(pdf, "Busan", xs[1], ys[2]);
        Cell(pdf, "20", xs[2], ys[2]);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "merged.pdf")), "docx");

        ValidPackage(docx);
        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal([["Region and city", "Total"], ["North", "Seoul", "10"], ["Busan", "20"]], Texts(table));
        Assert.Equal([(2, 1), (1, 1)], table.Rows[0].Cells.Select(c => (c.ColSpan, c.RowSpan)));
        Assert.Equal([(1, 2), (1, 1), (1, 1)], table.Rows[1].Cells.Select(c => (c.ColSpan, c.RowSpan)));
        Assert.Equal([1, 2], table.Rows[2].Cells.Select(c => c.Column));
    }

    [Fact]
    public async Task Rules_drawn_as_bars_keep_their_weight_and_shading()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        pdf.Line("Results", 14, pdf.Font(bold: true), 60, 80);
        // A shaded header row, a 2 pt frame and 0.5 pt inner rules, all filled rectangles.
        pdf.Bar(60, 100, 400, 22, (217, 217, 217));
        pdf.Bar(60, 99, 400, 2).Bar(60, 165, 400, 2).Bar(59, 100, 2, 66).Bar(459, 100, 2, 66);
        pdf.Bar(60, 121.75, 400, 0.5).Bar(60, 143.75, 400, 0.5);
        pdf.Bar(199.75, 100, 0.5, 66).Bar(329.75, 100, 0.5, 66);
        string[][] cells = [["Test", "Before", "After"], ["Speed", "12 s", "4 s"], ["Memory", "800 MB", "300 MB"]];
        double[] xs = [60, 200, 330];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
                Cell(pdf, cells[r][c], xs[c], 100 + 22 * r, bold: r == 0);
        }
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "bars.pdf")), "docx");

        ValidPackage(docx);
        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        Assert.Equal(cells, Texts(table));
        var corner = table.Rows[0].Cells[0];
        var inner = table.Rows[1].Cells[1];
        Assert.True(corner.Borders!.Value.Top.WidthMm > 2 * inner.Borders!.Value.Top.WidthMm, $"{corner.Borders.Value.Top.WidthMm} vs {inner.Borders.Value.Top.WidthMm}");
        Assert.InRange(corner.Borders.Value.Left.WidthMm, 0.5, 1);
        Assert.Equal("#D9D9D9", corner.Fill);
        Assert.Null(inner.Fill);
    }

    [Fact]
    public async Task Long_text_running_past_its_cell_stays_in_that_cell()
    {
        // A spreadsheet's measurement sheet (#138): one label is longer than its column, so its last word runs on past
        // the cell's right rule, where the spreadsheet cut it off (the PDF only clips it).
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        double[] xs = [50, 200, 260, 400];
        double[] ys = [100, 120, 140, 160, 180];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        string[][] cells =
        [
            ["Point of measurement", "Tol.", "M"],
            ["Shoulder seam forward", "1/8", "1/2"],
            ["Front neck drop at the collar notch", "1/8", "3 1/2"],
            ["Collar point", "1/8", "3.5"],
        ];
        for (var r = 0; r < 4; r++)
        {
            for (var c = 0; c < 3; c++)
                Cell(pdf, cells[r][c], c == 1 ? xs[c] + 16 : xs[c], ys[r], bold: r == 0); // tolerances sit mid-column
        }
        var label = pdf.Width(cells[2][0], 10, pdf.Font());
        Assert.InRange(xs[0] + 4 + label, xs[1] + 2, xs[1] + 16); // its last word straddles the rule, short of the next text
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "overflow.pdf")), "docx");

        ValidPackage(docx);
        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        var texts = Texts(table);
        Assert.Equal(4, texts.Length);
        Assert.Equal("Front neck drop at the collar notch", texts[2][0]);
        Assert.Equal(["1/8", "3 1/2"], texts[2][1..]);
        Assert.Equal(cells[3], texts[3]);
    }

    [Fact]
    public async Task Surrogate_pair_emoji_text_does_not_discard_the_table()
    {
        var docx = await ConvertAsync(SurrogateTable(fx.NewFolder()), "docx");

        ValidPackage(docx);
        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        var texts = Texts(table);
        Assert.Equal(6, texts.Length);
        Assert.Equal(["Name", "A", "B", "C", "D"], texts[0]);
        for (var r = 1; r < 6; r++)
        {
            Assert.Equal(80, texts[r][0].Length);
            Assert.All(texts[r][0], c => Assert.Equal('\uFFFD', c));
        }
    }

    [Fact]
    public async Task A_rule_through_a_word_keeps_the_grid_as_text()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        double[] xs = [50, 200, 350];
        double[] ys = [100, 140, 180];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        pdf.Line("Heading", 10, pdf.Font(), 54, 114);
        pdf.Line("Other", 10, pdf.Font(), 204, 114);
        pdf.Line("Crossing", 10, pdf.Font(), 54, 144); // its box straddles the rule at 140
        pdf.Line("Value", 10, pdf.Font(), 204, 154);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "crossing.pdf")), "docx");

        ValidPackage(docx);
        Assert.Empty(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        var texts = Paragraphs(ReadBack(docx).Sections.SelectMany(s => s.Blocks)).Select(TextOf).ToList();
        Assert.Contains("Crossing", texts);
    }

    [Fact]
    public async Task Overflow_in_several_columns_stays_text()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        double[] xs = [50, 150, 250, 350, 450];
        double[] ys = [100, 120, 140, 160];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        var longWord = new string('W', 30);
        for (var c = 0; c < 4; c++)
            Cell(pdf, c == 0 ? "Name" : ((char)('A' + c - 1)).ToString(), xs[c], ys[0]);
        for (var r = 1; r < 3; r++)
        {
            Cell(pdf, longWord, xs[0], ys[r]);
            Cell(pdf, longWord, xs[1], ys[r]);
        }
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "several-columns.pdf")), "docx");

        ValidPackage(docx);
        Assert.Empty(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
    }

    [Fact]
    public async Task Several_long_lines_in_one_cell_do_not_discard_the_table()
    {
        // #1311: the PDF's text width can be wrong (emoji written as two glyphs), so a line runs over several rules.
        // Keeping those lines in the cell they start in is better than treating the whole page as paragraphs.
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        double[] xs = [50, 150, 250, 350, 450, 550];
        double[] ys = [100, 120, 140, 160, 180, 200, 220];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        var longWord = new string('W', 40);
        for (var c = 0; c < 5; c++)
            Cell(pdf, c == 0 ? "Name" : ((char)('A' + c - 1)).ToString(), xs[c], ys[0]);
        for (var r = 1; r < 6; r++)
            Cell(pdf, longWord, xs[0], ys[r]);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "long-lines.pdf")), "docx");

        ValidPackage(docx);
        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        var texts = Texts(table);
        Assert.Equal(6, texts.Length);
        Assert.Equal(["Name", "A", "B", "C", "D"], texts[0]);
        for (var r = 1; r < 6; r++)
            Assert.Equal(longWord, texts[r][0]);
    }

    [Theory]
    [InlineData(4.0)]
    [InlineData(-0.5)] // starts a hair left of its cell's rule: it still belongs to that cell, not to the one before
    public async Task Long_lines_in_a_middle_column_stay_there_after_a_stray_one_elsewhere(double indent)
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        double[] xs = [50, 150, 250, 350, 450, 550];
        double[] ys = [100, 120, 140, 160, 180, 200, 220];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        for (var c = 0; c < 5; c++)
            Cell(pdf, c == 0 ? "Name" : ((char)('A' + c - 1)).ToString(), xs[c], ys[0]);
        // The first line over a rule is a single one in the first column; the column that really runs over comes after it.
        var stray = new string('M', 14);
        Cell(pdf, stray, xs[0], ys[1]);
        var longWord = new string('W', 20);
        for (var r = 2; r < 6; r++)
            pdf.Line(longWord, 10, pdf.Font(), xs[2] + indent, ys[r] + 14);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "middle-column.pdf")), "docx");

        ValidPackage(docx);
        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        var texts = Texts(table);
        Assert.Equal(6, texts.Length);
        Assert.Equal(stray, texts[1][0]);
        for (var r = 2; r < 6; r++)
            Assert.Equal(["", "", longWord, "", ""], texts[r]);
    }

    /// <summary>
    /// A 3 × 2 table with pictures in its cells (#1082): under the label "Bottle" a picture as wide as its cell (148 of
    /// 150 pt, wider than the cell's inner width), two pictures side by side in the last cell, and a picture under
    /// the table that is no part of it.
    /// </summary>
    private static string PictureTable(string folder)
    {
        var pdf = new PdfBuilder().NewPage();
        pdf.Paragraph("The products and their photos are in the table below.", 11, pdf.Font(), 50, 80, 495, 14);
        double[] xs = [50, 200, 350, 545];
        double[] ys = [100, 120, 240];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        Cell(pdf, "Product", xs[0], ys[0], bold: true);
        Cell(pdf, "Front", xs[1], ys[0], bold: true);
        Cell(pdf, "Sides", xs[2], ys[0], bold: true);
        Cell(pdf, "Orange juice", xs[0], ys[1]);
        Cell(pdf, "Bottle", xs[1], ys[1]);
        pdf.Picture(PdfBuilder.Photo(folder, "bottle.png", MagickFormat.Png, 148, 80), 201, 145, 148, 80);
        pdf.Picture(PdfBuilder.Photo(folder, "left.png", MagickFormat.Png, 80, 50), 360, 150, 80, 50);
        pdf.Picture(PdfBuilder.Photo(folder, "right.png", MagickFormat.Png, 80, 50), 450, 150, 80, 50);
        pdf.Picture(PdfBuilder.Photo(folder, "shop.png", MagickFormat.Png, 100, 60), 50, 270, 100, 60);
        return pdf.Save(Path.Combine(folder, "pictures.pdf"));
    }

    private static List<HImage> Images(HCell cell) => [.. Paragraphs(cell.Blocks).SelectMany(p => p.Inlines).OfType<HImage>()];

    /// <summary>The pictures of a table read back from DOCX or HWPX: in their cells, in order with the text, fitted to the cell.</summary>
    private static void AssertPicturesInCells(HDocument model)
    {
        var blocks = model.Sections.SelectMany(s => s.Blocks)
            .Where(b => b is HTable || (b is HParagraph p && (TextOf(p).Trim().Length > 0 || p.Inlines.OfType<HImage>().Any()))).ToList();
        Assert.Equal(3, blocks.Count);
        Assert.StartsWith("The products", TextOf(Assert.IsType<HParagraph>(blocks[0])).Trim());
        var table = Assert.IsType<HTable>(blocks[1]);
        Assert.Equal([["Product", "Front", "Sides"], ["Orange juice", "Bottle", ""]], Texts(table));

        // The picture under the label, after it, shrunk to the cell's inner width (150 pt less 4 pt on each side).
        var bottleCell = table.Rows[1].Cells[1];
        var paragraphs = Paragraphs(bottleCell.Blocks).Where(p => TextOf(p).Trim().Length > 0 || p.Inlines.OfType<HImage>().Any()).ToList();
        Assert.Equal(2, paragraphs.Count);
        Assert.Equal("Bottle", TextOf(paragraphs[0]).Trim());
        var bottle = Assert.Single(paragraphs[1].Inlines.OfType<HImage>());
        Assert.InRange(bottle.Width!.Value, 14000, 14200);
        Assert.InRange(bottle.Height!.Value / (double)bottle.Width.Value, 80 / 148.0 - 0.01, 80 / 148.0 + 0.01);

        // Two pictures side by side stay on one line, at their size.
        var sides = Paragraphs(table.Rows[1].Cells[2].Blocks).Single(p => p.Inlines.OfType<HImage>().Any()).Inlines.OfType<HImage>().ToList();
        Assert.Equal(2, sides.Count);
        Assert.All(sides, s => Assert.InRange(s.Width!.Value, 7900, 8100));
        Assert.Empty(table.Rows.SelectMany(r => r.Cells).Where(c => c != bottleCell && c != table.Rows[1].Cells[2]).SelectMany(Images));

        // The picture under the table stays a paragraph of the page.
        var shop = Assert.Single(Assert.IsType<HParagraph>(blocks[2]).Inlines.OfType<HImage>());
        Assert.InRange(shop.Width!.Value, 9900, 10100);
    }

    [Fact]
    public async Task Pictures_in_a_table_stay_in_their_cells()
    {
        var path = PictureTable(fx.NewFolder());

        var docx = await ConvertAsync(path, "docx");
        ValidPackage(docx);
        AssertPicturesInCells(ReadBack(docx));

        var hwpx = await ConvertAsync(path, "hwpx");
        HwpxAssert.ValidPackage(hwpx, expectImages: 4);
        AssertPicturesInCells(HwpxReader.Read(hwpx, Path.Combine(Path.GetDirectoryName(hwpx)!, "readback-media")));
        HwpxAssert.RenderWithRhwp(fx, hwpx, "pdf-table-pictures");
    }

    /// <summary>A picture that hugs the right edge of its cell (a stamp, a QR code in the corner) stays right aligned.</summary>
    [Fact]
    public async Task A_picture_hugging_the_right_of_its_cell_stays_right_aligned()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        double[] xs = [50, 300, 545];
        double[] ys = [100, 240, 380];
        foreach (var y in ys)
            pdf.Rule(xs[0], y, xs[^1], y);
        foreach (var x in xs)
            pdf.Rule(x, ys[0], x, ys[^1]);
        Cell(pdf, "Left", xs[0], ys[0]);
        Cell(pdf, "Mark", xs[1], ys[0]);
        Cell(pdf, "A", xs[0], ys[1]);
        pdf.Picture(PdfBuilder.Photo(dir, "qr.png", MagickFormat.Png, 60, 60), 485, 250, 60, 60);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "right-picture.pdf")), "docx");

        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        var paragraph = Assert.Single(Paragraphs(table.Rows[1].Cells[^1].Blocks).Where(p => p.Inlines.OfType<HImage>().Any()));
        Assert.Equal(HAlign.Right, paragraph.Format.Align);
    }

    [Fact]
    public async Task Boxes_underlines_and_empty_grids_stay_text()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        // A note in a box with a rule under its title.
        pdf.Rule(50, 70, 545, 70).Rule(50, 140, 545, 140).Rule(50, 70, 50, 140).Rule(545, 70, 545, 140);
        pdf.Line("Note", 11, pdf.Font(bold: true), 60, 88);
        pdf.Rule(50, 95, 545, 95);
        pdf.Paragraph("A box drawn around a note is no table, even with a rule under its title line.", 11, body, 60, 112, 470, 14);
        // Underlined words and a separator.
        pdf.Line("Important words", 11, body, 50, 170);
        pdf.Rule(50, 172, 50 + pdf.Width("Important words", 11, body), 172);
        pdf.Rule(50, 190, 545, 190, 1);
        // An empty chart grid with its labels outside.
        foreach (var y in new double[] { 220, 260, 300 })
            pdf.Rule(100, y, 400, y);
        foreach (var x in new double[] { 100, 250, 400 })
            pdf.Rule(x, 220, x, 300);
        pdf.Line("Chart axis label", 9, body, 200, 315);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "boxes.pdf")), "docx");

        ValidPackage(docx);
        var blocks = ReadBack(docx).Sections.SelectMany(s => s.Blocks).ToList();
        Assert.Empty(blocks.OfType<HTable>());
        var texts = blocks.OfType<HParagraph>().Select(p => TextOf(p).Trim()).Where(t => t.Length > 0).ToList();
        Assert.Equal(["Note", "A box drawn around a note is no table, even with a rule under its title line.", "Important words", "Chart axis label"], texts);
    }

    /// <summary>
    /// A form's goods area: the column rules span only the boxed header band and hang in the air above an open body.
    /// The band stays a row of its own (with the row under the top rule as its title row), the open body becomes the
    /// cell (or cells) under it: a hanging rule that no body word runs through is extended to the closing rule, one
    /// that body text reads across stays where it is, and none of them draws a border in the body, where the PDF
    /// drew none.
    /// </summary>
    [Fact]
    public async Task A_header_band_of_hanging_rules_bounds_an_open_body()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        pdf.Rule(25, 100, 575, 100);
        pdf.Line("Goods", 10, body, 30, 108);
        pdf.Rule(25, 110, 575, 110);
        pdf.Rule(120, 110, 120, 130);
        pdf.Rule(290, 110, 290, 130);
        pdf.Rule(450, 110, 450, 130);
        pdf.Line("Marks", 10, body, 30, 122);
        pdf.Line("Units", 10, body, 125, 122);
        pdf.Line("Description", 10, body, 295, 122);
        pdf.Line("Weight", 10, body, 455, 122);
        pdf.Line("ABCDEF", 10, body, 105, 140); // runs across the hanging rule at 120
        pdf.Line("more free text", 10, body, 280, 155); // runs across the hanging rule at 290
        pdf.Line("1.500", 10, body, 460, 140); // leaves the rule at 450 clear, so it is extended
        pdf.Rule(25, 200, 575, 200);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "hanging.pdf")), "docx");

        ValidPackage(docx);
        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        var texts = Texts(table);
        Assert.Equal(2, texts.Length);
        Assert.Equal(["Marks", "Units", "Description", "Weight"], texts[0]);
        Assert.Equal(2, texts[1].Length);
        Assert.Contains("ABCDEF", texts[1][0]);
        Assert.Contains("more free text", texts[1][0]);
        Assert.Equal("1.500", texts[1][1]);
        // The extended rules draw no borders in the body, where the PDF drew none, and the header band keeps the
        // borders its rules drew.
        var borders = table.Rows[1].Cells[1].Borders;
        Assert.Equal(HBorderStyle.None, borders?.Left.Style);
        Assert.Equal(HBorderStyle.None, borders?.Right.Style);
        Assert.Equal(HBorderStyle.None, borders?.Top.Style);
        Assert.Equal(HBorderStyle.Solid, borders?.Bottom.Style);
        Assert.Equal(HBorderStyle.Solid, table.Rows[0].Cells[1].Borders?.Left.Style);
        // The row under the top rule keeps its own paragraph above the table.
        var paragraphs = ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HParagraph>().Select(p => TextOf(p).Trim()).Where(t => t.Length > 0).ToList();
        Assert.Contains("Goods", paragraphs);
    }

    /// <summary>
    /// A side table open along part of an edge: the rules of its right half stop above an open signature area, so
    /// units would join into an L. The join across the open edge is closed with an invisible rule and the table is
    /// detected: the ruled part keeps its cells, the open area becomes the cell under them.
    /// </summary>
    [Fact]
    public async Task An_L_shaped_open_side_is_closed_and_the_table_is_detected()
    {
        var dir = fx.NewFolder();
        var pdf = new PdfBuilder().NewPage();
        var body = pdf.Font();
        pdf.Rule(25, 100, 575, 100);
        pdf.Rule(180, 100, 180, 200);
        pdf.Rule(290, 100, 290, 270);
        pdf.Rule(355, 100, 355, 200);
        pdf.Rule(465, 100, 465, 200);
        pdf.Rule(25, 180, 575, 180);
        pdf.Rule(25, 200, 179, 200);
        pdf.Rule(290, 200, 575, 200);
        pdf.Rule(425, 200, 425, 220);
        pdf.Rule(290, 220, 575, 220);
        pdf.Rule(25, 270, 290, 270);
        pdf.Line("Freight", 10, body, 30, 112);
        pdf.Line("Rate", 10, body, 185, 112);
        pdf.Line("Unit", 10, body, 295, 112);
        pdf.Line("Prepaid", 10, body, 360, 112);
        pdf.Line("Collect", 10, body, 470, 112);
        pdf.Line("Declared", 10, body, 30, 192);
        pdf.Line("Note text", 10, body, 185, 192);
        pdf.Line("Total", 10, body, 295, 192);
        pdf.Line("fine print clause text running across", 10, body, 30, 210);
        pdf.Line("Number", 10, body, 295, 210);
        pdf.Line("Date", 10, body, 430, 210);
        pdf.Line("Signed", 10, body, 295, 240);
        var docx = await ConvertAsync(pdf.Save(Path.Combine(dir, "open-side.pdf")), "docx");

        ValidPackage(docx);
        var table = Assert.Single(ReadBack(docx).Sections.SelectMany(s => s.Blocks).OfType<HTable>());
        var texts = Texts(table);
        Assert.Equal(4, texts.Length);
        Assert.Equal(["Freight", "Rate", "Unit", "Prepaid", "Collect"], texts[0]);
        Assert.Equal(["Declared", "Note text", "Total", "", ""], texts[1]);
        Assert.Contains("fine print", texts[2][0]);
        Assert.Equal("Number", texts[2][1]);
        Assert.Equal("Date", texts[2][^1]);
        Assert.Equal("Signed", string.Join(' ', texts[3]).Trim());
    }
}
