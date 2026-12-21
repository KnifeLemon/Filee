// OCR route mechanism (issue #288), kept as data in Juanvert: OCR edges start a route only when asked for, and the
// route goes on from the searchable PDF. No preset asks any more (Preset.RecognizesTextOf is always false), so a
// job with Pdf.Ocr set converts ordinarily.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class OcrRouteTests
{
    private static readonly ConversionEdge[] OcrEdges =
        [new("png", "pdf", Ocr: true), new("jpg", "pdf", Ocr: true), new("pdf", "pdf", Ocr: true)];

    private static string Steps(Route? route) => string.Join(", ", route!.Steps.Select(s => $"{s.Converter.Id}:{s.From}→{s.To}"));

    private static RoutePlanner Planner() => new([
        new FakeConverter("tesseract", OcrEdges),
        new FakeConverter("magick", new ConversionEdge("heic", "png"), new ConversionEdge("png", "pdf"), new ConversionEdge("jpg", "pdf")),
        new FakeConverter("docx", new ConversionEdge("pdf", "docx")),
        new FakeConverter("text", new ConversionEdge("pdf", "txt")),
    ]);

    [Fact]
    public void Ocr_edges_are_never_part_of_an_ordinary_route()
    {
        var planner = Planner();

        Assert.Equal("magick:png→pdf", Steps(planner.Plan("png", "pdf")));
        Assert.Null(planner.Plan("pdf", "pdf")); // no ordinary PDF → PDF edge here
    }

    [Fact]
    public void Asking_for_ocr_starts_with_tesseract_and_goes_on_from_its_pdf()
    {
        var planner = Planner();

        Assert.Equal("tesseract:jpg→pdf", Steps(planner.Plan("jpg", "pdf", ocr: true)));
        Assert.Equal("tesseract:pdf→pdf, docx:pdf→docx", Steps(planner.Plan("pdf", "docx", ocr: true)));
        Assert.Equal("tesseract:png→pdf, text:pdf→txt", Steps(planner.Plan("png", "txt", ocr: true)));
        // A picture Tesseract can't open becomes a PNG first.
        Assert.Equal("magick:heic→png, tesseract:png→pdf, docx:pdf→docx", Steps(planner.Plan("heic", "docx", ocr: true)));
    }

    [Fact]
    public void Without_tesseract_there_is_no_ocr_route()
    {
        var planner = new RoutePlanner([new FakeConverter("magick", new ConversionEdge("png", "pdf"))]);

        Assert.Null(planner.Plan("png", "pdf", ocr: true));
        Assert.False(planner.CanConvert("png", "pdf", ocr: true));
    }

    [Fact]
    public void No_preset_recognizes_text_in_juanvert()
    {
        // The OCR engines are gone; Pdf.Ocr stays as data (the "searchable PDF" preset), but nothing asks for it.
        var preset = new Preset { TargetFormat = "docx", Pdf = { Ocr = true } };

        Assert.False(preset.RecognizesTextOf("pdf"));
        Assert.False(preset.RecognizesTextOf("jpg"));
        Assert.False(new Preset { TargetFormat = "pdf", Pdf = { Ocr = true } }.RecognizesTextOf("pdf"));
    }

    [Fact]
    public async Task A_job_with_ocr_set_converts_ordinarily()
    {
        using var dir = new TempDir();
        var scan = dir.File("scan.jpg");
        var tesseract = new FakeRecorder("tesseract", OcrEdges);
        var writer = new FakeRecorder("docx", new ConversionEdge("pdf", "docx"));
        var magick = new FakeRecorder("magick", new ConversionEdge("jpg", "pdf"));
        await using var queue = new JobQueue(new ConverterCatalog([tesseract, writer, magick]));

        var job = new ConversionJob([scan], new Preset { TargetFormat = "docx", Pdf = { Ocr = true } }, "Test");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(tesseract.Steps);
        Assert.Equal(new List<(string, string)> { ("jpg", "pdf") }, magick.Steps);
        Assert.Equal(new List<(string, string)> { ("pdf", "docx") }, writer.Steps);
    }

    [Fact]
    public async Task Pdfs_merged_into_one_are_not_recognized_first()
    {
        using var dir = new TempDir();
        var a = dir.File("a.pdf");
        var b = dir.File("b.jpg");
        var tesseract = new FakeRecorder("tesseract", OcrEdges);
        var magick = new FakeRecorder("magick", new ConversionEdge("jpg", "pdf"));
        var merger = new FakeMerger();
        await using var queue = new JobQueue(new ConverterCatalog([tesseract, magick]), merger);

        var job = new ConversionJob([a, b], new Preset { TargetFormat = "pdf", Pdf = { Ocr = true, MergeIntoSingle = true } }, "Test");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(tesseract.Steps);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Source_bookmarks_keep_original_names(bool normalizePaper)
    {
        using var dir = new TempDir();
        var pdf = dir.File("scan.pdf");
        var image = dir.File("photo.jpg");
        var tesseract = new FakeRecorder("tesseract", OcrEdges);
        var magick = new FakeRecorder("magick", new ConversionEdge("jpg", "pdf"));
        var merger = new FakeMerger();
        await using var queue = new JobQueue(new ConverterCatalog([tesseract, magick]), merger);
        var job = new ConversionJob([pdf, image], new Preset
        {
            TargetFormat = "pdf",
            Pdf =
            {
                Ocr = true, MergeIntoSingle = true, SourceBookmarks = true, NormalizeMergePaper = normalizePaper,
                MergePaper = PdfSheetPaper.Letter, MergeOrientation = PdfSheetOrientation.Portrait
            },
            Output = { FileNamePattern = "{name}_merged" }
        }, "Test");

        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(tesseract.Steps);
        Assert.True(merger.SourceBookmarks);
        Assert.Equal(normalizePaper ? new PdfMergePaper(PdfSheetPaper.Letter, PdfSheetOrientation.Portrait) : (PdfMergePaper?)null,
            merger.Paper);
        Assert.Equal(["scan.pdf", "photo.jpg"], merger.MergeInputs.Select(input => input.SourceName));
        Assert.Equal(["scan.pdf", "photo.pdf"], merger.MergeInputs.Select(input => Path.GetFileName(input.PdfPath)));
        Assert.NotEqual(pdf, merger.MergeInputs[0].PdfPath);
        Assert.NotEqual(image, merger.MergeInputs[1].PdfPath);
        Assert.All(merger.MergeInputs, input =>
            Assert.StartsWith(JobQueue.DefaultWorkRoot + Path.DirectorySeparatorChar, input.PdfPath));
    }

    [Fact]
    public void Blu_ray_sup_routes_to_srt_and_chains_through_subtitle_engine_without_pdf_ocr_flag()
    {
        var planner = new RoutePlanner([
            new FakeConverter("tesseract", [.. OcrEdges, new("sup", "srt"), new("sup", "txt", DirectOnly: true)]),
            new FakeConverter("subtitle",
                new ConversionEdge("srt", "ass"),
                new ConversionEdge("srt", "vtt"),
                new ConversionEdge("srt", "ttml"),
                new ConversionEdge("srt", "smi"),
                new ConversionEdge("srt", "lrc"),
                new ConversionEdge("srt", "sub"),
                new ConversionEdge("srt", "txt", DirectOnly: true)),
            new FakeConverter("docx", new ConversionEdge("txt", "docx")),
        ]);

        Assert.Equal("tesseract:sup→srt", Steps(planner.Plan("sup", "srt")));
        Assert.Equal("tesseract:sup→srt, subtitle:srt→ass", Steps(planner.Plan("sup", "ass")));
        Assert.Equal("tesseract:sup→srt, subtitle:srt→vtt", Steps(planner.Plan("sup", "vtt")));
        Assert.Equal("tesseract:sup→srt, subtitle:srt→ttml", Steps(planner.Plan("sup", "ttml")));
        Assert.Equal("tesseract:sup→srt, subtitle:srt→smi", Steps(planner.Plan("sup", "smi")));
        Assert.Equal("tesseract:sup→srt, subtitle:srt→lrc", Steps(planner.Plan("sup", "lrc")));
        Assert.Equal("tesseract:sup→srt, subtitle:srt→sub", Steps(planner.Plan("sup", "sub")));
        Assert.Equal("tesseract:sup→txt", Steps(planner.Plan("sup", "txt")));
        // DirectOnly on sup → txt prevents chaining subtitles into documents.
        Assert.Null(planner.Plan("sup", "docx"));
    }

    [Fact]
    public void A_dvd_image_routes_its_subtitles_to_srt_and_txt_only()
    {
        var planner = new RoutePlanner([
            new FakeConverter("tesseract", [.. OcrEdges, new("iso", "srt", Sources: ["iso"]), new("iso", "txt", DirectOnly: true)]),
            new FakeConverter("archive", new ConversionEdge("cue", "iso")),
            new FakeConverter("ffmpeg", new ConversionEdge("iso", "mkv", DirectOnly: true), new ConversionEdge("mkv", "srt")),
            new FakeConverter("subtitle", new ConversionEdge("srt", "ass"), new ConversionEdge("srt", "txt", DirectOnly: true)),
            new FakeConverter("docx", new ConversionEdge("txt", "docx")),
        ]);

        // The disc's own subtitles (pictures), never a text track out of a converted video.
        Assert.Equal("tesseract:iso→srt", Steps(planner.Plan("iso", "srt")));
        Assert.Equal("tesseract:iso→srt, subtitle:srt→ass", Steps(planner.Plan("iso", "ass")));
        Assert.Equal("tesseract:iso→txt", Steps(planner.Plan("iso", "txt")));
        Assert.Null(planner.Plan("iso", "docx"));
        // A BIN/CUE image still becomes an ISO, but not subtitles by way of one.
        Assert.Equal("archive:cue→iso", Steps(planner.Plan("cue", "iso")));
        Assert.Null(planner.Plan("cue", "srt"));
        Assert.Null(planner.Plan("cue", "ass"));
        Assert.Null(planner.Plan("cue", "txt"));
    }

    [Fact]
    public void A_dvd_folder_routes_its_subtitles_to_srt_and_txt_only()
    {
        // A DVD folder's IFO (#2192) reads its subtitles like a disc image (#2203).
        var planner = new RoutePlanner([
            new FakeConverter("tesseract", [.. OcrEdges, new("ifo", "srt", Sources: ["ifo"]), new("ifo", "txt", DirectOnly: true)]),
            new FakeConverter("ffmpeg", new ConversionEdge("ifo", "mkv", DirectOnly: true), new ConversionEdge("mkv", "srt")),
            new FakeConverter("subtitle", new ConversionEdge("srt", "ass"), new ConversionEdge("srt", "txt", DirectOnly: true)),
            new FakeConverter("docx", new ConversionEdge("txt", "docx")),
        ]);

        Assert.Equal("tesseract:ifo→srt", Steps(planner.Plan("ifo", "srt")));
        Assert.Equal("tesseract:ifo→srt, subtitle:srt→ass", Steps(planner.Plan("ifo", "ass")));
        Assert.Equal("tesseract:ifo→txt", Steps(planner.Plan("ifo", "txt")));
        Assert.Null(planner.Plan("ifo", "docx"));
    }

    [Fact]
    public void A_version_39_library_gets_searchable_pdf_after_compress_pdf()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id == "searchable-pdf");
        var profiles = BuiltInData.CreateProfiles();

        Assert.True(SettingsMigrations.ApplyToLibrary(39, presets, profiles));

        var ids = presets.Select(p => p.Id).ToList();
        Assert.Equal(ids.IndexOf("compress-pdf") + 1, ids.IndexOf("searchable-pdf"));
        Assert.True(presets.Single(p => p.Id == "searchable-pdf").Pdf.Ocr);
        Assert.False(SettingsMigrations.ApplyToLibrary(40, presets, profiles));
    }
}
