// Documents through Filee's own engines, and through those downloaded or bundled separately (LibreOffice, rhwp): the
// tests of the latter skip when the engine is not available, so CI stays green without them.

using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Hwp;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Office;

namespace Filee.Engines.Tests;

public class DocumentEngineTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>The engine with this id; skips the test when it is not registered.</summary>
    private IConverter Engine(string id)
    {
        var engine = fx.Converters.SingleOrDefault(c => c.Id == id);
        Assert.SkipUnless(engine is not null, $"{id} not registered");
        return engine!;
    }

    private void SkipUnlessAvailable(string id)
    {
        var status = fx.Catalog.StatusOf(Engine(id));
        Assert.SkipUnless(status.IsAvailable, $"{id} not available ({status.ReasonKey})");
    }

    [Theory]
    [InlineData("docx", "pdf", false, "pdf:writer_pdf_Export")]
    [InlineData("xlsx", "pdf", false, "pdf:calc_pdf_Export")]
    [InlineData("docx", "pdf", true, "pdf:writer_pdf_Export:{\"SelectPdfVersion\":{\"type\":\"long\",\"value\":\"2\"}}")]
    [InlineData("odt", "docx", false, "docx:MS Word 2007 XML")]
    [InlineData("xlsx", "html", false, "html:HTML (StarCalc)")]
    public void LibreOffice_filter_names(string from, string to, bool pdfA, string expected) =>
        Assert.Equal(expected, LibreOfficeConverter.FilterFor(from, to, pdfA));

    [Fact]
    public async Task LibreOffice_txt_to_docx_and_pdf()
    {
        SkipUnlessAvailable("libreoffice");
        var dir = fx.NewFolder();
        var txt = Path.Combine(dir, "note.txt");
        await File.WriteAllTextAsync(txt, "Filee 변환 테스트\n文件转换测试\nHello", TestContext.Current.CancellationToken);

        var docx = await fx.ConvertAsync([txt], new Preset { TargetFormat = "docx" });
        Assert.Equal(JobState.Completed, docx.State);

        var pdf = await fx.ConvertAsync([docx.Outputs.Single()], new Preset { TargetFormat = "pdf" });
        Assert.Equal(JobState.Completed, pdf.State);
        Assert.True(new FileInfo(pdf.Outputs.Single()).Length > 1000);
    }

    [Fact]
    public async Task Hwpx_to_pdf()
    {
        var hwpx = await fx.MakeHwpxAsync(fx.NewFolder());

        var job = await fx.ConvertAsync([hwpx], new Preset { TargetFormat = "pdf" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.True(new FileInfo(job.Outputs.Single()).Length > 1000);
    }

    [Fact]
    public async Task Hwpx_becomes_hwp_and_comes_back()
    {
        var hwpx = await fx.MakeHwpxAsync(fx.NewFolder());

        var hwp = await fx.ConvertAsync([hwpx], new Preset { TargetFormat = "hwp" });
        Assert.True(hwp.State == JobState.Completed, string.Join("; ", hwp.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        // HWP 5.0 is an OLE compound file.
        var header = new byte[8];
        await using (var stream = File.OpenRead(hwp.Outputs.Single()))
            await stream.ReadExactlyAsync(header, TestContext.Current.CancellationToken);
        Assert.Equal([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1], header);

        var back = await fx.ConvertAsync([hwp.Outputs.Single()], new Preset { TargetFormat = "hwpx" });
        Assert.Equal(JobState.Completed, back.State);
        // Both ways with Filee's own HWP writer and reader, ranked above rhwp's convert and export-hwpx.
        Assert.Equal("hwpx-writer", Assert.Single(fx.Catalog.CreatePlanner().Plan("hwpx", "hwp")!.Steps).Converter.Id);
        Assert.Equal("hwpx-writer", Assert.Single(fx.Catalog.CreatePlanner().Plan("hwp", "hwpx")!.Steps).Converter.Id);
        Assert.Contains("두 번째 문단입니다", HwpxAssert.ReadBackText(back.Outputs.Single()));
    }

    [Fact]
    public async Task Rhwp_time_limit_grows_with_the_documents_text()
    {
        var dir = fx.NewFolder();
        var hwpx = await fx.MakeHwpxAsync(dir);
        using (var zip = ZipFile.OpenRead(hwpx))
            Assert.Equal(zip.Entries.Where(e => e.FullName.StartsWith("Contents/section", StringComparison.Ordinal)).Sum(e => e.Length), RhwpConverter.TextSize(hwpx));
        var hwp = Path.Combine(dir, "deflated.hwp");
        await File.WriteAllBytesAsync(hwp, new byte[1000], TestContext.Current.CancellationToken);
        Assert.Equal(3000, RhwpConverter.TextSize(hwp)); // not a ZIP: an HWP's text is deflated to about a third

        Assert.Equal(TimeSpan.FromMinutes(2), RhwpConverter.TimeLimit(0));
        Assert.Equal(TimeSpan.FromMinutes(32), RhwpConverter.TimeLimit(1024 * 1024));
        Assert.Equal(TimeSpan.FromMinutes(60), RhwpConverter.TimeLimit(100 * 1024 * 1024)); // a hung rhwp is still stopped
    }

    [Fact]
    public void A_direct_pdf_without_some_of_the_characters_is_noticed()
    {
        // Issue #993: rhwp's direct backend left out the Chinese characters its font lacked.
        var pdf = new GlyphPdfBuilder().Run("工费", 72, 72, 24).Glyph(" ", 96, 72, 6).Run("序号", 102, 72, 24).Save(Path.Combine(fx.NewFolder(), "direct.pdf"));

        Assert.False(RhwpConverter.DropsCharacters(pdf, 4));
        Assert.False(RhwpConverter.DropsCharacters(pdf, 3));
        Assert.True(RhwpConverter.DropsCharacters(pdf, 5));
        Assert.False(RhwpConverter.DropsCharacters(pdf, null)); // an HWP's characters aren't counted
        Assert.False(RhwpConverter.DropsCharacters(pdf, 1_000_000)); // too many to wait for the other backend
        var broken = Path.Combine(fx.NewFolder(), "broken.pdf");
        File.WriteAllText(broken, "not a pdf");
        Assert.False(RhwpConverter.DropsCharacters(broken, 5));
    }

    [Fact]
    public async Task Rhwp_progress_follows_the_characters_it_draws()
    {
        // A table cell takes hundreds of bytes of XML for a few characters, and rhwp's time goes by characters: a
        // 65-page workbook (12.8 MB of XML, 180 000 characters) was estimated at over three hours.
        var dir = fx.NewFolder();
        var csv = Path.Combine(dir, "명단.csv");
        await File.WriteAllTextAsync(csv, "이름,금액\n홍길동,\"1,000\"\nKim Lee,  7 \n", TestContext.Current.CancellationToken);
        var hwpx = Assert.Single((await fx.ConvertAsync([csv], new Preset { TargetFormat = "hwpx" })).Outputs);

        Assert.Equal(2 + 2 + 3 + 5 + 6 + 1, RhwpConverter.Characters(hwpx)); // spaces aren't drawn
        var hwp = Path.Combine(dir, "deflated.hwp");
        await File.WriteAllBytesAsync(hwp, new byte[1000], TestContext.Current.CancellationToken);
        Assert.Null(RhwpConverter.Characters(hwp));

        Assert.Equal(TimeSpan.FromMinutes(10.5), RhwpConverter.Typical(180_000, 12 * 1048576, direct: false));
        Assert.Equal(TimeSpan.FromSeconds(36), RhwpConverter.Typical(180_000, 12 * 1048576, direct: true));
        Assert.Equal(TimeSpan.FromMinutes(15), RhwpConverter.Typical(null, 1048576, direct: false)); // an HWP: by its size
        Assert.Equal(TimeSpan.FromSeconds(1.5), RhwpConverter.Typical(10, 1000, direct: false));
    }

    [Theory]
    [InlineData("매출.xlsx", true)]
    [InlineData("data.CSV", true)]
    [InlineData("old.xls", true)]
    [InlineData("calc.ods", true)]
    [InlineData("report.docx", false)]
    [InlineData("form.hwpx", false)]
    [InlineData("form.hwp", false)]
    public void Rhwp_draws_documents_written_from_spreadsheets_with_its_direct_backend(string source, bool direct)
    {
        Assert.Equal(direct, RhwpConverter.UsesDirectBackend(source));
        Assert.All(SheetDocument.SourceFormats, f => Assert.Contains(f, DocumentReaders.BuiltInFormats));
    }

    [Fact]
    public async Task Csv_to_pdf()
    {
        var dir = fx.NewFolder();
        var csv = Path.Combine(dir, "재고.csv");
        await File.WriteAllLinesAsync(csv, ["품명,수량,단가", .. Enumerable.Range(1, 120).Select(i => $"부품 {i},{i},\"{i * 1000:N0}\"")], TestContext.Current.CancellationToken);
        Assert.Equal("layout", Assert.Single(fx.Catalog.CreatePlanner().Plan("csv", "pdf")!.Steps).Converter.Id);

        var job = await fx.ConvertAsync([csv], new Preset { TargetFormat = "pdf" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            Assert.True(PDFtoImage.Conversion.GetPageCount(await File.ReadAllBytesAsync(job.Outputs.Single(), TestContext.Current.CancellationToken)) >= 2);
    }

    [Fact]
    public async Task With_the_renderer_off_a_document_goes_to_pdf_through_rhwp()
    {
        SkipUnlessAvailable("rhwp");
        Assert.Equal(["hwpx-writer", "rhwp"], fx.RhwpCatalog.CreatePlanner().Plan("docx", "pdf")!.Steps.Select(s => s.Converter.Id));
        Assert.Equal("rhwp", Assert.Single(fx.RhwpCatalog.CreatePlanner().Plan("hwpx", "pdf")!.Steps).Converter.Id);
        var docx = new DocxBuilder().Paragraph(DocxBuilder.P(DocxBuilder.R("Through rhwp"))).Save(Path.Combine(fx.NewFolder(), "note.docx"));

        var job = await fx.ConvertAsync([docx], new Preset { TargetFormat = "pdf" }, fx.RhwpCatalog);

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(job.Outputs.Single());
        Assert.Contains("rhwp", pdf.GetPage(1).Text);
    }
}
