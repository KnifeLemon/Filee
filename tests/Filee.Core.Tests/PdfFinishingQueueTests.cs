// Watermark, page numbers and password are applied by JobQueue to every PDF a job writes, whichever engine made it,
// and once to a merged PDF.

using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Presets;

namespace Filee.Core.Tests;

public class PdfFinishingQueueTests
{
    /// <summary>Converts like <see cref="FakeConverter"/> and records the PDFs it was asked to finish.</summary>
    private sealed class FakeFinisher(params ConversionEdge[] edges) : IConverter, IPdfFinisher
    {
        private readonly FakeConverter _writer = new("pdfsharp", edges);

        public List<string> Finished { get; } = [];
        public List<string> Names { get; } = [];
        public List<string> Bates { get; } = [];

        /// <summary>The pages of a source PDF by its name, else 1; -1: it can't be read.</summary>
        public Dictionary<string, int> Pages { get; } = [];

        /// <summary>Converting a source with this in its name fails.</summary>
        public string? FailOn { get; set; }
        public string Id => "pdfsharp";
        public string DisplayName => "PDFsharp";
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
            FailOn is { } name && step.InputPath.Contains(name) ? throw new IOException("boom")
                : _writer.ConvertAsync(step, progress, cancellationToken);

        public int CountPages(string path, PdfOptions options) =>
            Pages.GetValueOrDefault(Path.GetFileName(path), 1) is >= 0 and var pages ? pages : throw new IOException("in use");

        public Task FinishAsync(string path, PdfOptions options, string fileName, CancellationToken cancellationToken)
        {
            lock (Finished)
            {
                Finished.Add(Path.GetFileName(path));
                Names.Add(fileName);
                Bates.Add($"{fileName} {options.BatesNumber}".Trim());
            }
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Every_pdf_of_a_job_is_finished_whichever_engine_wrote_it()
    {
        using var dir = new TempDir();
        var finisher = new FakeFinisher(new ConversionEdge("jpg", "pdf"));
        var office = new FakeConverter("rhwp", new ConversionEdge("docx", "pdf"));
        await using var queue = new JobQueue(new ConverterCatalog([finisher, office]));

        var job = new ConversionJob([dir.File("scan.jpg"), dir.File("report.docx")],
            new Preset { TargetFormat = "pdf", Pdf = { HeaderLeft = "{file}" } }, "Test");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(["report.pdf", "scan.pdf"], finisher.Finished.Order());
        Assert.Equal(["report", "scan"], finisher.Names.Order()); // the source names, for {file}
    }

    private static Preset Bates(string first = "ABC-000001") => new() { TargetFormat = "pdf", Pdf = { BatesNumber = first } };

    [Theory]
    [InlineData("ABC-000001", 12, "ABC-000013")]
    [InlineData("99", 1, "100")]
    [InlineData("Smith v. 7 / ", 2, "Smith v. 7 / 000003")]
    [InlineData("", 0, "000001")]
    [InlineData("20260000000009", 1, "20260000000010")]
    public void Bates_numbers_count_the_digits_at_the_end(string first, int pages, string expected) =>
        Assert.Equal(expected, BatesNumbers.After(first, pages));

    [Fact]
    public async Task Bates_numbers_go_on_through_the_batch_and_a_failed_file_shifts_none()
    {
        using var dir = new TempDir();
        var finisher = new FakeFinisher(new ConversionEdge("pdf", "pdf"), new ConversionEdge("jpg", "pdf"))
        {
            Pages = { ["a.pdf"] = 3, ["gone.pdf"] = 5, ["b.pdf"] = 2, ["busy.pdf"] = -1, ["c.pdf"] = 1 },
            FailOn = "gone",
        };
        await using var queue = new JobQueue(new ConverterCatalog([finisher]));
        var preset = Bates();
        string[] sources = [.. new[] { "a.pdf", "gone.pdf", "photo.jpg", "b.pdf", "busy.pdf", "c.pdf" }.Select(name => dir.File(name))];
        var job = new ConversionJob(sources, preset, "Test");

        await queue.RunAsync(job);

        Assert.Equal(["a ABC-000001", "b ABC-000009", "c ABC-000011"], finisher.Bates.Order()); // the photo isn't rewritten
        Assert.Equal([FileState.Done, FileState.Failed, FileState.Done, FileState.Done, FileState.Failed, FileState.Done], job.Files.Select(f => f.State));
        Assert.Equal(("ABC-000001", null), (preset.Pdf.BatesNumber, preset.Pdf.BatesFirst)); // the user's own preset is left alone

        // Again, from the history: the failed file has the numbers kept for it, the one that couldn't be read the next free ones.
        finisher.Bates.Clear();
        finisher.FailOn = null;
        finisher.Pages["busy.pdf"] = 4;
        await queue.RunAsync(new ConversionJob([sources[4], sources[1]], HistoryEntry.From(job).Preset!, "Test"));

        Assert.Equal(["busy ABC-000012", "gone ABC-000004"], finisher.Bates.Order());
    }

    [Fact]
    public async Task A_merged_pdf_is_bates_numbered_from_the_first_number()
    {
        using var dir = new TempDir();
        var finisher = new FakeFinisher(new ConversionEdge("jpg", "pdf"));
        await using var queue = new JobQueue(new ConverterCatalog([finisher]), new FakeMerger());
        var preset = Bates();
        preset.Pdf.MergeIntoSingle = true;

        await queue.RunAsync(new ConversionJob([dir.File("a.jpg"), dir.File("b.jpg")], preset, "Test"));

        Assert.EndsWith(" ABC-000001", Assert.Single(finisher.Bates));
    }

    [Fact]
    public async Task Nothing_is_finished_without_the_options_or_for_other_targets()
    {
        using var dir = new TempDir();
        var finisher = new FakeFinisher(new ConversionEdge("jpg", "pdf"), new ConversionEdge("jpg", "png"));
        await using var queue = new JobQueue(new ConverterCatalog([finisher]));

        await queue.RunAsync(new ConversionJob([dir.File("a.jpg")], new Preset { TargetFormat = "pdf" }, "Test"));
        await queue.RunAsync(new ConversionJob([dir.File("b.jpg")], new Preset { TargetFormat = "png", Pdf = { Watermark = "DRAFT" } }, "Test"));

        Assert.Empty(finisher.Finished);
    }

    [Fact]
    public async Task A_merged_pdf_is_finished_once_so_its_pages_are_numbered_through()
    {
        using var dir = new TempDir();
        var finisher = new FakeFinisher(new ConversionEdge("jpg", "pdf"));
        await using var queue = new JobQueue(new ConverterCatalog([finisher]), new FakeMerger());

        var job = new ConversionJob([dir.File("1.jpg"), dir.File("2.jpg")],
            new Preset { TargetFormat = "pdf", Pdf = { MergeIntoSingle = true, PageNumbers = true, Watermark = "DRAFT" } }, "Test");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([Path.GetFileName(job.Outputs.Single())], finisher.Finished);
        Assert.Equal([Path.GetFileNameWithoutExtension(job.Outputs.Single())], finisher.Names);
    }
}
