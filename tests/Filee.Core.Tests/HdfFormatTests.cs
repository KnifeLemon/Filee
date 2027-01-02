// HDF5 / NetCDF-4 scientific data (.hdf, #1206): a read-only specialist input of the science and maps fields,
// converted to NetCDF-3 classic (.nc), an output-only format that stays out of CNC G-code detection (#562).

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class HdfFormatTests
{
    [Theory]
    [InlineData("tas_Amon.hdf")]
    [InlineData("CMIP6.hdf5")]
    [InlineData("grid.h5")]
    [InlineData("DATA.H5")]
    public void Hdf_is_read_only_science_and_geo_data(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("hdf", FormatCategory.Data, false), (format.Id, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["science", "geo"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("data", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Netcdf_is_a_specialist_output_not_a_g_code_input()
    {
        var nc = FormatRegistry.Get("nc");
        Assert.Equal((true, false), (nc.Writable, nc.Readable));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(nc));
        Assert.Equal(["science", "geo"], FormatFields.Of(nc).Select(f => f.Id));
        Assert.Null(FormatRegistry.Detect("toolpath.nc")); // CNC G-code and NetCDF alike (#562)
        Assert.Contains(BuiltInData.CreatePresets(), p => p.Id == "to-nc" && p.TargetFormat == "nc");
    }

    [Fact]
    public void Existing_libraries_learn_hdf_and_netcdf_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var data = profiles.Single(p => p.Id == "data");
        string[] extensions = ["hdf", "hdf5", "h5"];
        data.Extensions.RemoveAll(extensions.Contains);
        presets.RemoveAll(p => p.Id == "to-nc");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.All(extensions, e => Assert.Contains(e, data.Extensions));
        Assert.Contains(presets, p => p.Id == "to-nc");
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));

        data.Extensions.RemoveAll(extensions.Contains);
        profiles.Insert(0, new ToolbarProfile { Id = "my-data", Extensions = ["HDF", "HDF5", "H5"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("hdf", data.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("h5", data.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-data", ProfileSelector.Select(profiles, ["tas.hdf"])?.Id);
    }

    [Fact]
    public void Saved_libraries_at_schema_167_learn_hdf_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 167;
        store.Presets.RemoveAll(p => p.Id == "to-nc");
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("hdf");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        Assert.Contains("hdf", upgraded.Profiles.Single(p => p.Id == "data").Extensions);
        Assert.Contains(upgraded.Presets, p => p.Id == "to-nc");
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);
    }

    [Fact]
    public void Shared_preset_versions_lists_hdf_and_nc_under_next() =>
        Assert.Equal((SharedPresetVersions.Next, SharedPresetVersions.Next),
            (SharedPresetVersions.Formats["hdf"], SharedPresetVersions.Formats["nc"]));
}
