// STEP is read (through Mayo) and written (#793): it opens the 3D models donut, and its preset is in the palette only.

using System.Text.Json;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class StepFormatTests
{
    [Theory]
    [InlineData("block.step")]
    [InlineData("BLOCK.STP")]
    public void Step_is_writable_and_opens_the_3d_donut(string path)
    {
        var format = Assert.IsType<FileFormat>(FormatRegistry.Detect(path));
        Assert.Equal("step", format.Id);
        Assert.Equal(FormatCategory.Model3D, format.Category);
        Assert.True(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["model3d", "cad"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("models", ProfileSelector.Select(BuiltInData.CreateProfiles(), [path])?.Id);
    }

    [Fact]
    public void The_step_preset_follows_gltf_in_the_palette_and_sits_on_no_donut()
    {
        var ids = BuiltInData.CreatePresets().Select(p => p.Id).ToList();
        Assert.Equal(ids.IndexOf("to-gltf") + 1, ids.IndexOf("to-step"));
        Assert.DoesNotContain(BuiltInData.CreateProfiles(),
            p => p.PresetIds.Contains("to-step") || p.BackPresetIds?.Contains("to-step") == true);
    }

    [Fact]
    public void The_file_unit_is_saved_by_name_and_read_leniently()
    {
        var preset = new Preset { TargetFormat = "3mf", Model = { FileUnit = ModelUnit.Inch } };
        var json = JsonSerializer.Serialize(preset, FileeJsonContext.Default.Preset);
        Assert.Contains("\"fileUnit\": \"Inch\"", json);
        Assert.Equal(ModelUnit.Inch, JsonSerializer.Deserialize(json, FileeJsonContext.Default.Preset)!.Model.FileUnit);
        foreach (var value in new[] { "{}", """{"model":{"fileUnit":"Furlong"}}""" })
            Assert.Equal(ModelUnit.Millimetre, JsonSerializer.Deserialize(value, FileeJsonContext.Default.Preset)!.Model.FileUnit);
    }

    [Fact]
    public void Mesh_quality_is_named_cloned_and_read_leniently()
    {
        var preset = new Preset { TargetFormat = "glb", Model = { MeshQuality = MeshQuality.Fine } };
        var json = JsonSerializer.Serialize(preset, FileeJsonContext.Default.Preset);
        Assert.Contains("\"meshQuality\": \"Fine\"", json);
        Assert.Equal(MeshQuality.Fine, JsonSerializer.Deserialize(json, FileeJsonContext.Default.Preset)!.Model.MeshQuality);
        preset.Clone().Model.MeshQuality = MeshQuality.Coarse;
        Assert.Equal(MeshQuality.Fine, preset.Model.MeshQuality);
        foreach (var value in new[] { "{}", """{"model":{"meshQuality":"Ultra"}}""" })
            Assert.Equal(MeshQuality.Normal, JsonSerializer.Deserialize(value, FileeJsonContext.Default.Preset)!.Model.MeshQuality);
    }
}
