// Hemera Photo-Object cutouts (.hpi, #2677), read only by Filee: legacy image format in the legacy, design and game
// fields, opening the images donut, learned by existing libraries on schema 168 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class HpiFormatTests
{
    [Theory]
    [InlineData("cutout.hpi")]
    [InlineData("CLIPART.HPI")]
    public void An_hpi_uses_the_image_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("hpi"), FormatRegistry.Detect(file));
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void An_hpi_is_a_read_only_legacy_design_and_game_format()
    {
        var hpi = FormatRegistry.Get("hpi")!;
        Assert.Equal("Hemera Photo-Object (HPI)", hpi.DisplayName);
        Assert.Equal(FormatCategory.Image, hpi.Category);
        Assert.False(hpi.Writable);
        Assert.Equal(FormatGrade.Legacy, FormatFields.GradeOf(hpi));
        Assert.Equal(["legacy", "design", "game"], FormatFields.Of(hpi).Select(f => f.Id));
        Assert.False(FormatFields.IsShown("hpi", new HashSet<string> { "legacy", "design", "game" }));
        Assert.True(FormatFields.IsShown("hpi", new HashSet<string> { "legacy", "design" }));
        Assert.True(FormatFields.IsShown("hpi", new HashSet<string> { "game" }));
        Assert.True(FormatFields.IsShown("hpi", new HashSet<string>()));
    }

    [Fact]
    public void A_shared_donut_for_hpi_needs_the_next_release() =>
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["hpi"]);

    [Fact]
    public void Version_167_libraries_learn_hpi_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.Remove("hpi");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("hpi", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));

        images.Extensions.Remove("hpi");
        profiles.Insert(0, new ToolbarProfile { Id = "my-cutouts", Name = "Cutouts", Extensions = ["HPI"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("hpi", images.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-cutouts", ProfileSelector.Select(profiles, ["hero.hpi"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_hpi_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e == "hpi");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var images = upgraded.Profiles.Single(p => p.Id == "images").Extensions;
        Assert.Contains("hpi", images);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        images.Remove("hpi");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("hpi", reloaded.Profiles.Single(p => p.Id == "images").Extensions);
    }

    [Fact]
    public void Shared_preset_using_hpi_extension_requires_the_next_release()
    {
        var bundle = new PresetBundle
        {
            SettingsSchema = SharedPresetVersions.Schemas[0].Schema,
            Presets = [new Preset { Id = "to-png", Name = "PNG", TargetFormat = "png" }],
            Profiles = [new ToolbarProfile { Id = "c", Name = "C", Extensions = ["hpi"], PresetIds = ["to-png"], BackPresetIds = [] }],
        };
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Of(bundle, new Version(SharedPresetVersions.First)));
    }
}
