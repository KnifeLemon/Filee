// A file made of pictures (a scan, a photo, a comic) converted to a format people expect text in says why there is
// none, and points to "Recognize text (OCR)" where the preset has it (#2451).

using Filee.Core.Conversion;
using Filee.Core.Presets;

namespace Filee.Core.Tests;

public class OnlyPicturesNoticeTests
{
    /// <summary>Stands in for the engine that looks into files, for the formats it knows.</summary>
    private sealed class PictureCheck(bool? answer, params string[] formats) : IConverter, IPictureCheck
    {
        public string Id => "check";
        public string DisplayName => "check";
        public IReadOnlyList<ConversionEdge> Edges => [];
        public int MaxParallelism => 0;
        public List<(string Path, string From, string To)> Asked { get; } = [];
        public Exception? Failure { get; init; }
        public Func<string, bool>? Of { get; init; }
        /// <summary>Runs while the file is looked into.</summary>
        public Action? During { get; init; }

        public EngineStatus GetStatus() => EngineStatus.Available();

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public bool? HoldsOnlyPictures(string path, string from, string to, Preset preset, CancellationToken cancellationToken)
        {
            lock (Asked)
                Asked.Add((path, from, to));
            During?.Invoke();
            if (Failure is not null)
                throw Failure;
            return !formats.Contains(from) ? null : Of?.Invoke(Path.GetFileName(path)) ?? answer;
        }
    }

    private static readonly FakeConverter Engine = new("engine",
        new("png", "pdf"), new("pdf", "docx"), new("pdf", "hwpx"), new("pdf", "md"), new("pdf", "txt"), new("pdf", "pptx"), new("pdf", "jpg"),
        new("pdf", "cbz"), new("docx", "html"), new("docx", "txt"), new("docx", "rtf"), new("txt", "epub"), new("cbz", "epub"), new("cbz", "pdf"),
        new("stl", "pdf"), new("pptx", "odp"), new("odp", "pptx"), new("pdf", "pdf", Ocr: true), new("png", "pdf", Ocr: true));

    private static async Task<ConversionJob> ConvertAsync(IReadOnlyList<string> files, Preset preset, PictureCheck check, FakeConverter? engine = null)
    {
        await using var queue = new JobQueue(new ConverterCatalog([engine ?? Engine, check]));
        var job = new ConversionJob(files, preset, "Test");
        await queue.RunAsync(job);
        return job;
    }

    [Theory]
    [InlineData("scan.pdf", "docx", "notice.only_pictures_ocr")]
    [InlineData("scan.pdf", "hwpx", "notice.only_pictures_ocr")]
    [InlineData("scan.pdf", "md", "notice.only_pictures_ocr")]
    [InlineData("scan.png", "docx", "notice.only_pictures_ocr")]
    [InlineData("scan.pdf", "html", "notice.only_pictures")] // no "Recognize text" for these
    [InlineData("scan.pdf", "pptx", "notice.only_pictures")]
    [InlineData("scan.cbz", "epub", "notice.only_pictures")]
    [InlineData("scan.cbz", "docx", "notice.only_pictures")] // through a PDF, but a comic can't be recognized
    [InlineData("scan.docx", "txt", "notice.only_pictures")]
    [InlineData("scan.pdf", "rtf", "notice.only_pictures")]
    public async Task A_file_of_pictures_is_converted_with_the_reason_it_has_no_text(string name, string target, string notice)
    {
        using var dir = new TempDir();

        var job = await ConvertAsync([dir.File(name)], new Preset { TargetFormat = target }, new PictureCheck(true, "pdf", "cbz", "docx"));

        Assert.Equal(FileState.Done, job.Files[0].State);
        Assert.Single(job.Outputs);
        Assert.Equal(notice, job.Files[0].NoticeKey);
    }

    [Theory]
    [InlineData("scan.pdf", "docx")]
    [InlineData("scan.cbz", "epub")]
    public async Task A_file_with_text_has_no_notice(string name, string target)
    {
        using var dir = new TempDir();

        var job = await ConvertAsync([dir.File(name)], new Preset { TargetFormat = target }, new PictureCheck(false, "pdf", "cbz"));

        Assert.Equal(FileState.Done, job.Files[0].State);
        Assert.Null(job.Files[0].NoticeKey);
    }

    [Theory]
    [InlineData("scan.pdf", "jpg")]
    [InlineData("scan.pdf", "cbz")]
    [InlineData("scan.png", "pdf")]
    [InlineData("scan.odp", "pptx")] // slides stay slides: nothing is lost
    [InlineData("scan.docx", "rtf")] // nor when a Word file stays a document
    [InlineData("cube.stl", "docx")] // a 3D model isn't made of pictures
    public async Task A_result_nobody_expects_text_in_is_not_looked_into(string name, string target)
    {
        using var dir = new TempDir();
        var check = new PictureCheck(true, "pdf", "png", "odp", "docx", "stl");

        var job = await ConvertAsync([dir.File(name)], new Preset { TargetFormat = target }, check);

        Assert.Equal(FileState.Done, job.Files[0].State);
        Assert.Null(job.Files[0].NoticeKey);
        Assert.Empty(check.Asked);
    }

    [Theory]
    [InlineData("scan.pdf", "txt", true, "error.only_pictures_ocr")]
    [InlineData("scan.png", "txt", true, "error.only_pictures_ocr")]
    [InlineData("scan.pdf", "epub", true, "error.only_pictures")]
    [InlineData("scan.cbz", "txt", true, "error.only_pictures")]
    [InlineData("blank.pdf", "txt", false, "error.no_text")]
    [InlineData("blank.pdf", "txt", null, "error.no_text")]
    public async Task A_refusal_for_want_of_text_says_what_the_file_is(string name, string target, bool? pictures, string error)
    {
        using var dir = new TempDir();
        var engine = new FakeConverter("engine", [.. Engine.Edges.Where(e => (e.From, e.To) != ("docx", "txt"))])
        {
            FailureTo = ("txt", new ConversionRefusedException("error.no_text")),
        };

        var job = await ConvertAsync([dir.File(name)], new Preset { TargetFormat = target }, new PictureCheck(pictures, "pdf"), engine);

        Assert.Equal(FileState.Failed, job.Files[0].State);
        Assert.Equal(error, job.Files[0].ErrorKey);
        Assert.Null(job.Files[0].ErrorDetail);
        Assert.Empty(job.Outputs);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("txt")]
    public async Task A_scan_whose_text_was_recognized_has_no_notice(string target)
    {
        using var dir = new TempDir();

        var job = await ConvertAsync([dir.File("scan.pdf")], new Preset { TargetFormat = target, Pdf = { Ocr = true } }, new PictureCheck(false, "pdf"));

        Assert.Equal(FileState.Done, job.Files[0].State);
        Assert.Null(job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task With_recognition_on_the_recognized_pdf_is_looked_into_not_the_scan()
    {
        using var dir = new TempDir();
        var check = new PictureCheck(true, "pdf");
        var scan = dir.File("photo.pdf");

        var job = await ConvertAsync([scan], new Preset { TargetFormat = "docx", Pdf = { Ocr = true } }, check);

        var (path, from, to) = Assert.Single(check.Asked);
        Assert.Equal(("pdf", "docx"), (from, to));
        Assert.NotEqual(scan, path);
        // The option isn't suggested when it is on already.
        Assert.Equal("notice.only_pictures", job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task With_recognition_on_and_nothing_found_a_txt_fails_without_suggesting_it()
    {
        using var dir = new TempDir();
        var engine = new FakeConverter("engine", [.. Engine.Edges]) { FailureTo = ("txt", new ConversionRefusedException("error.no_text")) };

        var job = await ConvertAsync([dir.File("photo.png")], new Preset { TargetFormat = "txt", Pdf = { Ocr = true } }, new PictureCheck(true, "pdf"), engine);

        Assert.Equal("error.no_text", job.Files[0].ErrorKey);
    }

    [Fact]
    public async Task A_clean_scan_without_tesseract_keeps_its_own_notice()
    {
        using var dir = new TempDir();
        var engine = new FakeConverter("engine", new ConversionEdge("png", "pdf"), new ConversionEdge("pdf", "docx"));
        var preset = new Preset { TargetFormat = "docx", Image = { CleanScan = CleanScanMode.Grey }, Pdf = { Ocr = true } };

        var job = await ConvertAsync([dir.File("page.png")], preset, new PictureCheck(true, "pdf"), engine);

        Assert.Equal(FileState.Done, job.Files[0].State);
        Assert.Equal("notice.scan_without_text", job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task A_clean_scan_without_tesseract_to_txt_asks_for_the_engine_as_any_other_scan_does()
    {
        using var dir = new TempDir();
        var engine = new FakeConverter("engine", new ConversionEdge("png", "pdf"), new ConversionEdge("pdf", "txt"))
        {
            FailureTo = ("txt", new ConversionRefusedException("error.no_text")),
        };
        async Task<FileResult> ConvertPageAsync(CleanScanMode mode) => (await ConvertAsync([dir.File("page.png")],
            new Preset { TargetFormat = "txt", Image = { CleanScan = mode }, Pdf = { Ocr = true } }, new PictureCheck(true, "pdf"), engine)).Files[0];

        var plain = await ConvertPageAsync(CleanScanMode.Off);
        var clean = await ConvertPageAsync(CleanScanMode.Grey);

        Assert.Equal((FileState.Failed, "error.no_route"), (clean.State, clean.ErrorKey));
        Assert.Equal(plain.ErrorKey, clean.ErrorKey);
        Assert.Equal(plain.ErrorDetail, clean.ErrorDetail);
        Assert.True(clean.FailedRoute!.Ocr);
        Assert.Equal(plain.FailedRoute, clean.FailedRoute);
    }

    [Fact]
    public async Task The_notice_wins_over_an_engines_own()
    {
        using var dir = new TempDir();
        var engine = new FakeConverter("engine", new ConversionEdge("pdf", "docx")) { Notice = "notice.macros_not_run" };

        var job = await ConvertAsync([dir.File("scan.pdf")], new Preset { TargetFormat = "docx" }, new PictureCheck(true, "pdf"), engine);

        Assert.Equal("notice.only_pictures_ocr", job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task A_later_note_about_the_original_stays()
    {
        using var dir = new TempDir();
        var preset = new Preset { TargetFormat = "docx", Output = { TrashOriginalAfterConvert = true } };

        // No Trash here: the original is kept, which the user has to know.
        var job = await ConvertAsync([dir.File("scan.pdf")], preset, new PictureCheck(true, "pdf"));

        Assert.Equal("notice.trash_original_kept", job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task A_skipped_file_has_no_notice()
    {
        using var dir = new TempDir();
        var scan = dir.File("scan.pdf");
        dir.File("scan.docx");
        var preset = new Preset { TargetFormat = "docx", Output = { Conflict = ConflictPolicy.Skip } };

        var job = await ConvertAsync([scan], preset, new PictureCheck(true, "pdf"));

        Assert.Equal(FileState.Skipped, job.Files[0].State);
        Assert.Null(job.Files[0].NoticeKey);
    }

    [Theory]
    [InlineData(true, "notice.only_pictures")]
    [InlineData(false, null)]
    public async Task The_first_file_on_the_way_decides_over_a_later_one(bool first, string? notice)
    {
        using var dir = new TempDir();
        var check = new PictureCheck(null, "pdf", "docx") { Of = name => name.EndsWith(".pdf", StringComparison.Ordinal) == first };

        var job = await ConvertAsync([dir.File("scan.pdf")], new Preset { TargetFormat = "html" }, check);

        Assert.Equal(FileState.Done, job.Files[0].State);
        Assert.Equal(notice, job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task What_the_first_file_on_the_way_said_stays_when_a_later_one_cannot_be_looked_into()
    {
        using var dir = new TempDir();

        // PDF → DOCX → HTML, and the check knows PDF only.
        var job = await ConvertAsync([dir.File("scan.pdf")], new Preset { TargetFormat = "html" }, new PictureCheck(true, "pdf"));

        Assert.Equal("notice.only_pictures", job.Files[0].NoticeKey);
    }

    [Theory]
    [InlineData("scan_p1.docx", null)]
    [InlineData("scan_p2.docx", null)]
    [InlineData("none", "notice.only_pictures")]
    public async Task Text_in_one_of_several_files_on_the_way_is_enough(string withText, string? notice)
    {
        using var dir = new TempDir();
        var split = new FakeConverter("split", new ConversionEdge("pdf", "docx")) { OutputsPerInput = 2 };
        var join = new FakeConverter("join", new ConversionEdge("docx", "html"));
        var check = new PictureCheck(null, "docx") { Of = name => name != withText };
        await using var queue = new JobQueue(new ConverterCatalog([split, join, check]));
        var job = new ConversionJob([dir.File("scan.pdf")], new Preset { TargetFormat = "html" }, "Test");

        await queue.RunAsync(job);

        Assert.Equal(FileState.Done, job.Files[0].State);
        Assert.Equal(notice, job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task In_a_batch_only_the_file_of_pictures_has_the_notice()
    {
        using var dir = new TempDir();
        var check = new PictureCheck(null, "pdf") { Of = name => name == "scan.pdf" };

        var job = await ConvertAsync([dir.File("scan.pdf"), dir.File("report.pdf")], new Preset { TargetFormat = "docx" }, check);

        Assert.Equal(["notice.only_pictures_ocr", null], job.Files.Select(f => f.NoticeKey));
    }

    [Fact]
    public async Task A_check_that_fails_leaves_the_conversion_as_it_is()
    {
        using var dir = new TempDir();

        var job = await ConvertAsync([dir.File("scan.pdf")], new Preset { TargetFormat = "docx" },
            new PictureCheck(true, "pdf") { Failure = new InvalidDataException("damaged") });

        Assert.Equal(FileState.Done, job.Files[0].State);
        Assert.Single(job.Outputs);
        Assert.Null(job.Files[0].NoticeKey);
    }

    /// <summary>
    /// Cancel while the file is looked into, also when the check had its answer already: nothing has been written yet,
    /// so not even a file to be overwritten is touched.
    /// </summary>
    [Theory]
    [InlineData("docx")]
    [InlineData("txt")]
    public async Task Cancelling_during_the_check_cancels_the_file_and_leaves_an_existing_one_alone(string target)
    {
        using var dir = new TempDir();
        var scan = dir.File("scan.pdf");
        var existing = dir.File("scan." + target);
        var before = await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken);
        ConversionJob job = null!;
        var engine = new FakeConverter("engine", [.. Engine.Edges]) { FailureTo = ("txt", new ConversionRefusedException("error.no_text")) };
        await using var queue = new JobQueue(new ConverterCatalog([engine, new PictureCheck(true, "pdf") { During = () => job.Cancel() }]));
        job = new ConversionJob([scan], new Preset { TargetFormat = target, Output = { Conflict = ConflictPolicy.Overwrite } }, "Test");

        await queue.RunAsync(job);

        Assert.Equal(FileState.Cancelled, job.Files[0].State);
        Assert.Null(job.Files[0].NoticeKey);
        Assert.Null(job.Files[0].ErrorKey);
        Assert.Empty(job.Outputs);
        Assert.Equal(before, await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));
    }
}
