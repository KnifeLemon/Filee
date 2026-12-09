// CALS Type 1 raster drawings (.cal, .cals, #2175): read-only legacy image format in the legacy and cad fields,
// opening the images donut, learned by existing libraries on schema 122 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class CalsFormatTests
{
    [Theory]
    [InlineData("drawing.cal")]
    [InlineData("BLUEPRINT.CAL")]
    [InlineData("sheet01.cals")]
    [InlineData("SHEET02.CALS")]
    public void Cals_files_are_read_only_legacy_images_in_legacy_and_cad(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("cal", "CALS raster", FormatCategory.Image, false), (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Legacy, FormatFields.GradeOf(format));
        Assert.Equal(["legacy", "cad"], FormatFields.Of(format).Select(f => f.Id));
        Assert.True(FormatFields.IsShown("cal", new HashSet<string> { "legacy" }));
        Assert.True(FormatFields.IsShown("cal", new HashSet<string> { "cad" }));
        Assert.False(FormatFields.IsShown("cal", new HashSet<string> { "legacy", "cad" }));
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_cal_and_cals_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.RemoveAll(e => e is "cal" or "cals");

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Contains("cal", images.Extensions);
        Assert.Contains("cals", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));

        images.Extensions.RemoveAll(e => e is "cal" or "cals");
        profiles.Insert(0, new ToolbarProfile { Id = "my-scans", Name = "Scans", Extensions = ["CAL"] });
        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("cal", images.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("cals", images.Extensions);
        Assert.Equal("my-scans", ProfileSelector.Select(profiles, ["drawing.cal"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_cal_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 121;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e is "cal" or "cals");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var images = upgraded.Profiles.Single(p => p.Id == "images").Extensions;
        Assert.Contains("cal", images);
        Assert.Contains("cals", images);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        images.RemoveAll(e => e is "cal" or "cals");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        var reloadedImages = reloaded.Profiles.Single(p => p.Id == "images").Extensions;
        Assert.DoesNotContain("cal", reloadedImages);
        Assert.DoesNotContain("cals", reloadedImages);
    }

    [Theory]
    [InlineData("cal")]
    [InlineData("cals")]
    public void Shared_preset_using_cal_extension_requires_next_version(string extension)
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["cal"]);
        var bundle = new PresetBundle
        {
            SettingsSchema = SharedPresetVersions.Schemas[0].Schema,
            Presets = [new Preset { Id = "to-pdf", Name = "PDF", TargetFormat = "pdf" }],
            Profiles = [new ToolbarProfile { Id = "d", Name = "D", Extensions = [extension], PresetIds = ["to-pdf"], BackPresetIds = [] }],
        };
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Of(bundle, new Version(SharedPresetVersions.First)));
    }
}
