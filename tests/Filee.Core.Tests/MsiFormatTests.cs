// Windows Installer packages (.msi, #1960): read-only archive format in the developer field, learned by existing
// libraries on schema 113 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class MsiFormatTests
{
    [Theory]
    [InlineData("setup.msi")]
    [InlineData("INSTALLER.MSI")]
    public void Windows_installer_packages_are_read_only_archives(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("msi", FormatCategory.Archive, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["developer"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("archives", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_msi_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var archives = profiles.Single(p => p.Id == "archives");
        archives.Extensions.Remove("msi");

        Assert.True(SettingsMigrations.ApplyToLibrary(112, presets, profiles));
        Assert.Contains("msi", archives.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(112, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(113, presets, profiles));

        archives.Extensions.Remove("msi");
        profiles.Insert(0, new ToolbarProfile { Id = "my-installers", Name = "Installers", Extensions = ["MSI"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(112, presets, profiles));
        Assert.DoesNotContain("msi", archives.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-installers", ProfileSelector.Select(profiles, ["setup.msi"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_msi_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 112;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("msi");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var archives = upgraded.Profiles.Single(p => p.Id == "archives").Extensions;
        Assert.Contains("msi", archives);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        archives.Remove("msi");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("msi", reloaded.Profiles.Single(p => p.Id == "archives").Extensions);
    }
}
