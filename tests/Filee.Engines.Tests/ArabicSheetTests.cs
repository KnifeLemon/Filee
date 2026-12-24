// Arabic in spreadsheets → PDF (issue #345). Spreadsheets are printed by Filee's own print engine, which shapes text with
// HarfBuzz, so .xlsx and the older binary .xls convert without LibreOffice, Persian that shows only through a number
// format (issue #881) included.

using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Documents;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Rendering;
using Filee.Engines.Tests.RenderQuality;

namespace Filee.Engines.Tests;

public class ArabicSheetTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Statement = "كشف حساب";

    // Column A is twice the default width: the printed page ends with it, and text past its edge isn't drawn. At the
    // default 8.43 characters "كشف حساب" fits only just, and fonts that draw it a little wider lose a letter at that edge.
    private const double Width = 17;

    private string Xlsx(string name, string text)
    {
        var book = new XlsxBuilder();
        book.Sheet("Sheet1", XlsxBuilder.Row(1, book.Text("A1", text)),
            before: $"<cols><col min=\"1\" max=\"1\" width=\"{Width}\" customWidth=\"1\"/></cols>");
        return book.Save(Path.Combine(fx.NewFolder(), name));
    }

    private string Xls(string name, string text)
    {
        var book = new XlsBuilder();
        book.Sheet("Sheet1").Width(0, Width).Text(0, 0, text);
        return book.Save(Path.Combine(fx.NewFolder(), name));
    }

    /// <summary>Changes one part of a package the test builders wrote.</summary>
    private static void Rewrite(string path, string part, Func<string, string> change)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = zip.GetEntry(part)!;
        string xml;
        using (var reader = new StreamReader(entry.Open()))
            xml = reader.ReadToEnd();
        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(part).Open());
        writer.Write(change(xml));
    }

    /// <summary>A workbook with one number in the XlsxBuilder.Won style, that style's text replaced.</summary>
    private string NumberWithFormat(string name, string formatText)
    {
        var book = new XlsxBuilder();
        book.Sheet("Sheet1", XlsxBuilder.Row(1, XlsxBuilder.Number("A1", 1200, XlsxBuilder.Won)));
        var path = book.Save(Path.Combine(fx.NewFolder(), name));
        Rewrite(path, "xl/styles.xml", xml => xml.Replace("원", formatText, StringComparison.Ordinal));
        return path;
    }

    [Fact]
    public async Task A_persian_number_format_is_never_drawn_unshaped()
    {
        // The sheet print engine shapes it.
        var planned = fx.Catalog.CreatePlanner().Plan("xlsx", "pdf")!;
        Assert.Equal("sheet-print", Assert.Single(planned.Steps).Converter.Id);

        var job = await fx.ConvertAsync([NumberWithFormat("rial.xlsx", "ریال")], new Preset { TargetFormat = "pdf" });

        Assert.Equal(FileState.Done, Assert.Single(job.Files).State);
        Assert.Contains("ریال", PdfLines.Text(File.ReadAllBytes(job.Outputs.Single())));
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    public async Task An_arabic_sheet_is_never_drawn_unshaped(string format)
    {
        var path = format == "xlsx" ? Xlsx("statement.xlsx", Statement) : Xls("statement.xls", Statement);
        var planned = fx.Catalog.CreatePlanner().Plan(format, "pdf")!;
        Assert.Equal("sheet-print", Assert.Single(planned.Steps).Converter.Id);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "pdf" });

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Done, file.State);
        // Shaped (joined letters carry their text as ActualText) and in logical order: it reads back as written.
        Assert.Contains(Statement, PdfLines.Text(File.ReadAllBytes(job.Outputs.Single())));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Arabic_cut_off_by_a_narrow_column_shows_the_part_inside_it(bool rightToLeftSheet)
    {
        // Right-to-left text runs from its last letter on the left to its first on the right. Left-aligned in a narrow
        // column it overflows on the right with its first letters, so its last ones show; right-aligned (a
        // right-to-left sheet) it overflows on the left with its last letters, so its first ones show.
        const string text = "كشف حساب مصرفي";
        var book = new Workbook();
        var sheet = new Worksheet("Sheet1") { RightToLeft = rightToLeftSheet };
        sheet.Set(0, 0, new SheetCell(text, CellStyle.Default));
        sheet.ColumnWidths[0] = 4;
        book.Sheets.Add(sheet);

        using var printed = SheetPrinter.Print(book, new SheetPrintSource("narrow.xlsx", ""), DocumentLimits.Default, DateTime.Now, null,
            TestContext.Current.CancellationToken);
        var shown = string.Concat(printed.Pages.SelectMany(p => p.Items.OfType<GlyphItem>()).Select(g => g.Run.Text));

        Assert.NotEmpty(shown);
        Assert.True(shown.Length < text.Length, shown);
        if (rightToLeftSheet)
            Assert.StartsWith(shown, text);
        else
            Assert.EndsWith(shown, text);
    }
}
