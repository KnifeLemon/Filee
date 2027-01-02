// VBA class modules (.cls, #2704) and standard modules (.bas): read as source text in any Windows encoding, saved as
// .bas and .cls, and converted to the document, e-book and data targets of the text pipeline without running code.

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Pdf;

namespace Filee.Engines.Tests;

public class VbaModuleTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    static VbaModuleTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private const string Source = "VERSION 1.0 CLASS\r\nBEGIN\r\n  MultiUse = -1  'True\r\nEND\r\n"
        + "Attribute VB_Name = \"LedgerEntry\"\r\nAttribute VB_Exposed = False\r\nOption Explicit\r\n\r\n"
        + "Private m_amount As Currency\r\n\r\nPublic Property Get Amount() As Currency\r\n"
        + "    Amount = m_amount\r\nEnd Property\r\n";

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    public async Task A_vba_class_module_becomes_utf8_text_with_its_source_and_line_endings(string encoding)
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "LedgerEntry.cls");
        byte[] bytes = encoding switch
        {
            "utf8" => [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Source)],
            "utf16le" => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Source)],
            _ => [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(Source)],
        };
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

        var output = await ConvertAsync(path, "txt");

        Assert.Equal("LedgerEntry.txt", Path.GetFileName(output));
        var written = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal([0xEF, 0xBB, 0xBF], written[..3]);
        Assert.Equal(Source, Encoding.UTF8.GetString(written, 3, written.Length - 3));
    }

    [Fact]
    public async Task An_ansi_vba_class_module_becomes_text_with_its_crlf_line_endings()
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "Compte.cls");
        const string source = "VERSION 1.0 CLASS\r\nAttribute VB_Name = \"Compte\"\r\nOption Explicit\r\n";
        await File.WriteAllBytesAsync(path, Encoding.ASCII.GetBytes(source), TestContext.Current.CancellationToken);

        var output = await ConvertAsync(path, "txt");

        Assert.Equal(source, (await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken)).TrimStart('\uFEFF'));
    }

    [Fact]
    public void Windows_1252_and_GBK_bytes_decode_as_their_letters()
    {
        var western = Encoding.GetEncoding(1252).GetBytes("' R\u00e9sum\u00e9 g\u00e9n\u00e9ral\r\n");
        Assert.Equal("' R\u00e9sum\u00e9 g\u00e9n\u00e9ral\r\n", DocumentReaders.DecodeText(western, 1252));
        var chinese = Encoding.GetEncoding(936).GetBytes("' \u79c1\u6709\u51fd\u6570\r\n");
        Assert.Equal("' \u79c1\u6709\u51fd\u6570\r\n", DocumentReaders.DecodeText(chinese, 936));
    }

    [Theory]
    [InlineData("bas")]
    [InlineData("cls")]
    public async Task Saving_a_vba_module_keeps_its_original_bytes_and_encoding(string target)
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "LedgerEntry.cls");
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Source)).ToArray();
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

        var output = await ConvertAsync(path, target);

        Assert.Equal(target == "bas" ? "LedgerEntry.bas" : "LedgerEntry (2).cls", Path.GetFileName(output));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_text_file_saves_as_bas_and_cls_as_utf8_text()
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "notes.txt");
        const string source = "Option Explicit\r\nSub Main()\r\n    MsgBox \"Hi\"\r\nEnd Sub\r\n";
        await File.WriteAllTextAsync(path, source, new UTF8Encoding(false), TestContext.Current.CancellationToken);

        foreach (var target in new[] { "bas", "cls" })
        {
            var output = await ConvertAsync(path, target);
            Assert.Equal($"notes.{target}", Path.GetFileName(output));
            var written = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
            Assert.Equal([0xEF, 0xBB, 0xBF], written[..3]);
            Assert.Equal(source, Encoding.UTF8.GetString(written, 3, written.Length - 3));
        }
    }

    [Fact]
    public async Task A_vba_class_module_converts_to_docx_hwpx_html_and_markdown()
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "LedgerEntry.cls");
        await File.WriteAllTextAsync(path, Source, TestContext.Current.CancellationToken);

        var hwpx = await ConvertAsync(path, "hwpx");
        Assert.Equal("LedgerEntry.hwpx", Path.GetFileName(hwpx));
        using (var zip = ZipFile.OpenRead(hwpx))
        {
            var entry = Assert.Single(zip.Entries, e => e.FullName.StartsWith("Contents/section", StringComparison.Ordinal));
            using var reader = new StreamReader(entry.Open());
            var xml = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            Assert.Contains("Attribute VB_Name", xml);
            Assert.Contains("Public Property Get Amount", xml);
        }

        var docx = await ConvertAsync(path, "docx");
        Assert.Equal("LedgerEntry.docx", Path.GetFileName(docx));
        using (var zip = ZipFile.OpenRead(docx))
        {
            using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
            var xml = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            Assert.Contains("Attribute VB_Name", xml);
            Assert.Contains("Public Property Get Amount", xml);
        }

        var html = await ConvertAsync(path, "html");
        var page = await File.ReadAllTextAsync(html, TestContext.Current.CancellationToken);
        Assert.Equal("LedgerEntry.html", Path.GetFileName(html));
        Assert.Contains("Attribute VB_Name", page);
        Assert.Contains("Public Property Get Amount", page);

        var md = await ConvertAsync(path, "md");
        var markdown = await File.ReadAllTextAsync(md, TestContext.Current.CancellationToken);
        Assert.Equal("LedgerEntry.md", Path.GetFileName(md));
        Assert.Contains("Attribute VB\\_Name", markdown);
        Assert.Contains("Public Property Get Amount", markdown);
    }

    [Fact]
    public async Task A_vba_class_module_becomes_csv_a_json_and_xml_line_table()
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "LedgerEntry.cls");
        await File.WriteAllTextAsync(path, Source.Replace("'True", "'True, \"quoted\"", StringComparison.Ordinal), TestContext.Current.CancellationToken);

        var csv = await ConvertAsync(path, "csv");
        Assert.Equal("LedgerEntry.csv", Path.GetFileName(csv));
        var bytes = await File.ReadAllBytesAsync(csv, TestContext.Current.CancellationToken);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var rows = CsvFormat.Parse(Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), ',');
        Assert.Equal(["Line", "Text"], rows[0]);
        Assert.Equal(14, rows.Count);
        Assert.Equal("1", rows[1][0]);
        Assert.Equal("VERSION 1.0 CLASS", rows[1][1]);
        Assert.Equal("3", rows[3][0]);
        Assert.Equal("  MultiUse = -1  'True, \"quoted\"", rows[3][1]);
        Assert.Equal("8", rows[8][0]);
        Assert.Equal("", rows[8][1]);
        Assert.Equal("13", rows[13][0]);
        Assert.Equal("End Property", rows[13][1]);

        var json = await ConvertAsync(path, "json");
        using (var document = JsonDocument.Parse(await File.ReadAllBytesAsync(json, TestContext.Current.CancellationToken)))
        {
            var root = document.RootElement;
            Assert.Equal(JsonValueKind.Array, root.ValueKind);
            Assert.Equal(13, root.GetArrayLength());
            Assert.Equal(1, root[0].GetProperty("Line").GetInt32());
            Assert.Equal("VERSION 1.0 CLASS", root[0].GetProperty("Text").GetString());
            Assert.Equal("  MultiUse = -1  'True, \"quoted\"", root[2].GetProperty("Text").GetString());
        }

        var xml = await ConvertAsync(path, "xml");
        var tree = XDocument.Load(xml);
        Assert.Equal(13, tree.Descendants("item").Count());
        Assert.Equal("VERSION 1.0 CLASS", tree.Descendants("Text").First().Value);
    }

    [Fact]
    public void The_text_pipeline_routes_vba_modules_to_every_applicable_built_in_target()
    {
        var planner = new ConverterCatalog(fx.Converters.Where(c => c.Id is not ("pandoc" or "libreoffice"))).CreatePlanner();
        foreach (var target in new[] { "txt", "bas", "cls", "docx", "hwpx", "html", "md", "epub", "fb2", "htmlz", "txtz", "csv", "json", "jsonl", "xml", "yaml", "toml" })
            Assert.NotNull(planner.Plan("vba", target));
        // Spreadsheets and macro-enabled workbooks are not made from source text: those need a real workbook.
        Assert.Null(planner.Plan("vba", "xlsx"));
        Assert.Null(planner.Plan("vba", "xlsm"));
        Assert.Null(planner.Plan("vba", "ods"));
        // .bas modules read through the same VBA format.
        Assert.NotNull(planner.Plan("vba", "txt"));
    }

    [Fact]
    public async Task A_vba_class_module_becomes_a_pdf_of_its_text()
    {
        var available = fx.Converters.Where(c => fx.Catalog.StatusOf(c).IsAvailable).Select(c => c.Id).ToHashSet();
        Assert.SkipUnless(available.Contains("rhwp") || available.Contains("libreoffice"), "neither rhwp nor LibreOffice is available");
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "LedgerEntry.cls");
        await File.WriteAllTextAsync(path, Source, TestContext.Current.CancellationToken);

        var output = await ConvertAsync(path, "pdf");

        Assert.Equal("LedgerEntry.pdf", Path.GetFileName(output));
        var text = PdfDocumentReader.PlainText(PdfDocumentReader.ReadText(output));
        Assert.Contains("Attribute VB_Name", text);
        Assert.Contains("Public Property Get Amount", text);
    }
}
