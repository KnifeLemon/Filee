// "Clean up PDF" (#2091): a built-in PDF → PDF preset taking out what isn't drawn on the pages, brought to existing
// libraries by settings schema 148 on no donut. The answer about signed PDFs is never saved with it.

using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class CleanUpPdfPresetTests
{
    [Fact]
    public void The_built_in_preset_cleans_up_a_pdf_into_a_pdf()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CleanUpPdfId);

        Assert.Equal("preset.clean_up_pdf", preset.NameKey);
        Assert.Equal("pdf", preset.TargetFormat);
        Assert.True(preset.Pdf.CleanUp);
        Assert.True(preset.Pdf.FinishesPdf); // cleaned in the finishing, whichever engine wrote the PDF
        Assert.False(preset.Pdf.RemoveSignatures);
        Assert.Equal("{name}_clean", preset.Output.FileNamePattern);
        Assert.False(new Preset().Pdf.CleanUp);
    }

    [Fact]
    public void Version_147_libraries_get_the_preset_after_rasterize_pdf_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id == BuiltInData.CleanUpPdfId);

        Assert.True(SettingsMigrations.ApplyToLibrary(147, presets, profiles));

        Assert.Equal(presets.FindIndex(p => p.Id == BuiltInData.RasterizePdfId) + 1, presets.FindIndex(p => p.Id == BuiltInData.CleanUpPdfId));
        Assert.DoesNotContain(profiles, p => p.PresetIds.Contains(BuiltInData.CleanUpPdfId) || p.BackPresetIds?.Contains(BuiltInData.CleanUpPdfId) == true);

        // A library at the current version is left alone, so a preset the user deleted doesn't come back.
        presets.RemoveAll(p => p.Id == BuiltInData.CleanUpPdfId);
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.DoesNotContain(presets, p => p.Id == BuiltInData.CleanUpPdfId);
    }

    [Fact]
    public void An_older_settings_file_has_it_off()
    {
        var preset = System.Text.Json.JsonSerializer.Deserialize("""[{"id":"x","targetFormat":"pdf","pdf":{}}]""", FileeJsonContext.Default.ListPreset)!.Single();

        Assert.False(preset.Pdf.CleanUp);
    }

    [Fact]
    public void Signed_pdfs_are_asked_about_and_the_answer_is_for_this_conversion_only()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CleanUpPdfId);
        Assert.True(AskedSignatures.Asks(preset));
        Assert.False(AskedSignatures.Asks(BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.FlattenPdfId)));

        var agreed = AskedSignatures.Agreed(preset);

        Assert.True(agreed.Pdf.RemoveSignatures);
        Assert.False(preset.Pdf.RemoveSignatures); // the saved preset is left alone
        var json = System.Text.Json.JsonSerializer.Serialize(new List<Preset> { agreed }, FileeJsonContext.Default.ListPreset);
        Assert.DoesNotContain("removeSignatures", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"cleanUp\":true", json.Replace(" ", ""));
    }
}
