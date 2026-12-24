// OpenRaster layered art (.ora, #2057), read only as its merged picture: it opens the images donut, which existing
// libraries learn without taking a donut of the user's own, and belongs to the Design & print field.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class OpenRasterFormatTests
{
    [Theory]
    [InlineData("poster.ora")]
    [InlineData("Poster.ORA")]
    public void An_openraster_file_uses_the_image_donut(string file)
    {
        Assert.Same(FormatRegistry.Get("ora"), FormatRegistry.Detect(file));
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void OpenRaster_is_a_read_only_specialist_image_for_design_work()
    {
        var format = FormatRegistry.Get("ora")!;
        Assert.Equal("OpenRaster", format.DisplayName);
        Assert.Equal(FormatCategory.Image, format.Category);
        Assert.Equal("ora", format.PrimaryExtension);
        Assert.False(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["design"], FormatFields.Of(format).Select(field => field.Id));
        Assert.False(FormatFields.IsShown("ora", new HashSet<string> { "design" }));
        Assert.True(FormatFields.IsShown("ora", new HashSet<string>()));
    }

    [Fact]
    public void Shared_preset_for_openraster_requires_the_next_release()
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["ora"]);
        var bundle = new PresetBundle
        {
            SettingsSchema = SharedPresetVersions.Schemas[0].Schema,
            Presets = [new Preset { Id = "to-png", Name = "PNG", TargetFormat = "png" }],
            Profiles = [new ToolbarProfile { Id = "d", Name = "D", Extensions = ["ora"], PresetIds = ["to-png"], BackPresetIds = [] }],
        };
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Of(bundle, new Version(SharedPresetVersions.First)));
    }

    [Fact]
    public void Version_149_libraries_learn_openraster_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.Remove("ora");

        Assert.True(SettingsMigrations.ApplyToLibrary(149, presets, profiles));
        Assert.Contains("ora", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(149, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));

        images.Extensions.Remove("ora");
        profiles.Insert(0, new ToolbarProfile { Id = "my-art", Name = "Art", Extensions = ["ORA"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(149, presets, profiles));
        Assert.DoesNotContain("ora", images.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-art", ProfileSelector.Select(profiles, ["poster.ora"])?.Id);
    }

    [Fact]
    public void Saved_libraries_at_schema_149_learn_openraster_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 149;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e.Equals("ora", StringComparison.OrdinalIgnoreCase));
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var images = upgraded.Profiles.Single(p => p.Id == "images").Extensions;
        Assert.Contains("ora", images);
        Assert.True(AppSettings.CurrentSchemaVersion >= 150);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        images.RemoveAll(e => e.Equals("ora", StringComparison.OrdinalIgnoreCase));
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("ora", reloaded.Profiles.Single(p => p.Id == "images").Extensions);
    }
}
