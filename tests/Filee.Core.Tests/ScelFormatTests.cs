// Sogou Pinyin cell dictionaries (.scel, #2211): a read-only specialist data format (writing field) on the data donut,
// learned by existing libraries on schema 122 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ScelFormatTests
{
    [Theory]
    [InlineData("词库.scel")]
    [InlineData("ARCHIVE.SCEL")]
    public void Sogou_dictionaries_are_read_only_specialist_data_files(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("scel", FormatCategory.Data, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["writing"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("data", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_scel_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var data = profiles.Single(p => p.Id == "data");
        data.Extensions.Remove("scel");

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Contains("scel", data.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));

        data.Extensions.Remove("scel");
        profiles.Insert(0, new ToolbarProfile { Id = "my-input", Name = "Input methods", Extensions = ["SCEL"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("scel", data.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-input", ProfileSelector.Select(profiles, ["words.scel"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_scel_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 121;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("scel");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var data = upgraded.Profiles.Single(p => p.Id == "data").Extensions;
        Assert.Contains("scel", data);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        data.Remove("scel");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("scel", reloaded.Profiles.Single(p => p.Id == "data").Extensions);
    }
}
