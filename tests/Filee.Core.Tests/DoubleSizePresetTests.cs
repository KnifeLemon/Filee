// "Double size" (#2143): the mirror of "Half size", enlarging a picture to 200% in its own format, brought to
// existing libraries by settings schema 120 on no donut.

using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class DoubleSizePresetTests
{
    [Fact]
    public void The_built_in_preset_enlarges_to_200_percent_in_the_source_format()
    {
        var presets = BuiltInData.CreatePresets();
        var preset = presets.Single(p => p.Id == "double-size");

        Assert.Equal("preset.double_size", preset.NameKey);
        Assert.Equal(BuiltInData.SameAsSource, preset.TargetFormat);
        Assert.Equal(ResizeMode.Percent, preset.Image.Resize);
        Assert.Equal(200, preset.Image.ResizePercent);
        Assert.Equal(ResizeFilter.Auto, preset.Image.ResizeFilter);
        Assert.Equal("{name}_200", preset.Output.FileNamePattern);
        Assert.True(preset.Image.EditsPicture);
        Assert.Equal(presets.FindIndex(p => p.Id == "half-size") + 1, presets.FindIndex(p => p.Id == "double-size"));
    }

    [Fact]
    public void A_new_library_has_double_size_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();

        Assert.Contains(presets, p => p.Id == "double-size");
        Assert.DoesNotContain(profiles, p => p.PresetIds.Contains("double-size") || p.BackPresetIds?.Contains("double-size") == true);
    }

    [Fact]
    public void Version_119_libraries_get_double_size_once_after_half_size_on_no_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.RemoveAll(p => p.Id == "double-size");

        Assert.True(SettingsMigrations.ApplyToLibrary(119, presets, profiles));

        Assert.Equal(presets.FindIndex(p => p.Id == "half-size") + 1, presets.FindIndex(p => p.Id == "double-size"));
        Assert.Single(presets, p => p.Id == "double-size");
        Assert.DoesNotContain(profiles, p => p.PresetIds.Contains("double-size") || p.BackPresetIds?.Contains("double-size") == true);

        // Already present: running the step again changes nothing and does not duplicate the preset.
        Assert.False(SettingsMigrations.ApplyToLibrary(119, presets, profiles));
        Assert.Single(presets, p => p.Id == "double-size");

        // A library at the current version is left alone, so a preset the user deleted doesn't come back.
        presets.RemoveAll(p => p.Id == "double-size");
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.DoesNotContain(presets, p => p.Id == "double-size");
    }

    [Fact]
    public void Saved_version_119_libraries_get_double_size_once_and_keep_deletions()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 119;
        store.Presets.RemoveAll(p => p.Id == "double-size");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        Assert.Single(upgraded.Presets, p => p.Id == "double-size");
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        upgraded.Presets.RemoveAll(p => p.Id == "double-size");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();

        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain(reloaded.Presets, p => p.Id == "double-size");
    }

    [Fact]
    public void Shared_preset_rules_accept_double_size()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "double-size").Clone();
        preset.Name = "Double size";
        preset.NameKey = null;
        var result = SharedBundleCheck.Check(GalleryFiles.Bundle(preset));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
    }
}
