// "Fronts and backs from a one-sided scanner" (#2298): two scans become one PDF in page order.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class PdfInterleaveTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static string Scan(string folder, string name, params string[] pages)
    {
        var pdf = new PdfBuilder();
        var font = pdf.Font();
        foreach (var text in pages)
        {
            pdf.NewPage(300, 400);
            pdf.Line(text, 20, font, 100, 200);
        }
        return pdf.Save(Path.Combine(folder, name));
    }

    private static Preset Interleave() => new() { TargetFormat = "pdf", Pdf = { MergeIntoSingle = true, InterleaveBacks = true } };

    [Fact]
    public async Task Fronts_and_reversed_backs_end_up_in_page_order()
    {
        var folder = fx.NewFolder();
        var job = await fx.ConvertAsync([Scan(folder, "fronts.pdf", "P1", "P3", "P5"), Scan(folder, "backs.pdf", "P6", "P4", "P2")], Interleave());

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        using var merged = PigDocument.Open(Assert.Single(job.Outputs));
        Assert.Equal(["P1", "P2", "P3", "P4", "P5", "P6"], merged.GetPages().Select(page => page.Text));
    }

    [Fact]
    public async Task Different_page_counts_are_refused_with_both_counts()
    {
        var folder = fx.NewFolder();
        var job = await fx.ConvertAsync([Scan(folder, "fronts.pdf", "P1", "P3", "P5"), Scan(folder, "backs.pdf", "P4", "P2")], Interleave());

        Assert.Equal(JobState.Failed, job.State);
        Assert.All(job.Files, file => Assert.Equal(("error.interleave_page_counts", "3 / 2"), (file.ErrorKey, file.ErrorDetail)));
        Assert.Empty(job.Outputs);
        Assert.Equal(2, Directory.GetFiles(folder, "*.pdf").Length);
    }
}
