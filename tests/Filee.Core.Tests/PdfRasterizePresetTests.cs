// "Rasterize PDF" (#2417) is a preset of its own next to "Flatten PDF": a new library gets it, and existing libraries
// learn it through the settings schema 147 migration like the other tools Filee ships.
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class PdfRasterizePresetTests
{
    [Fact]
    public void Rasterize_pdf_is_a_built_in_pdf_preset()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.RasterizePdfId);

        Assert.Equal("pdf", preset.TargetFormat);
        Assert.True(preset.Pdf.Rasterize);
        Assert.False(preset.Pdf.Flatten);
        Assert.Equal("{name}_raster", preset.Output.FileNamePattern);
    }

    [Fact]
    public void Version_146_libraries_learn_rasterize_pdf_like_a_new_library()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id == BuiltInData.RasterizePdfId);

        Assert.True(SettingsMigrations.ApplyToLibrary(146, presets, profiles));
        Assert.Contains(presets, p => p.Id == BuiltInData.RasterizePdfId);
        Assert.False(SettingsMigrations.ApplyToLibrary(146, presets, profiles));

    }
}
