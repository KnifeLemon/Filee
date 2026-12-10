// OGC GeoPackage (.gpkg, #1007): read-only geospatial format in the geo field, learned by existing libraries on
// schema 122 without taking custom claims.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class GeoPackageFormatTests
{
    [Theory]
    [InlineData("roads.gpkg")]
    [InlineData("PARCELS.GPKG")]
    public void Gpkg_files_are_read_only_geospatial_formats(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("gpkg", "GeoPackage", FormatCategory.Geo, false),
            (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["geo"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("geo", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_gpkg_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var geo = profiles.Single(p => p.Id == "geo");
        geo.Extensions.Remove("gpkg");

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Contains("gpkg", geo.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));

        geo.Extensions.Remove("gpkg");
        profiles.Insert(0, new ToolbarProfile { Id = "my-gis", Name = "My GIS", Extensions = ["GPKG"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("gpkg", geo.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-gis", ProfileSelector.Select(profiles, ["cities.gpkg"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_gpkg_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 121;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("gpkg");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var geo = upgraded.Profiles.Single(p => p.Id == "geo").Extensions;
        Assert.Contains("gpkg", geo);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        geo.Remove("gpkg");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("gpkg", reloaded.Profiles.Single(p => p.Id == "geo").Extensions);
    }

    [Fact]
    public void Shared_preset_versions_lists_gpkg_under_next()
    {
        Assert.True(SharedPresetVersions.Formats.TryGetValue("gpkg", out var version));
        Assert.Equal(SharedPresetVersions.Next, version);
    }
}
