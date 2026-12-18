// Deluxe Paint pictures (.lbm, .ilbm, .iff, #2264), read only by Filee: legacy image format in the legacy and game
// fields, opening the images donut, learned by existing libraries on schema 142 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class IlbmFormatTests
{
    [Theory]
    [InlineData("castle.lbm")]
    [InlineData("TITLE.LBM")]
    [InlineData("sprite.ilbm")]
    [InlineData("AMIGA.ILBM")]
    [InlineData("backdrop.iff")]
    [InlineData("PICTURE.IFF")]
    public void An_ilbm_uses_the_image_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("ilbm"), FormatRegistry.Detect(file));
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void An_ilbm_is_a_read_only_legacy_and_game_format()
    {
        var ilbm = FormatRegistry.Get("ilbm");
        Assert.Equal("IFF ILBM (Deluxe Paint)", ilbm.DisplayName);
        Assert.Equal(FormatCategory.Image, ilbm.Category);
        Assert.False(ilbm.Writable);
        Assert.Equal(FormatGrade.Legacy, FormatFields.GradeOf(ilbm));
        Assert.Equal(["legacy", "game"], FormatFields.Of(ilbm).Select(f => f.Id));
        Assert.True(FormatFields.IsShown("ilbm", new HashSet<string> { "legacy" }));
        Assert.True(FormatFields.IsShown("ilbm", new HashSet<string> { "game" }));
        Assert.False(FormatFields.IsShown("ilbm", new HashSet<string> { "legacy", "game" }));
        Assert.True(FormatFields.IsShown("ilbm", new HashSet<string>()));
    }

    [Fact]
    public void Version_141_libraries_learn_lbm_ilbm_and_iff_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.RemoveAll(e => e is "lbm" or "ilbm" or "iff");

        Assert.True(SettingsMigrations.ApplyToLibrary(141, presets, profiles));
        Assert.Contains("lbm", images.Extensions);
        Assert.Contains("ilbm", images.Extensions);
        Assert.Contains("iff", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(141, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(142, presets, profiles));

        images.Extensions.RemoveAll(e => e is "lbm" or "ilbm" or "iff");
        profiles.Insert(0, new ToolbarProfile { Id = "my-amiga", Name = "Amiga", Extensions = ["LBM"] });
        Assert.True(SettingsMigrations.ApplyToLibrary(141, presets, profiles));
        Assert.DoesNotContain("lbm", images.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("ilbm", images.Extensions);
        Assert.Contains("iff", images.Extensions);
        Assert.Equal("my-amiga", ProfileSelector.Select(profiles, ["hero.lbm"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_ilbm_extensions_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 141;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e is "lbm" or "ilbm" or "iff");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var images = upgraded.Profiles.Single(p => p.Id == "images").Extensions;
        Assert.Contains("lbm", images);
        Assert.Contains("ilbm", images);
        Assert.Contains("iff", images);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        images.RemoveAll(e => e is "lbm" or "ilbm" or "iff");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        var reloadedImages = reloaded.Profiles.Single(p => p.Id == "images").Extensions;
        Assert.DoesNotContain("lbm", reloadedImages);
        Assert.DoesNotContain("ilbm", reloadedImages);
        Assert.DoesNotContain("iff", reloadedImages);
    }

    [Theory]
    [InlineData("lbm")]
    [InlineData("ilbm")]
    [InlineData("iff")]
    public void Shared_preset_using_ilbm_extension_requires_the_next_release(string extension)
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["ilbm"]);
        var bundle = new PresetBundle
        {
            SettingsSchema = SharedPresetVersions.Schemas[0].Schema,
            Presets = [new Preset { Id = "to-png", Name = "PNG", TargetFormat = "png" }],
            Profiles = [new ToolbarProfile { Id = "d", Name = "D", Extensions = [extension], PresetIds = ["to-png"], BackPresetIds = [] }],
        };
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Of(bundle, new Version(SharedPresetVersions.First)));
    }
}
