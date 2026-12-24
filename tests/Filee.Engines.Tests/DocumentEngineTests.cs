// Documents through Filee's own engines, and through LibreOffice, whose test is skipped when it isn't
// available, so CI stays green without it.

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
        // Both ways with Filee's own HWP writer and reader.
        Assert.Equal("hwpx-writer", Assert.Single(fx.Catalog.CreatePlanner().Plan("hwpx", "hwp")!.Steps).Converter.Id);
        Assert.Equal("hwpx-writer", Assert.Single(fx.Catalog.CreatePlanner().Plan("hwp", "hwpx")!.Steps).Converter.Id);
        Assert.Contains("두 번째 문단입니다", HwpxAssert.ReadBackText(back.Outputs.Single()));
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
}
