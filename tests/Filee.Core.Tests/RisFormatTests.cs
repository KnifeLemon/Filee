// RIS references (.ris, #2386): a read-only specialist data format (writing and science fields) on the data donut,
// learned by existing libraries on schema 157 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class RisFormatTests
{
    [Theory]
    [InlineData("library.ris")]
    [InlineData("ARCHIVE.RIS")]
    public void Ris_references_are_read_only_specialist_data_files(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("ris", FormatCategory.Data, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["writing", "science"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("data", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_ris_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var data = profiles.Single(p => p.Id == "data");
        data.Extensions.Remove("ris");

        Assert.True(SettingsMigrations.ApplyToLibrary(155, presets, profiles));
        Assert.Contains("ris", data.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(155, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(157, presets, profiles));

        data.Extensions.Remove("ris");
        profiles.Insert(0, new ToolbarProfile { Id = "my-papers", Name = "Papers", Extensions = ["RIS"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(155, presets, profiles));
        Assert.DoesNotContain("ris", data.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-papers", ProfileSelector.Select(profiles, ["thesis.ris"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_ris_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 155;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("ris");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var data = upgraded.Profiles.Single(p => p.Id == "data").Extensions;
        Assert.Contains("ris", data);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        data.Remove("ris");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("ris", reloaded.Profiles.Single(p => p.Id == "data").Extensions);
    }
}
