// DPX (SMPTE 268M Digital Picture Exchange) format registration and field classification (#2057).

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class DpxFormatTests
{
    [Theory]
    [InlineData("frame.dpx")]
    [InlineData("SHOT_001.DPX")]
    public void Dpx_is_recognized_as_an_image_on_the_images_donut(string file)
    {
        var format = FormatRegistry.Detect(file);

        Assert.NotNull(format);
        Assert.Same(FormatRegistry.Get("dpx"), format);
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void Dpx_is_readable_writable_specialist_in_design_field()
    {
        var format = FormatRegistry.Get("dpx");

        Assert.Equal("DPX", format.DisplayName);
        Assert.Equal(FormatCategory.Image, format.Category);
        Assert.Equal("dpx", format.PrimaryExtension);
        Assert.True(format.Readable);
        Assert.True(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["design"], FormatFields.Of(format).Select(field => field.Id));
        Assert.False(FormatFields.IsShown("dpx", new HashSet<string> { "design" }));
        Assert.True(FormatFields.IsShown("dpx", new HashSet<string>()));
    }

    [Fact]
    public void Shared_preset_for_dpx_requires_the_next_release() =>
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["dpx"]);

    [Fact]
    public void Version_149_libraries_learn_dpx_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.Remove("dpx");

        Assert.True(SettingsMigrations.ApplyToLibrary(149, presets, profiles));
        Assert.Contains("dpx", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(149, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(150, presets, profiles));

        images.Extensions.Remove("dpx");
        profiles.Insert(0, new ToolbarProfile { Id = "my-vfx", Name = "VFX", Extensions = ["DPX"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(149, presets, profiles));
        Assert.DoesNotContain("dpx", images.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-vfx", ProfileSelector.Select(profiles, ["shot.dpx"])?.Id);
    }

    [Fact]
    public void Saved_libraries_at_schema_149_learn_dpx_and_preserve_custom_claims()
    {
        // A library saved at schema 149 without .dpx learns it on the images donut after Load().
        using (var dir = new TempDir())
        {
            var store = new UserDataStore(dir.Path);
            store.Load();
            store.Settings.SchemaVersion = 149;
            foreach (var profile in store.Profiles)
                profile.Extensions.RemoveAll(e => e.Equals("dpx", StringComparison.OrdinalIgnoreCase));
            store.SaveLibrary();
            store.SaveSettings();

            var upgraded = new UserDataStore(dir.Path);
            upgraded.Load();

            Assert.True(AppSettings.CurrentSchemaVersion >= 150);
            Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);
            var images = upgraded.Profiles.Single(p => p.Id == "images").Extensions;
            Assert.Contains("dpx", images);

            // Once migrated, removing .dpx is respected on subsequent loads.
            images.RemoveAll(e => e.Equals("dpx", StringComparison.OrdinalIgnoreCase));
            upgraded.SaveLibrary();
            upgraded.SaveSettings();

            var reloaded = new UserDataStore(dir.Path);
            reloaded.Load();
            Assert.DoesNotContain("dpx", reloaded.Profiles.Single(p => p.Id == "images").Extensions);
        }

        // A library saved at schema 149 where the user put .dpx on another donut keeps it there.
        using (var dir = new TempDir())
        {
            var store = new UserDataStore(dir.Path);
            store.Load();
            store.Settings.SchemaVersion = 149;
            foreach (var profile in store.Profiles)
                profile.Extensions.RemoveAll(e => e.Equals("dpx", StringComparison.OrdinalIgnoreCase));
            store.Profiles.Insert(0, new ToolbarProfile { Id = "my-vfx", Name = "VFX", Extensions = ["DPX"] });
            store.SaveLibrary();
            store.SaveSettings();

            var upgraded = new UserDataStore(dir.Path);
            upgraded.Load();

            Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);
            Assert.DoesNotContain("dpx", upgraded.Profiles.Single(p => p.Id == "images").Extensions, StringComparer.OrdinalIgnoreCase);
            Assert.Equal("my-vfx", ProfileSelector.Select(upgraded.Profiles, ["shot.dpx"])?.Id);
        }
    }
}
