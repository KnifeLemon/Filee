// SVGA animations (.svga, #2215), read only by Filee's own reader: they open the images donut, belong to the Design
// and Developer fields, and existing libraries learn the extension on settings schema 168 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class SvgaFormatTests
{
    [Theory]
    [InlineData("banner.svga")]
    [InlineData("LOADING.SVGA")]
    public void An_svga_uses_the_image_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("svga"), FormatRegistry.Detect(file));
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void Svga_is_a_read_only_image_format_for_design_and_developer_work()
    {
        var format = FormatRegistry.Get("svga")!;
        Assert.Equal("SVGA", format.DisplayName);
        Assert.Equal(FormatCategory.Image, format.Category);
        Assert.False(format.Writable);
        Assert.True(format.Readable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["design", "developer"], FormatFields.Of(format).Select(field => field.Id));
        Assert.True(FormatFields.IsShown("svga", new HashSet<string> { "design" })); // developer still on
        Assert.True(FormatFields.IsShown("svga", new HashSet<string> { "developer" })); // design still on
        Assert.False(FormatFields.IsShown("svga", new HashSet<string> { "design", "developer" }));
    }

    [Fact]
    public void A_shared_preset_using_svga_needs_the_next_release()
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["svga"]);
        var bundle = new PresetBundle
        {
            SettingsSchema = SharedPresetVersions.Schemas[0].Schema,
            Presets = [new Preset { Id = "to-png", Name = "PNG", TargetFormat = "png" }],
            Profiles = [new ToolbarProfile { Id = "d", Name = "D", Extensions = ["svga"], PresetIds = ["to-png"], BackPresetIds = [] }],
        };
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Of(bundle, new Version(SharedPresetVersions.First)));
    }

    [Fact]
    public void Version_168_libraries_learn_svga_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.Remove("svga");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("svga", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));

        images.Extensions.Remove("svga");
        profiles.Insert(0, new ToolbarProfile { Id = "my-animations", Extensions = ["SVGA"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("svga", images.Extensions); // the user's own donut has it
        Assert.Equal("my-animations", ProfileSelector.Select(profiles, ["banner.svga"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_svga_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        store.Profiles.Single(p => p.Id == "images").Extensions.Remove("svga");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        Assert.Contains("svga", upgraded.Profiles.Single(p => p.Id == "images").Extensions);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        upgraded.Profiles.Single(p => p.Id == "images").Extensions.Remove("svga");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("svga", reloaded.Profiles.Single(p => p.Id == "images").Extensions);
    }
}
