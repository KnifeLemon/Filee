// STEP export (#793): every 3D model Filee reads becomes an AP214 STEP file of flat triangle faces. Reading
// STEP needs Mayo, so these tests parse the entities and check the B-rep: shared vertices and edges, each edge walked once in each
// direction by a closed body, millimetres, Z up.

using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Models3D;

namespace Filee.Engines.Tests;

public partial class StepTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Fact]
    public async Task An_stl_cube_becomes_a_closed_step_solid_with_shared_vertices_and_edges()
    {
        var folder = fx.NewFolder();
        var stl = ModelBuilders.Save(ModelBuilders.Cube(), folder, "cube", "stl");
        var job = await fx.ConvertAsync([stl], new Preset { TargetFormat = "step" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var step = Parse(job.Outputs.Single());

        Assert.Equal(12, step.Count("ADVANCED_FACE"));
        Assert.Equal(8, step.Count("VERTEX_POINT")); // welded: the cube's 24 split vertices are 8 corners
        Assert.Equal(18, step.Count("EDGE_CURVE"));
        Assert.Equal(1, step.Count("MANIFOLD_SOLID_BREP"));
        Assert.Equal(1, step.Count("CLOSED_SHELL"));
        Assert.Equal(1, step.Count("ADVANCED_BREP_SHAPE_REPRESENTATION"));
        Assert.Equal(0, step.Count("OPEN_SHELL"));
        Assert.Contains("SI_UNIT(.MILLI.,.METRE.)", step.Text);
        step.AssertReferencesResolve();
        step.AssertEdgesWalkedOnceEachWay();

        // The vertex points span the 20 mm cube where the STL has it: Filee's Y up turned to Z up, (x, y, z) → (x, −z, y).
        var points = step.VertexPoints();
        Assert.Equal(new Vector3(0, -20, 0), points.Aggregate(Vector3.Min));
        Assert.Equal(new Vector3(20, 0, 20), points.Aggregate(Vector3.Max));
    }

    [Fact]
    public void Z_up_is_kept_for_cad()
    {
        // A 10 × 50 × 20 box standing 50 mm tall on Y (Filee's up) is 50 mm tall on Z in STEP.
        var model = ModelBuilders.Cube();
        var part = model.Parts[0];
        for (var i = 0; i < part.Positions.Count; i += 3)
        {
            part.Positions[i] *= 0.5f;
            part.Positions[i + 1] *= 2.5f;
        }
        var step = Parse(ModelBuilders.Save(model, fx.NewFolder(), "tall", "step"));
        var points = step.VertexPoints();
        Assert.Equal(new Vector3(10, 20, 50), points.Aggregate(Vector3.Max) - points.Aggregate(Vector3.Min));
    }

    [Fact]
    public void An_open_mesh_becomes_a_surface_model_cad_can_still_open()
    {
        var step = Parse(ModelBuilders.Save(ModelBuilders.Fan(), fx.NewFolder(), "fan", "step"));

        Assert.Equal(6, step.Count("ADVANCED_FACE"));
        Assert.Equal(7, step.Count("VERTEX_POINT"));
        Assert.Equal(12, step.Count("EDGE_CURVE"));
        Assert.Equal(1, step.Count("OPEN_SHELL"));
        Assert.Equal(1, step.Count("SHELL_BASED_SURFACE_MODEL"));
        Assert.Equal(1, step.Count("MANIFOLD_SURFACE_SHAPE_REPRESENTATION"));
        Assert.Equal(0, step.Count("MANIFOLD_SOLID_BREP"));
        step.AssertReferencesResolve();
    }

    [Fact]
    public void A_closed_part_next_to_an_open_one_keeps_its_closed_shell()
    {
        var model = ModelBuilders.Cube();
        model.Parts.Add(ModelBuilders.Fan().Parts[0]);
        var step = Parse(ModelBuilders.Save(model, fx.NewFolder(), "both", "step"));

        Assert.Equal(1, step.Count("CLOSED_SHELL"));
        Assert.Equal(1, step.Count("OPEN_SHELL"));
        Assert.Equal(1, step.Count("SHELL_BASED_SURFACE_MODEL"));
        step.AssertReferencesResolve();
    }

    [Fact]
    public void Triangles_without_area_are_left_out()
    {
        var model = ModelBuilders.Cube();
        var part = model.Parts[0];
        var a = part.AddVertex(new Vector3(0, 0, 0));
        var b = part.AddVertex(new Vector3(5, 0, 0));
        var c = part.AddVertex(new Vector3(10, 0, 0));
        part.AddTriangle(a, b, c); // a line
        part.AddTriangle(a, a, b); // a repeated corner
        var step = Parse(ModelBuilders.Save(model, fx.NewFolder(), "cube", "step"));

        Assert.Equal(12, step.Count("ADVANCED_FACE"));
        Assert.Equal(1, step.Count("MANIFOLD_SOLID_BREP")); // still closed
    }

    [Fact]
    public void A_model_with_only_flat_triangles_is_refused()
    {
        var model = new Model3D();
        var part = new MeshPart();
        part.AddTriangle(part.AddVertex(Vector3.Zero), part.AddVertex(Vector3.UnitX), part.AddVertex(Vector3.UnitX * 2));
        model.Parts.Add(part);
        using var stream = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => StepFormat.Write(model, stream, "line", CancellationToken.None));
    }

    [Fact]
    public async Task A_mesh_past_the_limit_is_refused_and_leaves_no_file()
    {
        var folder = fx.NewFolder();
        var model = new Model3D();
        var part = new MeshPart();
        var (a, b, c) = (part.AddVertex(Vector3.Zero), part.AddVertex(Vector3.UnitX), part.AddVertex(Vector3.UnitY));
        for (var i = 0; i <= StepFormat.MaxTriangles; i++)
            part.AddTriangle(a, b, c);
        model.Parts.Add(part);
        var stl = ModelBuilders.Save(model, folder, "scan", "stl");

        var job = await fx.ConvertAsync([stl], new Preset { TargetFormat = "step" });
        Assert.Equal("error.step_too_many_triangles", job.Files.Single().ErrorKey);
        Assert.Empty(job.Outputs);
        Assert.Empty(Directory.GetFiles(folder, "*.step", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(1f, "1.")]
    [InlineData(-2f, "-2.")]
    [InlineData(0.5f, "0.5")]
    [InlineData(1e-5f, "9.99999975E-06")]
    [InlineData(1e20f, "1.00000002E+20")]
    public void Reals_always_have_a_decimal_point(float value, string expected) =>
        Assert.Equal(expected, StepFormat.Real(value));

    [Fact]
    public void Names_are_quoted_and_non_ascii_is_encoded() =>
        Assert.Equal(@"'Bob''s \\ part \X2\D30C\X0\'", StepFormat.Text("Bob's \\ part 파"));

    private static StepFile Parse(string path) => new(File.ReadAllText(path));

    private sealed partial class StepFile
    {
        public string Text { get; }
        private readonly Dictionary<int, (string Type, string Args)> _entities = [];

        public StepFile(string text)
        {
            Text = text;
            Assert.StartsWith("ISO-10303-21;", text);
            Assert.EndsWith("END-ISO-10303-21;\n", text);
            Assert.Contains("FILE_SCHEMA(('AUTOMOTIVE_DESIGN", text);
            foreach (Match match in EntityLine().Matches(text))
                _entities.Add(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), (match.Groups[2].Value, match.Groups[3].Value));
        }

        public int Count(string type) => _entities.Values.Count(e => e.Type == type);

        public void AssertReferencesResolve()
        {
            foreach (var (_, args) in _entities.Values)
                foreach (Match reference in Reference().Matches(args))
                    Assert.True(_entities.ContainsKey(int.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture)), reference.Value);
        }

        /// <summary>A closed body walks every edge once forwards (.T.) and once backwards (.F.).</summary>
        public void AssertEdgesWalkedOnceEachWay()
        {
            var walks = _entities.Values.Where(e => e.Type == "ORIENTED_EDGE")
                .Select(e => OrientedEdge().Match(e.Args))
                .GroupBy(m => m.Groups[1].Value, m => m.Groups[2].Value);
            var edges = 0;
            foreach (var walk in walks)
            {
                Assert.Equal(["F", "T"], walk.Order());
                edges++;
            }
            Assert.Equal(Count("EDGE_CURVE"), edges);
        }

        public List<Vector3> VertexPoints() =>
            [.. _entities.Values.Where(e => e.Type == "VERTEX_POINT").Select(e =>
            {
                var point = _entities[int.Parse(Reference().Match(e.Args).Groups[1].Value, CultureInfo.InvariantCulture)];
                var xyz = Coordinates().Match(point.Args).Groups;
                return new Vector3(Float(xyz[1].Value), Float(xyz[2].Value), Float(xyz[3].Value));
            })];

        private static float Float(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        [GeneratedRegex(@"^#(\d+)=([A-Z_0-9]*)(.*);$", RegexOptions.Multiline)]
        private static partial Regex EntityLine();

        [GeneratedRegex(@"#(\d+)")]
        private static partial Regex Reference();

        [GeneratedRegex(@"\*,\*,#(\d+),\.([TF])\.\)$")]
        private static partial Regex OrientedEdge();

        [GeneratedRegex(@"\(([-0-9.E+]+),([-0-9.E+]+),([-0-9.E+]+)\)")]
        private static partial Regex Coordinates();
    }
}
