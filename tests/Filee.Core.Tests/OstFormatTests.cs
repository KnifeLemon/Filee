// Outlook offline cache files (.ost, #2594): read-only general document format on the documents donut, learned by existing
// libraries on schema 168 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class OstFormatTests
{
    [Theory]
    [InlineData("cache.ost")]
    [InlineData("MAILBOX.OST")]
    public void Outlook_offline_caches_are_read_only_general_documents(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("ost", FormatCategory.Document, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["document"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Ost_joins_the_shared_preset_version_table()
    {
        Assert.Equal("2.9.0", SharedPresetVersions.Next);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["ost"]);
    }

    [Fact]
    public void Existing_libraries_learn_ost_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.Remove("ost");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("ost", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));

        office.Extensions.Remove("ost");
        profiles.Insert(0, new ToolbarProfile { Id = "my-mail", Name = "Mail", Extensions = ["OST"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("ost", office.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-mail", ProfileSelector.Select(profiles, ["cache.ost"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_ost_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("ost");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var office = upgraded.Profiles.Single(p => p.Id == "office").Extensions;
        Assert.Contains("ost", office);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        office.Remove("ost");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("ost", reloaded.Profiles.Single(p => p.Id == "office").Extensions);
    }
}
