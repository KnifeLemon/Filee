// Kiwix ZIM archives (.zim, #1902): read-only specialist e-book format learned by existing libraries on schema 168
// without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ZimFormatTests
{
    [Theory]
    [InlineData("wikipedia.zim")]
    [InlineData("WIKIPEDIA.ZIM")]
    public void Zim_files_are_read_only_specialist_ebooks(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("zim", "Kiwix ZIM", FormatCategory.Ebook, false),
            (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["writing", "developer"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("ebooks", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_zim_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var ebooks = profiles.Single(p => p.Id == "ebooks");
        ebooks.Extensions.Remove("zim");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("zim", ebooks.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));

        ebooks.Extensions.Remove("zim");
        profiles.Insert(0, new ToolbarProfile { Id = "my-offline", Name = "Offline", Extensions = ["ZIM"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("zim", ebooks.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-offline", ProfileSelector.Select(profiles, ["offline.zim"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_zim_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("zim");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var ebooks = upgraded.Profiles.Single(p => p.Id == "ebooks").Extensions;
        Assert.Contains("zim", ebooks);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        ebooks.Remove("zim");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("zim", reloaded.Profiles.Single(p => p.Id == "ebooks").Extensions);
    }

    [Fact]
    public void Shared_preset_using_zim_extension_requires_its_version()
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["zim"]);
        var bundle = new PresetBundle
        {
            SettingsSchema = SharedPresetVersions.Schemas[0].Schema,
            Presets = [new Preset { Id = "to-pdf", Name = "PDF", TargetFormat = "pdf" }],
            Profiles = [new ToolbarProfile { Id = "d", Name = "D", Extensions = ["zim"], PresetIds = ["to-pdf"], BackPresetIds = [] }],
        };
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Of(bundle, new Version(SharedPresetVersions.First)));
    }
}
