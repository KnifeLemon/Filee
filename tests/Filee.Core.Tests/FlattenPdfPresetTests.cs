// "Flatten PDF" (#2140): a built-in PDF → PDF preset drawing annotations and form fields into the pages, brought to
// existing libraries by settings schema 120 on no donut.

using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class FlattenPdfPresetTests
{
    [Fact]
    public void The_built_in_preset_flattens_a_pdf_into_a_pdf()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.FlattenPdfId);

        Assert.Equal("preset.flatten_pdf", preset.NameKey);
        Assert.Equal("pdf", preset.TargetFormat);
        Assert.True(preset.Pdf.Flatten);
        Assert.Equal("{name}_flat", preset.Output.FileNamePattern);
        Assert.False(new Preset().Pdf.Flatten);
    }

    [Fact]
    public void Version_119_libraries_get_the_preset_after_clean_scan_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id == BuiltInData.FlattenPdfId);

        Assert.True(SettingsMigrations.ApplyToLibrary(119, presets, profiles));

        Assert.Equal(presets.FindIndex(p => p.Id == "clean-scan") + 1, presets.FindIndex(p => p.Id == BuiltInData.FlattenPdfId));
        Assert.DoesNotContain(profiles, p => p.PresetIds.Contains(BuiltInData.FlattenPdfId) || p.BackPresetIds?.Contains(BuiltInData.FlattenPdfId) == true);

        // A library at the current version is left alone, so a preset the user deleted doesn't come back.
        presets.RemoveAll(p => p.Id == BuiltInData.FlattenPdfId);
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.DoesNotContain(presets, p => p.Id == BuiltInData.FlattenPdfId);
    }

    [Fact]
    public void An_older_settings_file_has_it_off()
    {
        var preset = System.Text.Json.JsonSerializer.Deserialize("""[{"id":"x","targetFormat":"pdf","pdf":{}}]""", FileeJsonContext.Default.ListPreset)!.Single();

        Assert.False(preset.Pdf.Flatten);
    }
}
