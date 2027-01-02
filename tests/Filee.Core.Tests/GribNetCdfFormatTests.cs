// GRIB and NetCDF gridded weather data (#244): read-only GRIB input, readable/writable NetCDF-3 on the data donut,
// shared preset versions and the schema 168 migration.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class GribNetCdfFormatTests
{
    [Theory]
    [InlineData("forecast.grib")]
    [InlineData("FORECAST.GRIB2")]
    [InlineData("era5.nc")]
    [InlineData("ERA5.NC")]
    public void Grib_and_netcdf_use_the_data_donut(string file)
    {
        Assert.NotNull(FormatRegistry.Detect(file));
        Assert.Equal("data", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }

    [Fact]
    public void Grib_is_read_only_and_netcdf_is_read_and_written()
    {
        var grib = FormatRegistry.Get("grib");
        var nc = FormatRegistry.Get("nc");
        Assert.Equal(FormatCategory.Data, grib.Category);
        Assert.Equal(FormatCategory.Data, nc.Category);
        Assert.True(grib.Readable);
        Assert.False(grib.Writable);
        Assert.True(nc.Readable);
        Assert.True(nc.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(grib));
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(nc));
        Assert.Contains(FormatFields.Of(grib), f => f.Id == "science");
        Assert.Contains(FormatFields.Of(grib), f => f.Id == "geo");
        Assert.Contains(FormatFields.Of(nc), f => f.Id == "science");
        Assert.Contains(FormatFields.Of(nc), f => f.Id == "geo");
    }

    [Fact]
    public void Version_168_libraries_learn_grib_and_netcdf_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var data = profiles.Single(p => p.Id == "data");
        void Forget() => data.Extensions.RemoveAll(e => e is "grib" or "grib2" or "nc");

        Forget();
        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("grib", data.Extensions);
        Assert.Contains("grib2", data.Extensions);
        Assert.Contains("nc", data.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));

        Forget();
        profiles.Insert(0, new ToolbarProfile { Id = "my-grids", Name = "Grids", Extensions = ["NC"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("nc", data.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-grids", ProfileSelector.Select(profiles, ["era5.nc"])?.Id);
    }

    [Fact]
    public void Shared_preset_versions_list_grib_and_nc_under_next()
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["grib"]);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["nc"]);
    }
}
