// Rhino .3dm reading through generated openNURBS archives (no sample binaries): meshes, units, layers, materials,
// NURBS tessellation, SubD refinement, block instances and damaged files.

using System.Drawing;
using System.Numerics;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Models3D;
using Rhino;
using Rhino.DocObjects;
using Rhino.FileIO;
using Rhino.Geometry;

namespace Filee.Engines.Tests;

public class Rhino3dmTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<ConversionJob> ConvertAsync(string input, string target, MeshQuality quality = MeshQuality.Normal)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target, Model = { MeshQuality = quality } });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job;
    }

    private static string BoxArchive(string folder, UnitSystem unit = UnitSystem.Millimeters, double size = 10,
        string name = "box.3dm", bool hidden = false, bool withMaterial = true)
    {
        using var doc = new File3dm();
        doc.Settings.ModelUnitSystem = unit;
        var layer = doc.AllLayers.AddLayer("Shell", Color.FromArgb(255, 80, 160, 220));
        doc.AllLayers.FindIndex(layer)!.IsVisible = !hidden;
        var material = -1;
        if (withMaterial)
        {
            var red = new Material { Name = "Red", DiffuseColor = Color.FromArgb(255, 220, 40, 30), Transparency = 0.25f };
            material = doc.AllMaterials.AddMaterial(red);
        }
        var attributes = new ObjectAttributes
        {
            Name = "Box",
            LayerIndex = layer,
            MaterialIndex = material,
            MaterialSource = material >= 0 ? ObjectMaterialSource.MaterialFromObject : ObjectMaterialSource.MaterialFromLayer,
        };
        doc.Objects.AddMesh(BoxMesh(size), attributes);
        var path = Path.Combine(folder, name);
        Assert.True(doc.Write(path, 0), "Couldn't write the generated .3dm archive.");
        return path;
    }

    private static Mesh BoxMesh(double size)
    {
        var mesh = new Mesh();
        foreach (var p in new[]
        {
            new Point3d(0, 0, 0), new Point3d(size, 0, 0), new Point3d(size, size, 0), new Point3d(0, size, 0),
            new Point3d(0, 0, size), new Point3d(size, 0, size), new Point3d(size, size, size), new Point3d(0, size, size),
        })
            mesh.Vertices.Add(p);
        mesh.Faces.AddFace(0, 3, 2, 1);
        mesh.Faces.AddFace(4, 5, 6, 7);
        mesh.Faces.AddFace(0, 1, 5, 4);
        mesh.Faces.AddFace(1, 2, 6, 5);
        mesh.Faces.AddFace(2, 3, 7, 6);
        mesh.Faces.AddFace(3, 0, 4, 7);
        mesh.Normals.ComputeNormals();
        return mesh;
    }

    private static float Component(Vector3 v, int axis) => axis switch { 0 => v.X, 1 => v.Y, _ => v.Z };

    [Fact]
    public async Task Rhino_mesh_converts_to_every_3d_target_and_a_picture_and_pdf()
    {
        var folder = fx.NewFolder();
        var input = BoxArchive(folder);
        foreach (var target in ModelConverter.Formats.Concat(["png", "pdf"]))
        {
            var job = await ConvertAsync(input, target);
            var output = job.Outputs.Single(o => o.EndsWith("." + target, StringComparison.OrdinalIgnoreCase));
            Assert.True(new FileInfo(output).Length > 100, target);
            if (target is "png" or "pdf")
                continue;
            var model = ModelBuilders.Load(output, target);
            Assert.Equal(12, model.TriangleCount);
            var (min, max) = model.Bounds();
            for (var axis = 0; axis < 3; axis++)
                Assert.Equal(10, Component(max, axis) - Component(min, axis), 0.01f);
            if (target is "glb" or "gltf" or "3mf" or "obj")
            {
                var color = model.Materials[0].BaseColor;
                Assert.True(color.X > color.Y && color.Y > color.Z, $"{target}: {color}");
                Assert.Equal(0.75f, color.W, 0.05f);
            }
        }
    }

    [Theory]
    [InlineData(UnitSystem.Inches, 1, 25.4)]
    [InlineData(UnitSystem.Centimeters, 1, 10)]
    [InlineData(UnitSystem.Meters, 0.02, 20)]
    public async Task Document_units_become_millimetres(UnitSystem unit, double size, float expected)
    {
        var input = BoxArchive(fx.NewFolder(), unit, size, name: $"{unit}.3dm");
        var job = await ConvertAsync(input, "stl");
        var model = ModelBuilders.Load(job.Outputs.Single(), "stl");
        Assert.Equal(expected, model.Bounds().Max.X, 0.05f);
    }

    [Fact]
    public async Task Hidden_layers_are_skipped()
    {
        var input = BoxArchive(fx.NewFolder(), hidden: true);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "stl" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.3dm_no_mesh", job.Files.Single().ErrorKey);
    }

    [Fact]
    public async Task Brep_faces_without_cached_meshes_are_tessellated_at_mesh_quality()
    {
        var folder = fx.NewFolder();
        using (var doc = new File3dm())
        {
            doc.Settings.ModelUnitSystem = UnitSystem.Millimeters;
            doc.Objects.AddBrep(Brep.CreateFromSphere(new Sphere(Point3d.Origin, 10)));
            Assert.True(doc.Write(Path.Combine(folder, "sphere.3dm"), 0));
        }
        var input = Path.Combine(folder, "sphere.3dm");
        var coarse = ModelBuilders.Load((await ConvertAsync(input, "stl", MeshQuality.Coarse)).Outputs.Single(), "stl");
        var fine = ModelBuilders.Load((await ConvertAsync(input, "stl", MeshQuality.Fine)).Outputs.Single(), "stl");
        Assert.True(coarse.TriangleCount > 20);
        Assert.True(fine.TriangleCount > coarse.TriangleCount, $"{fine.TriangleCount} > {coarse.TriangleCount}");
        var (min, max) = fine.Bounds();
        for (var axis = 0; axis < 3; axis++)
        {
            Assert.InRange(Component(min, axis), -10.1f, -9.5f);
            Assert.InRange(Component(max, axis), 9.5f, 10.1f);
        }
    }

    [Fact]
    public async Task SubD_control_nets_are_refined_into_a_mesh()
    {
        var folder = fx.NewFolder();
        using (var doc = new File3dm())
        {
            doc.Settings.ModelUnitSystem = UnitSystem.Millimeters;
            var subd = SubD.CreateFromCylinder(new Cylinder(new Circle(10), 20), 4, 4,
                SubDEndCapStyle.Ngon, SubDEdgeTag.Smooth, SubDComponentLocation.ControlNet);
            doc.Objects.AddSubD(subd);
            Assert.True(doc.Write(Path.Combine(folder, "subd.3dm"), 0));
        }
        var model = ModelBuilders.Load((await ConvertAsync(Path.Combine(folder, "subd.3dm"), "stl")).Outputs.Single(), "stl");
        Assert.True(model.TriangleCount > 20);
        // Catmull-Clark subdivision shrinks the coarse cylinder control net towards its limit surface.
        Assert.InRange(model.Bounds().Max.X, 6, 12);
    }

    [Fact]
    public async Task Block_instances_apply_their_transform()
    {
        var folder = fx.NewFolder();
        using (var doc = new File3dm())
        {
            doc.Settings.ModelUnitSystem = UnitSystem.Millimeters;
            doc.AllInstanceDefinitions.Add("Block", "", Point3d.Origin, new GeometryBase[] { BoxMesh(10) });
            var definition = doc.AllInstanceDefinitions.FindName("Block");
            Assert.NotNull(definition);
            var xform = Transform.Translation(new Vector3d(100, 0, 0));
            doc.Objects.AddInstanceObject(new InstanceReferenceGeometry(definition.Id, xform));
            Assert.True(doc.Write(Path.Combine(folder, "block.3dm"), 0));
        }
        var model = ModelBuilders.Load((await ConvertAsync(Path.Combine(folder, "block.3dm"), "stl")).Outputs.Single(), "stl");
        Assert.Equal(12, model.TriangleCount);
        // Rhino X is Filee's Z-up-to-Y-up X; the translation moves the box 100 mm along X.
        Assert.InRange(model.Bounds().Min.X, 99.9f, 100.1f);
        Assert.InRange(model.Bounds().Max.X, 109.9f, 110.1f);
    }

    [Fact]
    public async Task An_empty_file_is_refused_before_conversion()
    {
        var path = Path.Combine(fx.NewFolder(), "empty.3dm");
        await File.WriteAllTextAsync(path, "", TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "stl" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.empty_file", job.Files.Single().ErrorKey);
    }

    [Theory]
    [InlineData("text", "Not a Rhino file at all, just plain text with a .3dm extension.")]
    [InlineData("truncated", "3D Geometry File Format       80")]
    public async Task Damaged_and_non_rhino_files_are_refused(string kind, string content)
    {
        var path = Path.Combine(fx.NewFolder(), kind + ".3dm");
        await File.WriteAllTextAsync(path, content, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "stl" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.3dm_invalid", job.Files.Single().ErrorKey);
    }

    [Fact]
    public async Task A_truncated_rhino_archive_fails_without_writing_an_output()
    {
        var full = BoxArchive(fx.NewFolder());
        var truncated = Path.Combine(fx.NewFolder(), "cut.3dm");
        await File.WriteAllBytesAsync(truncated, (await File.ReadAllBytesAsync(full, TestContext.Current.CancellationToken))[..300],
            TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([truncated], new Preset { TargetFormat = "stl" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
    }
}
