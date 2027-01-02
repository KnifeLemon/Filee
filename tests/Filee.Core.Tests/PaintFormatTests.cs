// Microsoft Paint layered projects (.paint, #2191): read and written as pictures, they open the images donut, which
// existing libraries learn without taking a donut of the user's own, and their grade is general in the images field.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class PaintFormatTests
{
    [Theory]
    [InlineData("drawing.paint")]
    [InlineData("DRAWING.PAINT")]
    public void A_paint_file_uses_the_image_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("paint"), FormatRegistry.Detect(file));
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void Microsoft_Paint_is_a_general_read_write_image()
    {
        var format = FormatRegistry.Get("paint")!;
        Assert.Equal("Microsoft Paint (PAINT)", format.DisplayName);
        Assert.Equal(FormatCategory.Image, format.Category);
        Assert.Equal("paint", format.PrimaryExtension);
        Assert.True(format.Writable);
        Assert.True(format.Readable);
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["image"], FormatFields.Of(format).Select(field => field.Id));
        Assert.True(FormatFields.IsShown("paint", new HashSet<string>()));
        Assert.True(FormatFields.IsShown("paint", new HashSet<string> { "design", "game", "legacy" }));
    }

    [Fact]
    public void Shared_preset_for_paint_requires_the_next_release()
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["paint"]);
        var bundle = new PresetBundle
        {
            SettingsSchema = SharedPresetVersions.Schemas[0].Schema,
            Presets = [new Preset { Id = "to-paint", Name = "PAINT", TargetFormat = "paint" }],
            Profiles = [new ToolbarProfile { Id = "d", Name = "D", Extensions = ["paint"], PresetIds = ["to-paint"], BackPresetIds = [] }],
        };
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Of(bundle, new Version(SharedPresetVersions.First)));
    }

    [Fact]
    public void Version_167_libraries_learn_paint_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.Remove("paint");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("paint", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));

        images.Extensions.Remove("paint");
        profiles.Insert(0, new ToolbarProfile { Id = "my-art", Name = "Art", Extensions = ["PAINT"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("paint", images.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-art", ProfileSelector.Select(profiles, ["drawing.paint"])?.Id);
    }

    [Fact]
    public void Saved_libraries_at_schema_167_learn_paint_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e.Equals("paint", StringComparison.OrdinalIgnoreCase));
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var images = upgraded.Profiles.Single(p => p.Id == "images").Extensions;
        Assert.Contains("paint", images);
        Assert.True(AppSettings.CurrentSchemaVersion >= 168);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        images.RemoveAll(e => e.Equals("paint", StringComparison.OrdinalIgnoreCase));
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("paint", reloaded.Profiles.Single(p => p.Id == "images").Extensions);
    }
}
