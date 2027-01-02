// Apple Wallet passes (.pkpass, #2418): read-only general document format on the office donut, learned by existing
// libraries on schema 168 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class PkPassFormatTests
{
    [Theory]
    [InlineData("ticket.pkpass")]
    [InlineData("BOARDING.PKPASS")]
    public void Wallet_passes_are_read_only_general_documents(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("pkpass", FormatCategory.Document, false), (format.Id, format.Category, format.Writable));
        Assert.Equal("Apple Wallet pass", format.DisplayName);
        Assert.Equal(["pkpass"], format.Extensions);
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(format));
        Assert.Equal(["document"], FormatFields.Of(format).Select(f => f.Id));
        Assert.True(FormatFields.IsShown("pkpass", new HashSet<string> { "cad", "model3d", "geo", "font", "game", "design", "science", "developer", "writing", "video-pro", "audio-pro", "legacy" }));
        Assert.Equal("office", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Shared_preset_for_a_pass_requires_the_next_release()
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["pkpass"]);
    }

    [Fact]
    public void Version_167_libraries_learn_pkpass_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var office = profiles.Single(p => p.Id == "office");
        office.Extensions.Remove("pkpass");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("pkpass", office.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));

        office.Extensions.Remove("pkpass");
        profiles.Insert(0, new ToolbarProfile { Id = "my-passes", Name = "Passes", Extensions = ["PKPASS"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("pkpass", office.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-passes", ProfileSelector.Select(profiles, ["ticket.pkpass"])?.Id);
    }

    [Fact]
    public void Saved_libraries_at_schema_167_learn_pkpass_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        foreach (var profile in store.Profiles)
            profile.Extensions.RemoveAll(e => e.Equals("pkpass", StringComparison.OrdinalIgnoreCase));
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        Assert.Contains("pkpass", upgraded.Profiles.Single(p => p.Id == "office").Extensions);
        Assert.True(AppSettings.CurrentSchemaVersion >= 168);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        upgraded.Profiles.Single(p => p.Id == "office").Extensions.RemoveAll(e => e.Equals("pkpass", StringComparison.OrdinalIgnoreCase));
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("pkpass", reloaded.Profiles.Single(p => p.Id == "office").Extensions);
    }
}
