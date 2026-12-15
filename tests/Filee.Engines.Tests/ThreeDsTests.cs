// 3D Studio models (.3ds, #1895), read only, into the 3D formats and preview pictures. Every test file is built in
// code from raw little-endian chunks (ThreeDsBuilder) and converted through the job queue or read directly.

using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Models3D;
using ImageMagick;

namespace Filee.Engines.Tests;

public class ThreeDsTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<ConversionJob> RunAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job;
    }

    private async Task<FileResult> FailAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        return Assert.Single(job.Files);
    }

    private string Save(byte[] bytes, string name = "model.3ds", string? folder = null)
    {
        var path = Path.Combine(folder ?? fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void AssertClose(Vector3 expected, Vector3 actual, float tolerance) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"Expected {expected}, got {actual}");

    private static void AssertClose(Vector4 expected, Vector4 actual, float tolerance) =>
        Assert.True(Vector4.Distance(expected, actual) <= tolerance, $"Expected {expected}, got {actual}");

    // ───────────────────────── Routes ─────────────────────────

    [Fact]
    public void ThreeDs_is_read_only_and_one_step_to_every_3d_format_and_picture()
    {
        Assert.False(FormatRegistry.Get("3ds").Writable);
        Assert.Equal(FormatCategory.Model3D, FormatRegistry.FindByExtension(".3DS")?.Category);
        var planner = fx.Catalog.CreatePlanner();
        foreach (var to in ModelConverter.Formats.Concat(["smd", "png", "jpg", "webp"]))
        {
            var route = planner.Plan("3ds", to);
            Assert.NotNull(route);
            Assert.Equal("model3d", Assert.Single(route.Steps).Converter.Id);
        }
        Assert.Null(planner.Plan("glb", "3ds"));
    }

    // ───────────────────────── Geometry, materials, axes ─────────────────────────

    [Fact]
    public async Task Cube_with_two_materials_converts_to_obj_and_glb_with_materials_and_transparency()
    {
        // 8-vertex cube spanning (0, 0, 0)–(20, 40, 60) in Z-up; bottom/sides red (opaque), top blue (50% transparent).
        var (vertices, faces) = ThreeDsBuilder.Cube(new(0, 0, 0), new(20, 40, 60));
        var data = ThreeDsBuilder.File(
            ThreeDsBuilder.Editor(
                ThreeDsBuilder.Material("Red", diffuseBytes: (255, 0, 0), gammaBytes: (10, 20, 30)),
                ThreeDsBuilder.Material("BlueGlass", diffuseFloat: new(0, 0, 1), transparencyInt: 50),
                ThreeDsBuilder.MeshObject("Cube", vertices, faces,
                    materialGroups:
                    [
                        ("Red", [0, 1, 2, 3, 4, 5, 6, 7, 8, 9]),
                        ("BlueGlass", [10, 11]),
                    ])));
        var input = Save(data);

        var objJob = await RunAsync(input, "obj");
        var obj = ModelBuilders.Load(objJob.Outputs.Single(o => o.EndsWith(".obj", StringComparison.Ordinal)), "obj");
        Assert.Equal(12, obj.TriangleCount);
        Assert.Equal(2, obj.Parts.Count);
        Assert.Equal(2, obj.Materials.Count);
        var mtlText = File.ReadAllText(objJob.Outputs.Single(o => o.EndsWith(".mtl", StringComparison.Ordinal)));
        Assert.Contains("Kd 1 0 0", mtlText);
        Assert.Contains("Kd 0 0 1", mtlText);
        Assert.Contains("d 0.5", mtlText);

        var glb = (await RunAsync(input, "glb")).Outputs.Single();
        var model = ModelBuilders.Load(glb, "glb");
        Assert.Equal(12, model.TriangleCount);
        Assert.Equal(2, model.Parts.Count);
        Assert.Equal(12, model.VertexCount); // 8 vertices on Red (all 8 cube corners) + 4 on BlueGlass (top face)
        var red = model.Materials.Single(m => m.Name == "Red");
        var blue = model.Materials.Single(m => m.Name == "BlueGlass");
        // Linear 0x0011 wins over gamma 0x0012; 50% transparency -> 0.5 opacity.
        AssertClose(new Vector4(1, 0, 0, 1), red.BaseColor, 1e-3f);
        AssertClose(new Vector4(0, 0, 1, 0.5f), blue.BaseColor, 1e-3f);
        // 20 × 40 × 60 mm, closed and outward after Z-up -> Y-up.
        Assert.Equal(20 * 40 * 60, ModelBuilders.SignedVolume(model), 1);
    }

    [Fact]
    public async Task Z_up_vertices_stand_upright_in_y_up_and_local_matrix_is_not_applied()
    {
        // Known Z-up triangle with a vertex at (10, 20, 30); Y-up must be (10, 30, -20).
        // A 0x4160 local matrix with a large translation must NOT shift the vertices (they are already world space).
        Vector3[] vertices = [new(0, 0, 0), new(10, 0, 0), new(10, 20, 30)];
        (ushort, ushort, ushort)[] faces = [(0, 1, 2)];
        var data = ThreeDsBuilder.File(
            ThreeDsBuilder.Editor(
                ThreeDsBuilder.MasterScale(0.03937f),
                ThreeDsBuilder.MeshObject("Tower", vertices, faces, localMatrix: ThreeDsBuilder.LocalMatrix(new(500, 500, 500)))));
        var path = Save(data);

        var model = ModelBuilders.Load(path, "3ds");
        var part = Assert.Single(model.Parts);
        AssertClose(new Vector3(0, 0, 0), part.Position(0), 1e-4f);
        AssertClose(new Vector3(10, 0, 0), part.Position(1), 1e-4f);
        AssertClose(new Vector3(10, 30, -20), part.Position(2), 1e-4f);

        // And through GLB (metres): (10, 30, -20) mm -> (0.01, 0.03, -0.02) m -> back to (10, 30, -20) mm.
        var glb = (await RunAsync(path, "glb")).Outputs.Single();
        var reloaded = ModelBuilders.Load(glb, "glb");
        var (min, max) = reloaded.Bounds();
        AssertClose(new Vector3(0, 0, -20), min, 1e-3f);
        AssertClose(new Vector3(10, 30, 0), max, 1e-3f);
    }

    // ───────────────────────── UVs and textures ─────────────────────────

    [Fact]
    public async Task Uvs_and_case_insensitive_texture_next_to_model_are_carried_over()
    {
        var folder = fx.NewFolder();
        var checker = ModelBuilders.Checker();
        File.WriteAllBytes(Path.Combine(folder, "checker.png"), checker);

        Vector3[] vertices = [new(0, 0, 0), new(20, 0, 0), new(20, 0, 20), new(0, 0, 20)];
        Vector2[] uvs = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        (ushort, ushort, ushort)[] faces = [(0, 1, 2), (0, 2, 3)];

        var data = ThreeDsBuilder.File(
            ThreeDsBuilder.Editor(
                ThreeDsBuilder.Material("TexMat", diffuseBytes: (255, 255, 255), textureName: "CHECKER.PNG"),
                ThreeDsBuilder.MeshObject("Quad", vertices, faces, uvs: uvs, materialGroups: [("TexMat", [0, 1])])));
        var input = Save(data, "quad.3ds", folder);

        var glb = (await RunAsync(input, "glb")).Outputs.Single();
        var model = ModelBuilders.Load(glb, "glb");
        Assert.Equal(checker, Assert.Single(model.Materials).BaseColorTexture?.Data);
        var part = Assert.Single(model.Parts);
        Assert.NotNull(part.TexCoords);
        Assert.Equal(4, part.VertexCount);
        Assert.Equal(new Vector2(0, 0), part.TexCoord(0));
        Assert.Equal(new Vector2(1, 1), part.TexCoord(2));

        var objJob = await RunAsync(input, "obj");
        Assert.Contains(objJob.Outputs, o => o.EndsWith(".png", StringComparison.OrdinalIgnoreCase));
        var mtl = File.ReadAllText(objJob.Outputs.Single(o => o.EndsWith(".mtl", StringComparison.Ordinal)));
        Assert.Contains("map_Kd", mtl);
    }

    [Fact]
    public void Texture_names_that_climb_out_or_are_rooted_are_not_loaded()
    {
        var parent = fx.NewFolder();
        var child = Path.Combine(parent, "sub");
        Directory.CreateDirectory(child);
        var secret = ModelBuilders.Checker();
        File.WriteAllBytes(Path.Combine(parent, "secret.png"), secret);
        File.WriteAllBytes(Path.Combine(child, "secret.png"), secret);

        foreach (var badPath in new[] { @"..\secret.png", "../secret.png", Path.Combine(parent, "secret.png"), @"\\server\share\secret.png" })
        {
            Vector3[] vertices = [new(0, 0, 0), new(10, 0, 0), new(0, 10, 0)];
            var data = ThreeDsBuilder.File(
                ThreeDsBuilder.Editor(
                    ThreeDsBuilder.Material("BadTex", diffuseBytes: (200, 200, 200), textureName: badPath),
                    ThreeDsBuilder.MeshObject("Tri", vertices, [(0, 1, 2)], materialGroups: [("BadTex", [0])])));
            var model = ThreeDsFormat.Read(data, child, CancellationToken.None);
            Assert.Null(Assert.Single(model.Materials).BaseColorTexture);
        }
    }

    // ───────────────────────── Smoothing groups ─────────────────────────

    [Fact]
    public void Smoothing_groups_split_normals_at_hard_edges_and_share_smooth_edges()
    {
        // Two triangles meeting at edge (10, 0, 0)-(10, 10, 0) at 90 degrees (in Z-up):
        // face 0 lies in XY plane (normal +Z -> Y-up +Y); face 1 rises in Z (normal +X -> Y-up +X).
        Vector3[] vertices = [new(0, 0, 0), new(10, 0, 0), new(10, 10, 0), new(10, 0, -10)];
        (ushort, ushort, ushort)[] faces = [(0, 1, 2), (1, 3, 2)];

        // Disjoint groups (1 vs 2): hard edge at shared vertices 1 and 2 -> 6 vertices, distinct orthogonal normals.
        var hard = ThreeDsFormat.Read(
            ThreeDsBuilder.File(ThreeDsBuilder.Editor(
                ThreeDsBuilder.MeshObject("Hard", vertices, faces, smoothing: [1u, 2u]))),
            fx.NewFolder(), CancellationToken.None);
        var hardPart = Assert.Single(hard.Parts);
        Assert.NotNull(hardPart.Normals);
        Assert.Equal(6, hardPart.VertexCount);
        AssertClose(Vector3.UnitY, hardPart.Normal(hardPart.Indices[1]), 1e-4f);
        AssertClose(Vector3.UnitX, hardPart.Normal(hardPart.Indices[3]), 1e-4f);

        // Group 0 (flat): also hard edge, 6 vertices.
        var flat = ThreeDsFormat.Read(
            ThreeDsBuilder.File(ThreeDsBuilder.Editor(
                ThreeDsBuilder.MeshObject("Flat", vertices, faces, smoothing: [0u, 0u]))),
            fx.NewFolder(), CancellationToken.None);
        Assert.Equal(6, Assert.Single(flat.Parts).VertexCount);

        // Intersecting groups (0b11 vs 0b10): shared edge vertices merge -> 4 vertices, averaged diagonal normal.
        var smooth = ThreeDsFormat.Read(
            ThreeDsBuilder.File(ThreeDsBuilder.Editor(
                ThreeDsBuilder.MeshObject("Smooth", vertices, faces, smoothing: [3u, 2u]))),
            fx.NewFolder(), CancellationToken.None);
        var smoothPart = Assert.Single(smooth.Parts);
        Assert.Equal(4, smoothPart.VertexCount);
        var expectedDiag = Vector3.Normalize(Vector3.UnitY + Vector3.UnitX);
        AssertClose(expectedDiag, smoothPart.Normal(smoothPart.Indices[1]), 1e-4f);
        Assert.Equal(smoothPart.Indices[1], smoothPart.Indices[3]);
    }

    // ───────────────────────── Multiple objects & skipped chunks ─────────────────────────

    [Fact]
    public void Two_objects_become_two_parts_and_unknown_chunks_are_skipped()
    {
        var (v1, f1) = ThreeDsBuilder.Cube(new(0, 0, 0), new(10, 10, 10));
        var (v2, f2) = ThreeDsBuilder.Cube(new(20, 0, 0), new(30, 10, 10));
        var data = ThreeDsBuilder.File(
            ThreeDsBuilder.Chunk(0x0002, [3, 0, 0, 0]), // 3DS version
            ThreeDsBuilder.Editor(
                ThreeDsBuilder.Chunk(0x1234, [1, 2, 3, 4, 5]), // unknown editor chunk
                ThreeDsBuilder.Chunk(0x4000, [.. Encoding.ASCII.GetBytes("Sun\0"), .. ThreeDsBuilder.Chunk(0x4600, new byte[12])]), // light
                ThreeDsBuilder.Chunk(0x4000, [.. Encoding.ASCII.GetBytes("Cam\0"), .. ThreeDsBuilder.Chunk(0x4700, new byte[32])]), // camera
                ThreeDsBuilder.MeshObject("BoxA", v1, f1, extraSubChunks: [ThreeDsBuilder.Chunk(0x4199, [9, 8, 7])]),
                ThreeDsBuilder.MeshObject("BoxB", v2, f2)),
            ThreeDsBuilder.Chunk(0xB000, new byte[64])); // keyframer

        var model = ThreeDsFormat.Read(data, fx.NewFolder(), CancellationToken.None);
        Assert.Equal(2, model.Parts.Count);
        Assert.Equal(["BoxA", "BoxB"], model.Parts.Select(p => p.Name).ToArray());
        Assert.Equal(24, model.TriangleCount);
    }

    // ───────────────────────── Preview rendering ─────────────────────────

    [Fact]
    public async Task ThreeDs_renders_a_png_preview_in_the_material_colour()
    {
        var (vertices, faces) = ThreeDsBuilder.Cube(new(0, 0, 0), new(20, 20, 20));
        var data = ThreeDsBuilder.File(
            ThreeDsBuilder.Editor(
                ThreeDsBuilder.Material("Crimson", diffuseBytes: (255, 0, 0)),
                ThreeDsBuilder.MeshObject("Cube", vertices, faces,
                    materialGroups: [("Crimson", [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11])])));
        var png = (await RunAsync(Save(data), "png")).Outputs.Single();

        using var image = new MagickImage(png);
        Assert.Equal(MagickFormat.Png, image.Format);
        var rgba = image.ToByteArray(MagickFormat.Rgba);
        var opaque = 0;
        var reddish = 0;
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 128)
                continue;
            opaque++;
            if (rgba[i] > rgba[i + 1] * 2 && rgba[i] > rgba[i + 2] * 2)
                reddish++;
        }
        Assert.True(opaque > 1000, $"{opaque} opaque pixels");
        Assert.True(reddish > opaque / 2, $"{reddish} of {opaque} pixels are red");
    }

    // ───────────────────────── Refused / damaged files ─────────────────────────

    [Fact]
    public async Task Truncated_bad_index_empty_and_non_3ds_files_are_refused()
    {
        var folder = fx.NewFolder();
        var (vertices, faces) = ThreeDsBuilder.Cube(new(0, 0, 0), new(10, 10, 10));
        var valid = ThreeDsBuilder.File(ThreeDsBuilder.Editor(ThreeDsBuilder.MeshObject("Cube", vertices, faces)));

        // Truncated chunk
        var truncated = Save(valid[..(valid.Length / 2)], "truncated.3ds", folder);
        var f1 = await FailAsync(truncated, "glb");
        Assert.Equal("error.unsupported_source", f1.ErrorKey);
        Assert.Null(f1.ErrorDetail);

        // Out-of-range face vertex index
        var badFaces = ((ushort, ushort, ushort)[])faces.Clone();
        badFaces[0] = (0, 1, 99);
        var badIndex = Save(ThreeDsBuilder.File(ThreeDsBuilder.Editor(ThreeDsBuilder.MeshObject("Bad", vertices, badFaces))), "bad_index.3ds", folder);
        var f2 = await FailAsync(badIndex, "obj");
        Assert.Equal("error.unsupported_source", f2.ErrorKey);
        Assert.Null(f2.ErrorDetail);

        // UV count mismatch
        Vector2[] wrongUvs = [new(0, 0), new(1, 0)];
        var badUv = Save(ThreeDsBuilder.File(ThreeDsBuilder.Editor(ThreeDsBuilder.MeshObject("BadUv", vertices, faces, uvs: wrongUvs))), "bad_uv.3ds", folder);
        var f3 = await FailAsync(badUv, "glb");
        Assert.Equal("error.unsupported_source", f3.ErrorKey);

        // Empty model (valid 0x4D4D with no triangles)
        var empty = Save(ThreeDsBuilder.File(ThreeDsBuilder.Editor()), "empty.3ds", folder);
        var f4 = await FailAsync(empty, "stl");
        Assert.Equal("error.unsupported_source", f4.ErrorKey);

        // Fake Nintendo 3DS ROM (NCSD header at offset 0x100)
        var rom = new byte[512];
        "NCSD"u8.CopyTo(rom.AsSpan(0x100));
        var romPath = Save(rom, "game.3ds", folder);
        var f5 = await FailAsync(romPath, "obj");
        Assert.Equal("error.unsupported_source", f5.ErrorKey);

        // Bogus file starting with 0x4D4D whose main chunk length is wildly smaller than the file
        var bogus = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(bogus, 0x4D4D);
        BinaryPrimitives.WriteUInt32LittleEndian(bogus.AsSpan(2), 12);
        var bogusPath = Save(bogus, "bogus.3ds", folder);
        var f6 = await FailAsync(bogusPath, "glb");
        Assert.Equal("error.unsupported_source", f6.ErrorKey);
    }

    [Fact]
    public void Every_prefix_truncation_reads_or_refuses_cleanly()
    {
        var (vertices, faces) = ThreeDsBuilder.Cube(new(0, 0, 0), new(10, 10, 10));
        Vector2[] uvs = [.. Enumerable.Range(0, vertices.Length).Select(i => new Vector2(i / 8f, 0.5f))];
        uint[] smoothing = [1, 1, 2, 2, 4, 4, 8, 8, 16, 16, 32, 32];
        var whole = ThreeDsBuilder.File(
            ThreeDsBuilder.Editor(
                ThreeDsBuilder.Material("Red", diffuseBytes: (255, 0, 0), transparencyFloat: 25f),
                ThreeDsBuilder.MeshObject("Cube", vertices, faces, uvs: uvs, smoothing: smoothing,
                    materialGroups: [("Red", [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11])])));

        var folder = fx.NewFolder();
        for (var length = 0; length < whole.Length; length++)
        {
            var ex = Assert.Throws<ConversionRefusedException>(() =>
                ThreeDsFormat.Read(whole[..length], folder, CancellationToken.None));
            Assert.Equal("error.unsupported_source", ex.ErrorKey);
        }
    }

    // ───────────────────────── Minimal 3DS chunk builder ─────────────────────────

    private static class ThreeDsBuilder
    {
        public static byte[] Chunk(ushort id, params byte[][] parts)
        {
            var payloadLength = parts.Sum(p => p.Length);
            var bytes = new byte[6 + payloadLength];
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, id);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), (uint)bytes.Length);
            var pos = 6;
            foreach (var part in parts)
            {
                part.CopyTo(bytes, pos);
                pos += part.Length;
            }
            return bytes;
        }

        public static byte[] File(params byte[][] children) => Chunk(0x4D4D, children);

        public static byte[] Editor(params byte[][] children) => Chunk(0x3D3D, children);

        public static byte[] MasterScale(float scale)
        {
            var payload = new byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(payload, scale);
            return Chunk(0x0100, payload);
        }

        public static byte[] LocalMatrix(Vector3 origin)
        {
            var payload = new byte[48];
            // Identity 3×3 axes + translation row
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(0), 1);
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(16), 1);
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(32), 1);
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(36), origin.X);
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(40), origin.Y);
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(44), origin.Z);
            return Chunk(0x4160, payload);
        }

        public static byte[] Material(
            string name,
            (byte R, byte G, byte B)? diffuseBytes = null,
            (byte R, byte G, byte B)? gammaBytes = null,
            Vector3? diffuseFloat = null,
            ushort? transparencyInt = null,
            float? transparencyFloat = null,
            string? textureName = null)
        {
            var children = new List<byte[]> { Chunk(0xA000, NullTerm(name)) };

            var colorParts = new List<byte[]>();
            if (gammaBytes is { } gb)
                colorParts.Add(Chunk(0x0012, [gb.R, gb.G, gb.B]));
            if (diffuseBytes is { } db)
                colorParts.Add(Chunk(0x0011, [db.R, db.G, db.B]));
            if (diffuseFloat is { } df)
            {
                var buf = new byte[12];
                BinaryPrimitives.WriteSingleLittleEndian(buf, df.X);
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(4), df.Y);
                BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(8), df.Z);
                colorParts.Add(Chunk(0x0010, buf));
            }
            if (colorParts.Count > 0)
                children.Add(Chunk(0xA020, [.. colorParts]));

            if (transparencyInt is { } ti)
            {
                var buf = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(buf, ti);
                children.Add(Chunk(0xA050, Chunk(0x0030, buf)));
            }
            else if (transparencyFloat is { } tf)
            {
                var buf = new byte[4];
                BinaryPrimitives.WriteSingleLittleEndian(buf, tf);
                children.Add(Chunk(0xA050, Chunk(0x0031, buf)));
            }

            if (textureName is not null)
                children.Add(Chunk(0xA200, Chunk(0xA300, NullTerm(textureName))));

            return Chunk(0xAFFF, [.. children]);
        }

        public static byte[] MeshObject(
            string name,
            Vector3[] vertices,
            (ushort A, ushort B, ushort C)[] faces,
            Vector2[]? uvs = null,
            uint[]? smoothing = null,
            (string Material, ushort[] Faces)[]? materialGroups = null,
            byte[]? localMatrix = null,
            byte[][]? extraSubChunks = null)
        {
            var meshChildren = new List<byte[]>
            {
                VertexList(vertices),
                FaceList(faces, smoothing, materialGroups),
            };
            if (uvs is not null)
                meshChildren.Add(TexCoords(uvs));
            if (localMatrix is not null)
                meshChildren.Add(localMatrix);
            if (extraSubChunks is not null)
                meshChildren.AddRange(extraSubChunks);
            return Chunk(0x4000, NullTerm(name), Chunk(0x4100, [.. meshChildren]));
        }

        private static byte[] VertexList(Vector3[] vertices)
        {
            var payload = new byte[2 + vertices.Length * 12];
            BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)vertices.Length);
            for (var i = 0; i < vertices.Length; i++)
            {
                var o = 2 + i * 12;
                BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(o), vertices[i].X);
                BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(o + 4), vertices[i].Y);
                BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(o + 8), vertices[i].Z);
            }
            return Chunk(0x4110, payload);
        }

        private static byte[] TexCoords(Vector2[] uvs)
        {
            var payload = new byte[2 + uvs.Length * 8];
            BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)uvs.Length);
            for (var i = 0; i < uvs.Length; i++)
            {
                var o = 2 + i * 8;
                BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(o), uvs[i].X);
                BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(o + 4), uvs[i].Y);
            }
            return Chunk(0x4140, payload);
        }

        private static byte[] FaceList(
            (ushort A, ushort B, ushort C)[] faces,
            uint[]? smoothing,
            (string Material, ushort[] Faces)[]? materialGroups)
        {
            var payload = new byte[2 + faces.Length * 8];
            BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)faces.Length);
            for (var i = 0; i < faces.Length; i++)
            {
                var o = 2 + i * 8;
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(o), faces[i].A);
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(o + 2), faces[i].B);
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(o + 4), faces[i].C);
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(o + 6), 0x0007);
            }

            var parts = new List<byte[]> { payload };
            if (materialGroups is not null)
            {
                foreach (var (mat, indices) in materialGroups)
                {
                    var nameBytes = NullTerm(mat);
                    var group = new byte[nameBytes.Length + 2 + indices.Length * 2];
                    nameBytes.CopyTo(group, 0);
                    BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(nameBytes.Length), (ushort)indices.Length);
                    for (var i = 0; i < indices.Length; i++)
                        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(nameBytes.Length + 2 + i * 2), indices[i]);
                    parts.Add(Chunk(0x4130, group));
                }
            }
            if (smoothing is not null)
            {
                var smooth = new byte[smoothing.Length * 4];
                for (var i = 0; i < smoothing.Length; i++)
                    BinaryPrimitives.WriteUInt32LittleEndian(smooth.AsSpan(i * 4), smoothing[i]);
                parts.Add(Chunk(0x4150, smooth));
            }
            return Chunk(0x4120, [.. parts]);
        }

        private static byte[] NullTerm(string text) => [.. Encoding.Latin1.GetBytes(text), 0];

        /// <summary>An axis-aligned Z-up box with counter-clockwise outward faces (indices 10, 11 are the +Z top).</summary>
        public static (Vector3[] Vertices, (ushort, ushort, ushort)[] Faces) Cube(Vector3 min, Vector3 max)
        {
            Vector3[] v =
            [
                new(min.X, min.Y, min.Z), // 0
                new(max.X, min.Y, min.Z), // 1
                new(max.X, max.Y, min.Z), // 2
                new(min.X, max.Y, min.Z), // 3
                new(min.X, min.Y, max.Z), // 4
                new(max.X, min.Y, max.Z), // 5
                new(max.X, max.Y, max.Z), // 6
                new(min.X, max.Y, max.Z), // 7
            ];
            (ushort, ushort, ushort)[] f =
            [
                (0, 2, 1), (0, 3, 2), // -Z bottom
                (0, 1, 5), (0, 5, 4), // -Y front
                (1, 2, 6), (1, 6, 5), // +X right
                (2, 3, 7), (2, 7, 6), // +Y back
                (3, 0, 4), (3, 4, 7), // -X left
                (4, 5, 6), (4, 6, 7), // +Z top
            ];
            return (v, f);
        }
    }
}
