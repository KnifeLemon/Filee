// Rhino .3dm is a read-only 3D/CAD format, opens the models donut and arrives in old libraries through schema 168.

using System.Text.Json;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ThreeDmFormatTests
{
    [Theory]
    [InlineData("model.3dm")]
    [InlineData("MODEL.3DM")]
    public void Rhino_is_read_only_and_opens_the_3d_donut(string path)
    {
        var format = Assert.IsType<FileFormat>(FormatRegistry.Detect(path));
        Assert.Equal("3dm", format.Id);
        Assert.Equal(FormatCategory.Model3D, format.Category);
        Assert.False(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["model3d", "cad"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("models", ProfileSelector.Select(BuiltInData.CreateProfiles(), [path])?.Id);
    }

    [Fact]
    public void Mesh_quality_is_saved_and_read_leniently()
    {
        var preset = new Preset { TargetFormat = "stl", Model = { MeshQuality = MeshQuality.Fine } };
        var json = JsonSerializer.Serialize(preset, FileeJsonContext.Default.Preset);
        Assert.Contains("\"meshQuality\": \"Fine\"", json);
        Assert.Equal(MeshQuality.Fine, JsonSerializer.Deserialize(json, FileeJsonContext.Default.Preset)!.Model.MeshQuality);
        foreach (var value in new[] { "{}", """{"model":{"meshQuality":"Porcelain"}}""" })
            Assert.Equal(MeshQuality.Normal, JsonSerializer.Deserialize(value, FileeJsonContext.Default.Preset)!.Model.MeshQuality);
    }

    [Fact]
    public void Libraries_before_schema_168_learn_3dm_on_the_3d_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        profiles.Single(p => p.Id == "models").Extensions.Remove("3dm");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("3dm", profiles.Single(p => p.Id == "models").Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));

        // A donut of the user that already takes .3dm keeps its claim.
        profiles = BuiltInData.CreateProfiles();
        profiles.Single(p => p.Id == "models").Extensions.Remove("3dm");
        profiles.Insert(0, new ToolbarProfile { Id = "mine", Name = "Mine", Extensions = ["3dm"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("3dm", profiles.Single(p => p.Id == "models").Extensions);
    }
}
