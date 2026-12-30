// COLLADA input (#2639) belongs to the 3D models donut unless the user has already given it another one.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ColladaFormatTests
{
    [Fact]
    public void SketchUp_exports_open_as_read_only_3d_models()
    {
        var format = Assert.IsType<FileFormat>(FormatRegistry.Detect("house.DAE"));
        Assert.Equal("dae", format.Id);
        Assert.Equal(FormatCategory.Model3D, format.Category);
        Assert.False(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal("models", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["house.dae"])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_dae_once_and_keep_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var models = profiles.Single(p => p.Id == "models");
        models.Extensions.Remove("dae");
        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("dae", models.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        models.Extensions.Remove("dae");
        profiles.Insert(0, new ToolbarProfile { Id = "custom", Extensions = ["DAE"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("dae", models.Extensions);
    }
}
