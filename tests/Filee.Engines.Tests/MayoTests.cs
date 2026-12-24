// Mayo's command line, single-file restriction, package and routes to the built-in 3D reader.

using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Models3D;
using ImageMagick;
using UglyToad.PdfPig;

namespace Filee.Engines.Tests;

public sealed class MayoTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Theory]
    [InlineData(MeshQuality.Coarse, "Coarse")]
    [InlineData(MeshQuality.Normal, "Normal")]
    [InlineData(MeshQuality.Fine, "Precise")]
    public void Mayo_gets_only_the_job_paths_and_explicit_mesh_settings(MeshQuality quality, string expected)
    {
        var work = fx.NewFolder();
        var settings = $"""
            [meshing]
            meshingQuality={expected}
            [export]
            GLTF\inputCoordinateSystem=posYfwd_posZup
            GLTF\mergeFaces=true
            """;
        Assert.Equal(settings.ReplaceLineEndings("\n") + "\n", MayoConverter.Settings(quality));
        Assert.Equal(["--no-progress", "--log-file", Path.Combine(work, "log.txt"), "-u",
            Path.Combine(work, "settings.ini"), "-e", Path.Combine(work, "output.glb"), Path.Combine(work, "input.step")],
            MayoConverter.Arguments(work));
    }

    [Theory]
    [InlineData("PRODUCT_DEFINITION_WITH_ASSOCIATED_DOCUMENTS", 0)]
    [InlineData("PDWAD", 0)]
    [InlineData("APPLIED_DOCUMENT_REFERENCE", 0)]
    [InlineData("APDCRF", 0)]
    [InlineData("PRODUCT_DEFINITION_WITH_ASSOCIATED_DOCUMENTS", 65530)]
    public async Task References_are_refused_before_Mayo_runs(string name, int offset)
    {
        var work = fx.NewFolder();
        var input = Path.Combine(fx.NewFolder(), "linked.step");
        const string header = "ISO-10303-21;\nHEADER;\n";
        File.WriteAllText(input, header + new string(' ', Math.Max(0, offset - header.Length)) + name);
        // No allocator: a refused file cannot allocate an output or start Mayo.
        var step = new ConversionStep(input, "step", "glb", new Preset(), null!, work);
        var refusal = await Assert.ThrowsAsync<ConversionRefusedException>(() =>
            new MayoConverter().ConvertAsync(step, null, TestContext.Current.CancellationToken));
        Assert.Equal("error.step_external_references", refusal.ErrorKey);
        AssertMayoDidNotRun(work);
    }

    [Theory]
    [InlineData("glb")]
    [InlineData("stl")]
    [InlineData("obj")]
    [InlineData("3mf")]
    [InlineData("ply")]
    [InlineData("gltf")]
    [InlineData("smd")]
    [InlineData("png")]
    [InlineData("pdf")]
    public void All_step_routes_start_with_Mayo(string target)
    {
        Assert.Null(new ConverterCatalog(fx.Converters.Where(c => c.Id != "mayo")).CreatePlanner().Plan("step", target));
        var route = fx.Catalog.CreatePlanner(["mayo"]).Plan("step", target);
        Assert.NotNull(route);
        Assert.Equal("mayo", route.Steps[0].Converter.Id);
        Assert.Equal("glb", route.Steps[0].To);
    }

    [Fact]
    public void The_download_is_pinned_optional_and_Windows_only()
    {
        var component = EngineDownloads.ComponentsForRuntime("win-x64")["mayo"];
        Assert.Equal("0.10.0", component.Version);
        Assert.Equal("https://github.com/fougue/mayo/releases/download/v0.10.0/Mayo-0.10.0-win64-binaries.zip", component.Url);
        Assert.Equal("4CD2DF02E0D5B113873515B0E222E9944629D432FE731537204A119C3B6D74B2", component.Sha256);
        Assert.Equal(45691166, component.Size);
        Assert.Equal("zip", component.Kind);
        var package = EngineDownloads.PackagesFor(Architecture.X64).Single(p => p.Id == "mayo");
        Assert.False(EngineDownloads.IsSuggested(package));
        Assert.Equal(115_000_000, package.InstalledSize);
        Assert.Equal(OperatingSystem.IsWindows() ? ["mayo"] : [], EngineDownloads.PackagesFor(Architecture.Arm64).Single(p => p.Id == "mayo").Components);
        Assert.Null(EngineEnvironment.SystemCopyFolder("mayo"));
    }

    [Fact]
    public void The_console_version_can_contain_nuls()
    {
        Assert.Equal(new Version(0, 10), CopyVersions.ParseVersion("mayo", "M\0ayoConv 0.10.0\0"));
        Assert.Equal(new Version(0, 9), CopyVersions.ParseVersion("mayo", "MayoConv 0.9.1"));
        Assert.Equal(new Version(1, 2), CopyVersions.ParseVersion("mayo", "MayoConv 1.2.3"));
        Assert.Null(CopyVersions.ParseVersion("mayo", "unknown"));
    }

    [Theory]
    [InlineData(false, 20, 30, 40)]
    [InlineData(true, 50.8f, 76.2f, 101.6f)]
    public async Task Stl_has_signed_xyz_bounds_in_millimetres(bool inches, float x, float y, float z)
    {
        RequireMayo();
        var input = Path.Combine(fx.NewFolder(), "قطعة.stp");
        StepBuilder.Write(input, inches: inches);
        var output = Assert.Single((await Convert(input, "stl")).Outputs);
        AssertBounds(ReadStl(output), Vector3.Zero, new(x, y, z));
    }

    [Fact]
    public async Task Both_instances_keep_their_placement_and_are_individually_closed_in_3mf()
    {
        RequireMayo();
        var input = Path.Combine(fx.NewFolder(), "assembly.step");
        StepBuilder.Write(input, assembly: true);
        var stl = Assert.Single((await Convert(input, "stl")).Outputs);
        var points = ReadStl(stl);
        AssertBounds(points.Where(p => p.X < 50), Vector3.Zero, new(20, 30, 40));
        AssertBounds(points.Where(p => p.X > 50), new(100, 50, 25), new(120, 80, 65));

        var threeMf = Assert.Single((await Convert(input, "3mf")).Outputs);
        using var zip = ZipFile.OpenRead(threeMf);
        using var stream = zip.GetEntry("3D/3dmodel.model")!.Open();
        var root = XDocument.Load(stream).Root!;
        var ns = root.Name.Namespace;
        var objects = root.Descendants(ns + "object").ToArray();
        Assert.Equal(2, objects.Length);
        foreach (var obj in objects)
        {
            var counts = new Dictionary<(int, int), int>();
            foreach (var triangle in obj.Descendants(ns + "triangle"))
            {
                var a = (int)triangle.Attribute("v1")!;
                var b = (int)triangle.Attribute("v2")!;
                var c = (int)triangle.Attribute("v3")!;
                CountEdge(a, b);
                CountEdge(b, c);
                CountEdge(c, a);
            }
            Assert.NotEmpty(counts);
            Assert.All(counts.Values, count => Assert.Equal(2, count));

            void CountEdge(int from, int to)
            {
                Assert.NotEqual(from, to);
                var key = (Math.Min(from, to), Math.Max(from, to));
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }
    }

    [Fact]
    public async Task Fine_adds_triangles_to_curved_surfaces()
    {
        RequireMayo();
        var input = Path.Combine(fx.NewFolder(), "cylinder.step");
        StepBuilder.Write(input, shape: "cylinder");
        var coarse = Assert.Single((await Convert(input, "glb", MeshQuality.Coarse)).Outputs);
        var coarseTriangles = ModelBuilders.Load(coarse, "glb").TriangleCount;
        var fine = Assert.Single((await Convert(input, "glb", MeshQuality.Fine)).Outputs);
        Assert.True(ModelBuilders.Load(fine, "glb").TriangleCount > coarseTriangles);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ISO-10303-21 junk\n")]
    [InlineData("iso-10303-21;\nHEADER;\n")]
    [InlineData("ISO-10303-21;\n/* comment */\nHEADER;\n")]
    public async Task Inputs_without_the_STEP_header_are_refused_before_Mayo_runs(string prefix)
    {
        var work = fx.NewFolder();
        var input = Path.Combine(fx.NewFolder(), "disguised.step");
        File.WriteAllText(input, prefix + "mtllib sample.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        var step = new ConversionStep(input, "step", "glb", new Preset(), null!, work);
        var refusal = await Assert.ThrowsAsync<ConversionRefusedException>(() =>
            new MayoConverter().ConvertAsync(step, null, TestContext.Current.CancellationToken));
        Assert.Equal("error.step_invalid_header", refusal.ErrorKey);
        AssertMayoDidNotRun(work);
    }

    [Fact]
    public async Task Leading_whitespace_before_the_STEP_header_is_accepted()
    {
        RequireMayo();
        var input = Path.Combine(fx.NewFolder(), "block.step");
        StepBuilder.Write(input);
        File.WriteAllText(input, " \t\r\n" + File.ReadAllText(input));
        Assert.Single((await Convert(input, "glb")).Outputs);
    }

    [Fact]
    public async Task Mayo_reports_a_file_read_problem_for_a_broken_STEP()
    {
        RequireMayo();
        var input = Path.Combine(fx.NewFolder(), "broken.step");
        File.WriteAllText(input, "ISO-10303-21;\nHEADER;\n");
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "glb" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.False(File.Exists(Path.ChangeExtension(input, ".glb")));
        Assert.Contains("File read problem", job.Files.Single().ErrorDetail);
    }

    [Theory]
    [InlineData("glb")]
    [InlineData("stl")]
    public async Task A_STEP_without_a_mesh_is_refused_for_each_target(string target)
    {
        RequireMayo();
        var input = Path.Combine(fx.NewFolder(), "empty.step");
        StepBuilder.Write(input, shape: "empty");
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.step_no_mesh", Assert.Single(job.Files).ErrorKey);
        Assert.Empty(job.Outputs);
        Assert.False(File.Exists(Path.ChangeExtension(input, target)));
    }

    [Fact]
    public async Task Step_renders_a_picture_and_a_pdf()
    {
        RequireMayo();
        var input = Path.Combine(fx.NewFolder(), "block.step");
        StepBuilder.Write(input);
        using var png = new MagickImage(Assert.Single((await Convert(input, "png")).Outputs));
        Assert.Equal(MagickFormat.Png, png.Format);
        Assert.True(png.Width > 1 && png.Height > 1);
        using var pdf = PdfDocument.Open(Assert.Single((await Convert(input, "pdf")).Outputs));
        Assert.Equal(1, pdf.NumberOfPages);
    }

    [Fact]
    public void Only_the_last_nonempty_log_line_is_reported()
    {
        var path = Path.Combine(fx.NewFolder(), "log.txt");
        File.WriteAllLines(path, ["Importing", "File read problem", " "]);
        Assert.Equal("File read problem", MayoConverter.LastLogLine(path));
    }

    private static void AssertMayoDidNotRun(string work) =>
        Assert.DoesNotContain(Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories),
            path => Path.GetFileName(path) is "log.txt" or "settings.ini" or "output.glb");

    private void RequireMayo() => Assert.SkipUnless(fx.Catalog.StatusOf(fx.Converters.Single(c => c.Id == "mayo")).IsAvailable,
        "Mayo not found (pwsh build/fetch-engines.ps1 -Only mayo).");

    private async Task<ConversionJob> Convert(string input, string to, MeshQuality quality = MeshQuality.Normal)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = to, Model = { MeshQuality = quality } });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job;
    }

    private static Vector3[] ReadStl(string path)
    {
        // Read file coordinates directly so the STL reader's own axis transform cannot hide a flipped axis.
        using var reader = new BinaryReader(File.OpenRead(path));
        reader.BaseStream.Position = 80;
        var points = new Vector3[checked((int)reader.ReadUInt32() * 3)];
        for (var i = 0; i < points.Length; i += 3)
        {
            reader.BaseStream.Position += 12;
            for (var j = 0; j < 3; j++)
                points[i + j] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            reader.ReadUInt16();
        }
        return points;
    }

    private static void AssertBounds(IEnumerable<Vector3> positions, Vector3 minimum, Vector3 maximum)
    {
        var points = positions.ToArray();
        Assert.NotEmpty(points);
        Assert.Equal(minimum.X, points.Min(p => p.X), 0.01f);
        Assert.Equal(minimum.Y, points.Min(p => p.Y), 0.01f);
        Assert.Equal(minimum.Z, points.Min(p => p.Z), 0.01f);
        Assert.Equal(maximum.X, points.Max(p => p.X), 0.01f);
        Assert.Equal(maximum.Y, points.Max(p => p.Y), 0.01f);
        Assert.Equal(maximum.Z, points.Max(p => p.Z), 0.01f);
    }
}
