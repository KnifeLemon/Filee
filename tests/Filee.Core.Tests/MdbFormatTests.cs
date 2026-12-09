// Microsoft Access Jet 4 databases (.mdb, #1467): read-only specialist data format (developer field) on the data
// donut, learned by existing libraries on schema 121 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class MdbFormatTests
{
    [Theory]
    [InlineData("shop.mdb")]
    [InlineData("ARCHIVE.MDB")]
    public void Access_databases_are_read_only_specialist_data_files(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("mdb", FormatCategory.Data, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["developer"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("data", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_mdb_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var data = profiles.Single(p => p.Id == "data");
        data.Extensions.Remove("mdb");

        Assert.True(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.Contains("mdb", data.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));

        data.Extensions.Remove("mdb");
        profiles.Insert(0, new ToolbarProfile { Id = "my-db", Name = "Databases", Extensions = ["MDB"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(120, presets, profiles));
        Assert.DoesNotContain("mdb", data.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-db", ProfileSelector.Select(profiles, ["shop.mdb"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_mdb_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 120;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("mdb");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var data = upgraded.Profiles.Single(p => p.Id == "data").Extensions;
        Assert.Contains("mdb", data);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        data.Remove("mdb");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("mdb", reloaded.Profiles.Single(p => p.Id == "data").Extensions);
    }
}
