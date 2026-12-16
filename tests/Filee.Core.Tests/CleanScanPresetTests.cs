// "Clean scan" (#1512): a built-in PDF preset merging photos of pages like "Merge PDF", brought to existing libraries
// by settings schema 116 on no donut. With "Recognize text" the page is cleaned before Tesseract reads it, and without
// Tesseract the PDF is still made, with a notice.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class CleanScanPresetTests
{
    private static readonly ConversionEdge[] OcrEdges = [new("png", "pdf", Ocr: true), new("jpg", "pdf", Ocr: true)];

    private static string Steps(Route? route) => string.Join(", ", route!.Steps.Select(s => $"{s.Converter.Id}:{s.From}→{s.To}"));

    private static Preset Scan(bool ocr = false, CleanScanMode mode = CleanScanMode.Grey) =>
        new() { TargetFormat = "pdf", Image = { CleanScan = mode }, Pdf = { Ocr = ocr } };

    [Fact]
    public void The_built_in_preset_merges_grey_pages_at_a4_200_dpi_as_jpeg_80()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "clean-scan");

        Assert.Equal("preset.clean_scan", preset.NameKey);
        Assert.Equal("pdf", preset.TargetFormat);
        Assert.True(preset.Pdf.MergeIntoSingle);
        Assert.False(preset.Pdf.Ocr);
        Assert.Equal(CleanScanMode.Grey, preset.Image.CleanScan);
        Assert.Equal(ResizeMode.LongEdge, preset.Image.Resize);
        Assert.Equal(2339, preset.Image.LongEdge);
        Assert.Equal(80, preset.Image.Quality);
        Assert.Equal(200, preset.Image.Dpi);
        Assert.Equal(PdfPageSize.A4, preset.Pdf.PageSize);
        Assert.Equal("{name}_scan", preset.Output.FileNamePattern);
        Assert.True(preset.Image.EditsPicture);
    }

    [Fact]
    public void Version_115_libraries_get_the_preset_after_pdf_a_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id == "clean-scan");

        Assert.True(SettingsMigrations.ApplyToLibrary(115, presets, profiles));

        Assert.Equal(presets.FindIndex(p => p.Id == BuiltInData.PdfAId) + 1, presets.FindIndex(p => p.Id == "clean-scan"));
        Assert.DoesNotContain(profiles, p => p.PresetIds.Contains("clean-scan") || p.BackPresetIds?.Contains("clean-scan") == true);

        // A library at the current version is left alone, so a preset the user deleted doesn't come back.
        presets.RemoveAll(p => p.Id == "clean-scan");
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.DoesNotContain(presets, p => p.Id == "clean-scan");
    }

    [Fact]
    public void An_unknown_mode_reads_as_off_and_an_older_file_has_none()
    {
        static Preset Read(string json) => System.Text.Json.JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset)!.Single();
        var written = System.Text.Json.JsonSerializer.Serialize(new List<Preset> { Scan(mode: CleanScanMode.BlackAndWhite) }, FileeJsonContext.Default.ListPreset);

        Assert.Equal(CleanScanMode.BlackAndWhite, Read(written).Image.CleanScan);
        Assert.Equal(CleanScanMode.Off, Read("""[{"id":"x","targetFormat":"pdf","image":{"cleanScan":"Sepia"}}]""").Image.CleanScan);
        Assert.Equal(CleanScanMode.Off, Read("""[{"id":"x","targetFormat":"pdf","image":{}}]""").Image.CleanScan);
    }

    [Fact]
    public void With_ocr_the_page_is_cleaned_into_a_picture_before_tesseract_reads_it()
    {
        var planner = new RoutePlanner([
            new FakeConverter("tesseract", OcrEdges),
            new FakeConverter("magick", new ConversionEdge("jpg", "jpg"), new ConversionEdge("heic", "png"), new ConversionEdge("heic", "jpg"),
                new ConversionEdge("jpg", "png")),
        ]);

        Assert.Equal("magick:jpg→jpg, tesseract:jpg→pdf", Steps(planner.Plan("jpg", "pdf", ocr: true, ocrThrough: "jpg")));
        Assert.Equal("magick:jpg→png, tesseract:png→pdf", Steps(planner.Plan("jpg", "pdf", ocr: true, ocrThrough: "png")));
        Assert.Equal("magick:heic→jpg, tesseract:jpg→pdf", Steps(planner.Plan("heic", "pdf", ocr: true, ocrThrough: "jpg")));
        Assert.Equal("tesseract:jpg→pdf", Steps(planner.Plan("jpg", "pdf", ocr: true))); // as before without it
    }

    [Theory]
    [InlineData(CleanScanMode.Grey, "jpg")]
    [InlineData(CleanScanMode.BlackAndWhite, "png")]
    public async Task A_job_with_ocr_cleans_the_page_then_recognizes_it(CleanScanMode mode, string picture)
    {
        using var dir = new TempDir();
        var tesseract = new FakeRecorder("tesseract", OcrEdges);
        var magick = new FakeRecorder("magick", new ConversionEdge("jpg", "jpg"), new ConversionEdge("jpg", "png"), new ConversionEdge("jpg", "pdf"));
        await using var queue = new JobQueue(new ConverterCatalog([tesseract, magick]));

        var job = new ConversionJob([dir.File("page.jpg")], Scan(ocr: true, mode), "Test");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([("jpg", picture, false)], magick.Steps);
        Assert.Equal([(picture, "pdf", false)], tesseract.Steps);
        Assert.Null(job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task Without_tesseract_the_pdf_is_still_made_with_a_notice()
    {
        using var dir = new TempDir();
        var magick = new FakeRecorder("magick", new ConversionEdge("jpg", "jpg"), new ConversionEdge("jpg", "pdf"));
        await using var queue = new JobQueue(new ConverterCatalog([magick]));

        var job = new ConversionJob([dir.File("page.jpg")], Scan(ocr: true), "Test");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([("jpg", "pdf", false)], magick.Steps);
        Assert.Equal("notice.scan_without_text", job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task An_ocr_preset_without_clean_scan_still_has_no_route_without_tesseract()
    {
        using var dir = new TempDir();
        var magick = new FakeRecorder("magick", new ConversionEdge("jpg", "pdf"));
        await using var queue = new JobQueue(new ConverterCatalog([magick]));

        var job = new ConversionJob([dir.File("page.jpg")], Scan(ocr: true, CleanScanMode.Off), "Test");
        await queue.RunAsync(job);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(magick.Steps);
    }
}
