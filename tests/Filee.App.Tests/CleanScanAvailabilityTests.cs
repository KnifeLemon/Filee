// Clean scan (#1512): into a PDF it cleans photos only, so it isn't offered for a PDF or a document, which it would
// only merge or convert as they are.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using FakeConverter = Filee.App.Tests.PresetAvailabilityTests.FakeConverter;

namespace Filee.App.Tests;

public class CleanScanAvailabilityTests
{
    [AvaloniaFact]
    public void Clean_scan_is_offered_for_photos_and_not_for_pdfs_or_documents()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "clean-scan");
        var catalog = new ConverterCatalog([
            new FakeConverter("magick", ("jpg", "pdf"), ("heic", "pdf")),
            new FakeConverter("pdfsharp", ("pdf", "pdf")),
            new FakeConverter("ooxml", ("docx", "pdf")),
        ]);
        var availability = new PresetAvailability(catalog, loc, []);
        var (jpg, heic, pdf, docx) = (FormatRegistry.Get("jpg"), FormatRegistry.Get("heic"), FormatRegistry.Get("pdf"), FormatRegistry.Get("docx"));

        Assert.Null(availability.Check(preset, [jpg]));
        Assert.Null(availability.Check(preset, [heic]));
        Assert.Null(availability.Check(preset, [pdf, jpg]));
        Assert.Equal(loc["error.no_route"], availability.Check(preset, [pdf]));
        Assert.Equal(loc["error.no_route"], availability.Check(preset, [docx]));
        Assert.Equal([jpg], availability.UsableFormats(preset, [pdf, jpg, docx]));
        Assert.Null(availability.Check(new Preset { TargetFormat = "pdf", Pdf = { MergeIntoSingle = true } }, [pdf])); // Merge PDF as before
    }
}
