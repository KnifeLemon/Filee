// The unit of unitless 3D files (STL, OBJ, PLY, 3DS): millimetres unless the preset says otherwise, so an inch STL comes
// out the right size in 3MF; files that carry their unit (3MF, glTF) are left alone.

using System.Numerics;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Models3D;

namespace Filee.Engines.Tests;

public class ModelUnitTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Theory]
    [InlineData(ModelUnit.Millimetre, 20f)]
    [InlineData(ModelUnit.Centimetre, 200f)]
    [InlineData(ModelUnit.Metre, 20000f)]
    [InlineData(ModelUnit.Inch, 508f)]
    public async Task An_stl_in_another_unit_comes_out_the_right_size(ModelUnit unit, float millimetres)
    {
        var stl = ModelBuilders.Save(ModelBuilders.Cube(), fx.NewFolder(), "cube", "stl");
        var preset = new Preset { TargetFormat = "3mf" };
        preset.Model.FileUnit = unit;

        var job = await fx.ConvertAsync([stl], preset);

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var (min, max) = ModelBuilders.Load(job.Outputs.Single(), "3mf").Bounds();
        Assert.Equal(new Vector3(millimetres), max - min, new Close(millimetres * 1e-5f));
    }

    [Fact]
    public async Task A_file_that_says_its_unit_is_not_scaled()
    {
        var glb = ModelBuilders.Save(ModelBuilders.Cube(), fx.NewFolder(), "cube", "glb");
        var preset = new Preset { TargetFormat = "stl" };
        preset.Model.FileUnit = ModelUnit.Inch;

        var job = await fx.ConvertAsync([glb], preset);

        var (min, max) = ModelBuilders.Load(job.Outputs.Single(), "stl").Bounds();
        Assert.Equal(new Vector3(20), max - min, new Close(1e-3f));
    }

    private sealed class Close(float tolerance) : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) <= tolerance;
        public int GetHashCode(Vector3 v) => 0;
    }
}
