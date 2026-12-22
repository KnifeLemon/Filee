// 3D Studio (.3ds, #1895), read only: little-endian chunk tree read in managed code.
// Read: named objects (0x4000) with triangle meshes (0x4100: vertex list 0x4110, face list 0x4120, per-face material
// groups 0x4130, texture coordinates 0x4140 and smoothing groups 0x4150); materials (0xAFFF: name 0xA000, diffuse
// colour 0xA020 from the first linear RGB chunk 0x0011/0x0010, transparency 0xA050 from 0x0030/0x0031, two-sided
// 0xA081, and diffuse texture file name 0xA200/0xA300 looked up case-insensitively inside the model's folder).
// Skipped: keyframer data (0xB000), local coordinate frames (0x4160 — mesh vertices are already in world space),
// master scale (0x0100 — 3DS has no unit tag, so coordinates are read as millimetres like OBJ, STL and PLY),
// cameras, lights and unknown chunks.
// Axes: 3DS is Z up, right-handed; positions and normals are turned to Filee's Y up (x, z, -y).

using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Models3D;

internal static class ThreeDsFormat
{
    private const ushort MainChunk = 0x4D4D;
    private const ushort EditorChunk = 0x3D3D;
    private const ushort ObjectChunk = 0x4000;
    private const ushort TriMeshChunk = 0x4100;
    private const ushort VertexListChunk = 0x4110;
    private const ushort FaceListChunk = 0x4120;
    private const ushort FaceMaterialChunk = 0x4130;
    private const ushort TexCoordsChunk = 0x4140;
    private const ushort SmoothingGroupsChunk = 0x4150;

    private const ushort MaterialChunk = 0xAFFF;
    private const ushort MaterialNameChunk = 0xA000;
    private const ushort MaterialDiffuseChunk = 0xA020;
    private const ushort MaterialTransparencyChunk = 0xA050;
    private const ushort MaterialTwoSidedChunk = 0xA081;
    private const ushort MaterialTextureMapChunk = 0xA200;
    private const ushort TextureFilenameChunk = 0xA300;

    private const ushort ColorFloatChunk = 0x0010;
    private const ushort ColorByteChunk = 0x0011;
    private const ushort ColorLinearByteChunk = 0x0012;
    private const ushort ColorLinearFloatChunk = 0x0013;
    private const ushort PercentIntChunk = 0x0030;
    private const ushort PercentFloatChunk = 0x0031;

    private const int ChunkHeaderSize = 6;

    /// <summary>Tolerance for trailing padding bytes after the main 0x4D4D chunk.</summary>
    private const long MaxTrailingBytes = 64;

    public static Model3D Read(string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Read(stream, directory, progress, cancellationToken);
    }

    /// <summary>Reads a 3DS model from <paramref name="data"/>; texture files are looked for in <paramref name="directory"/>.</summary>
    internal static Model3D Read(byte[] data, string directory, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(data, writable: false);
        return Read(stream, directory, progress: null, cancellationToken);
    }

    /// <summary>Reads a 3DS model from a seekable <paramref name="stream"/>; textures are looked for in <paramref name="directory"/>.</summary>
    internal static Model3D Read(Stream stream, string directory, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var fileLength = stream.Length;
        if (fileLength < ChunkHeaderSize)
            throw Refuse();

        var reader = new ChunkReader(stream, directory);
        var (mainId, mainEnd) = reader.ReadHeader(fileLength);
        if (mainId != MainChunk || fileLength - mainEnd > MaxTrailingBytes)
            throw Refuse();

        var parsedMaterials = new Dictionary<string, Material3D>(StringComparer.OrdinalIgnoreCase);
        var rawMeshes = new List<RawMesh>();

        while (stream.Position < mainEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (id, end) = reader.ReadHeader(mainEnd);
            if (id == EditorChunk)
                reader.ReadEditor(end, parsedMaterials, rawMeshes, progress, mainEnd, cancellationToken);
            else
                stream.Position = end;
        }

        progress?.Report(0.8);
        var model = BuildModel(parsedMaterials, rawMeshes, cancellationToken);
        progress?.Report(1);
        return model;
    }

    /// <summary>
    /// Finds a texture file referenced by a 3DS material inside <paramref name="directory"/> or a folder below it,
    /// matching path segments case-insensitively (3DS texture names are often 8.3 and uppercase). Rooted paths, UNC
    /// paths and paths that climb out (<c>..</c>) are refused.
    /// </summary>
    internal static string? ResolveTexture(string directory, string reference)
    {
        reference = reference.Trim().Trim('"');
        if (reference.Length == 0 || string.IsNullOrEmpty(directory))
            return null;
        if (reference[0] is '/' or '\\' || Path.IsPathRooted(reference) || reference.Contains(':'))
            return null;
        var segments = reference.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return null;
        foreach (var segment in segments)
        {
            if (segment == "..")
                return null;
        }
        try
        {
            var root = Path.GetFullPath(directory);
            if (!Directory.Exists(root))
                return null;
            var current = root;
            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                if (segment == ".")
                    continue;
                var isLast = i == segments.Length - 1;
                var exact = Path.Combine(current, segment);
                if (isLast ? File.Exists(exact) : Directory.Exists(exact))
                {
                    current = exact;
                    continue;
                }
                string? match = null;
                var entries = isLast ? Directory.EnumerateFiles(current) : Directory.EnumerateDirectories(current);
                foreach (var entry in entries)
                {
                    if (string.Equals(Path.GetFileName(entry), segment, StringComparison.OrdinalIgnoreCase))
                    {
                        match = entry;
                        break;
                    }
                }
                if (match is null)
                    return null;
                current = match;
            }
            var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(current);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return full.StartsWith(rootWithSeparator, comparison) && File.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Model3D BuildModel(
        Dictionary<string, Material3D> parsedMaterials,
        List<RawMesh> rawMeshes,
        CancellationToken cancellationToken)
    {
        var model = new Model3D();
        var usedMaterials = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var mesh in rawMeshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var vertices = mesh.Vertices;
            var vertexCount = vertices?.Length ?? 0;
            if (mesh.TexCoords is not null && mesh.TexCoords.Length != vertexCount)
                throw Refuse();

            var faces = mesh.Faces;
            if (faces is null || faces.Length == 0)
                continue;
            var faceCount = faces.Length / 3;
            for (var i = 0; i < faces.Length; i++)
            {
                if (faces[i] >= vertexCount)
                    throw Refuse();
            }

            // Convert Z up to Y up once on the mesh vertices; face and vertex normals inherit the turn.
            var positions = vertices!;
            for (var v = 0; v < vertexCount; v++)
                positions[v] = MeshMath.ToYUp(positions[v]);

            var faceMaterials = new int[faceCount];
            Array.Fill(faceMaterials, -1);
            foreach (var (materialName, groupFaces) in mesh.MaterialGroups)
            {
                var materialIndex = MaterialIndex(model, parsedMaterials, usedMaterials, materialName);
                foreach (var face in groupFaces)
                    faceMaterials[face] = materialIndex;
            }

            var uvs = mesh.TexCoords;
            var smoothing = mesh.SmoothingGroups;
            Vector3[]? faceNormals = null;
            int[]? head = null;
            int[]? incidentFaces = null;
            if (smoothing is not null)
                BuildSmoothingAdjacency(positions, faces, faceCount, out faceNormals, out head, out incidentFaces);

            var partName = mesh.Name.Length > 0 ? mesh.Name : "3DS";
            var parts = new Dictionary<int, PartBuilder>();
            for (var f = 0; f < faceCount; f++)
            {
                if ((f & 0x3FFF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                var material = faceMaterials[f];
                if (!parts.TryGetValue(material, out var builder))
                {
                    builder = new PartBuilder(new MeshPart
                    {
                        Name = partName,
                        Material = material,
                        Normals = smoothing is not null ? [] : null,
                        TexCoords = uvs is not null ? [] : null,
                    }, vertexCount, smoothing is not null);
                    parts[material] = builder;
                }

                var a = faces[f * 3];
                var b = faces[f * 3 + 1];
                var c = faces[f * 3 + 2];
                if (smoothing is not null)
                {
                    var group = smoothing[f];
                    var na = CornerNormal(a, f, group, smoothing, faceNormals!, head!, incidentFaces!);
                    var nb = CornerNormal(b, f, group, smoothing, faceNormals!, head!, incidentFaces!);
                    var nc = CornerNormal(c, f, group, smoothing, faceNormals!, head!, incidentFaces!);
                    builder.Part.AddTriangle(
                        builder.VertexWithNormal(a, positions[a], na, uvs is null ? null : uvs[a]),
                        builder.VertexWithNormal(b, positions[b], nb, uvs is null ? null : uvs[b]),
                        builder.VertexWithNormal(c, positions[c], nc, uvs is null ? null : uvs[c]));
                }
                else
                {
                    builder.Part.AddTriangle(
                        builder.Vertex(a, positions[a], uvs is null ? null : uvs[a]),
                        builder.Vertex(b, positions[b], uvs is null ? null : uvs[b]),
                        builder.Vertex(c, positions[c], uvs is null ? null : uvs[c]));
                }
            }

            foreach (var builder in parts.Values)
                model.Parts.Add(builder.Part);
        }

        model.Parts.RemoveAll(p => p.TriangleCount == 0);
        if (model.Parts.Count == 0)
            throw Refuse();
        return model;
    }

    private static int MaterialIndex(
        Model3D model,
        Dictionary<string, Material3D> parsedMaterials,
        Dictionary<string, int> usedMaterials,
        string name)
    {
        if (usedMaterials.TryGetValue(name, out var index))
            return index;
        var material = parsedMaterials.TryGetValue(name, out var defined)
            ? defined
            : new Material3D { Name = name, BaseColor = new Vector4(0.8f, 0.8f, 0.8f, 1) };
        index = model.Materials.Count;
        model.Materials.Add(material);
        usedMaterials[name] = index;
        return index;
    }

    /// <summary>
    /// Builds area-weighted face normals and a flat vertex-to-face CSR table (no per-vertex list allocations).
    /// </summary>
    private static void BuildSmoothingAdjacency(
        Vector3[] positions,
        ushort[] faces,
        int faceCount,
        out Vector3[] faceNormals,
        out int[] head,
        out int[] incidentFaces)
    {
        var vertexCount = positions.Length;
        faceNormals = new Vector3[faceCount];
        head = new int[vertexCount + 1];
        for (var f = 0; f < faceCount; f++)
        {
            var a = faces[f * 3];
            var b = faces[f * 3 + 1];
            var c = faces[f * 3 + 2];
            faceNormals[f] = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            head[a + 1]++;
            head[b + 1]++;
            head[c + 1]++;
        }
        for (var v = 1; v <= vertexCount; v++)
            head[v] += head[v - 1];

        var cursor = new int[vertexCount];
        Array.Copy(head, cursor, vertexCount);
        incidentFaces = new int[faceCount * 3];
        for (var f = 0; f < faceCount; f++)
        {
            incidentFaces[cursor[faces[f * 3]]++] = f;
            incidentFaces[cursor[faces[f * 3 + 1]]++] = f;
            incidentFaces[cursor[faces[f * 3 + 2]]++] = f;
        }
    }

    /// <summary>
    /// Normal for vertex <paramref name="vertex"/> on <paramref name="face"/>: flat when <paramref name="group"/> is 0,
    /// else the area-weighted sum of every incident face whose smoothing mask intersects <paramref name="group"/>.
    /// </summary>
    private static Vector3 CornerNormal(
        int vertex,
        int face,
        uint group,
        uint[] smoothing,
        Vector3[] faceNormals,
        int[] head,
        int[] incidentFaces)
    {
        Vector3 sum;
        if (group == 0)
        {
            sum = faceNormals[face];
        }
        else
        {
            sum = Vector3.Zero;
            var start = head[vertex];
            var end = head[vertex + 1];
            var previous = -1;
            for (var i = start; i < end; i++)
            {
                var other = incidentFaces[i];
                if (other == previous)
                    continue;
                previous = other;
                if ((smoothing[other] & group) != 0)
                    sum += faceNormals[other];
            }
        }
        var length = sum.Length();
        var normal = length > 0 && float.IsFinite(length) ? sum / length : Vector3.UnitY;
        return normal + Vector3.Zero; // normalize -0 to +0 for consistent vertex deduplication
    }

    private static ConversionRefusedException Refuse() => new("error.unsupported_source");

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private sealed class RawMesh(string name)
    {
        public string Name { get; } = name;
        public Vector3[]? Vertices { get; set; }
        public Vector2[]? TexCoords { get; set; }
        public ushort[]? Faces { get; set; }
        public uint[]? SmoothingGroups { get; set; }
        public List<(string Material, ushort[] Faces)> MaterialGroups { get; } = [];
    }

    /// <summary>Collects the vertices of one output part, splitting corners whose normals differ.</summary>
    private sealed class PartBuilder
    {
        private readonly int[]? _flatMap;
        private readonly Dictionary<(int, Vector3), int>? _normalMap;

        public MeshPart Part { get; }

        public PartBuilder(MeshPart part, int sourceVertexCount, bool withNormals)
        {
            Part = part;
            if (withNormals)
            {
                _normalMap = [];
            }
            else
            {
                _flatMap = new int[sourceVertexCount];
                Array.Fill(_flatMap, -1);
            }
        }

        public int Vertex(int sourceIndex, Vector3 position, Vector2? uv)
        {
            var existing = _flatMap![sourceIndex];
            if (existing >= 0)
                return existing;
            var index = Part.AddVertex(position, uv: uv);
            _flatMap[sourceIndex] = index;
            return index;
        }

        public int VertexWithNormal(int sourceIndex, Vector3 position, Vector3 normal, Vector2? uv)
        {
            var key = (sourceIndex, normal);
            if (_normalMap!.TryGetValue(key, out var existing))
                return existing;
            var index = Part.AddVertex(position, normal, uv);
            _normalMap[key] = index;
            return index;
        }
    }

    /// <summary>Sequential reader over a seekable 3DS stream, reusing one scratch buffer for bulk chunk arrays.</summary>
    private sealed class ChunkReader(Stream stream, string directory)
    {
        private readonly Dictionary<string, Texture3D?> _textures = new(StringComparer.OrdinalIgnoreCase);
        private byte[] _buffer = [];

        public (ushort Id, long End) ReadHeader(long parentEnd)
        {
            var start = stream.Position;
            if (start + ChunkHeaderSize > parentEnd)
                throw Refuse();
            Span<byte> header = stackalloc byte[ChunkHeaderSize];
            ReadExactly(header);
            var id = BinaryPrimitives.ReadUInt16LittleEndian(header);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(header[2..]);
            if (length < ChunkHeaderSize)
                throw Refuse();
            var end = start + length;
            if (end > parentEnd)
                throw Refuse();
            return (id, end);
        }

        public void ReadEditor(
            long editorEnd,
            Dictionary<string, Material3D> materials,
            List<RawMesh> meshes,
            IProgress<double>? progress,
            long totalLength,
            CancellationToken cancellationToken)
        {
            var scale = Math.Max(1L, totalLength);
            while (stream.Position < editorEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(0.8 * stream.Position / scale);
                var (id, end) = ReadHeader(editorEnd);
                switch (id)
                {
                    case MaterialChunk:
                        var material = ReadMaterial(end, cancellationToken);
                        materials[material.Name] = material;
                        break;
                    case ObjectChunk:
                        ReadObject(end, meshes, cancellationToken);
                        break;
                    default:
                        stream.Position = end;
                        break;
                }
            }
        }

        private Material3D ReadMaterial(long matEnd, CancellationToken cancellationToken)
        {
            var name = "";
            Vector3? diffuseLinear = null;
            Vector3? diffuseGamma = null;
            var opacity = 1f;
            var doubleSided = false;
            string? textureReference = null;

            while (stream.Position < matEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (id, end) = ReadHeader(matEnd);
                switch (id)
                {
                    case MaterialNameChunk:
                        name = ReadNullTerminatedString(end);
                        stream.Position = end;
                        break;
                    case MaterialDiffuseChunk:
                        ReadColor(end, ref diffuseLinear, ref diffuseGamma);
                        break;
                    case MaterialTransparencyChunk:
                        if (ReadPercent(end) is { } transparency)
                            opacity = Math.Clamp(1f - transparency, 0f, 1f);
                        break;
                    case MaterialTwoSidedChunk:
                        doubleSided = true;
                        stream.Position = end;
                        break;
                    case MaterialTextureMapChunk:
                        textureReference ??= ReadTextureMap(end);
                        stream.Position = end;
                        break;
                    default:
                        stream.Position = end;
                        break;
                }
            }

            var rgb = diffuseLinear ?? diffuseGamma ?? new Vector3(0.8f);
            return new Material3D
            {
                Name = name,
                BaseColor = new Vector4(Vector3.Clamp(rgb, Vector3.Zero, Vector3.One), opacity),
                BaseColorTexture = textureReference is null ? null : LoadTexture(textureReference),
                DoubleSided = doubleSided,
            };
        }

        private void ReadColor(long colorEnd, ref Vector3? linear, ref Vector3? gamma)
        {
            Span<byte> bytes = stackalloc byte[12];
            while (stream.Position < colorEnd)
            {
                var (id, end) = ReadHeader(colorEnd);
                var payload = end - stream.Position;
                switch (id)
                {
                    case ColorFloatChunk:
                        if (payload != 12)
                            throw Refuse();
                        ReadExactly(bytes);
                        var f = new Vector3(
                            BinaryPrimitives.ReadSingleLittleEndian(bytes),
                            BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
                            BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));
                        if (!IsFinite(f))
                            throw Refuse();
                        linear ??= f;
                        break;
                    case ColorByteChunk:
                        if (payload != 3)
                            throw Refuse();
                        ReadExactly(bytes[..3]);
                        linear ??= new Vector3(bytes[0] / 255f, bytes[1] / 255f, bytes[2] / 255f);
                        break;
                    case ColorLinearByteChunk:
                        if (payload != 3)
                            throw Refuse();
                        ReadExactly(bytes[..3]);
                        gamma ??= new Vector3(
                            MeshMath.SrgbToLinear(bytes[0] / 255f),
                            MeshMath.SrgbToLinear(bytes[1] / 255f),
                            MeshMath.SrgbToLinear(bytes[2] / 255f));
                        break;
                    case ColorLinearFloatChunk:
                        if (payload != 12)
                            throw Refuse();
                        ReadExactly(bytes);
                        var g = new Vector3(
                            BinaryPrimitives.ReadSingleLittleEndian(bytes),
                            BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
                            BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));
                        if (!IsFinite(g))
                            throw Refuse();
                        g = Vector3.Clamp(g, Vector3.Zero, Vector3.One);
                        gamma ??= new Vector3(MeshMath.SrgbToLinear(g.X), MeshMath.SrgbToLinear(g.Y), MeshMath.SrgbToLinear(g.Z));
                        break;
                    default:
                        stream.Position = end;
                        break;
                }
            }
        }

        private float? ReadPercent(long percentEnd)
        {
            float? result = null;
            Span<byte> bytes = stackalloc byte[4];
            while (stream.Position < percentEnd)
            {
                var (id, end) = ReadHeader(percentEnd);
                var payload = end - stream.Position;
                switch (id)
                {
                    case PercentIntChunk:
                        if (payload != 2)
                            throw Refuse();
                        ReadExactly(bytes[..2]);
                        result ??= Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(bytes) / 100f, 0f, 1f);
                        break;
                    case PercentFloatChunk:
                        if (payload != 4)
                            throw Refuse();
                        ReadExactly(bytes);
                        var value = BinaryPrimitives.ReadSingleLittleEndian(bytes);
                        if (!float.IsFinite(value))
                            throw Refuse();
                        var fraction = value > 1f ? value / 100f : value;
                        result ??= Math.Clamp(fraction, 0f, 1f);
                        break;
                    default:
                        stream.Position = end;
                        break;
                }
            }
            return result;
        }

        private string? ReadTextureMap(long mapEnd)
        {
            string? filename = null;
            while (stream.Position < mapEnd)
            {
                var (id, end) = ReadHeader(mapEnd);
                if (id == TextureFilenameChunk && filename is null)
                {
                    filename = ReadNullTerminatedString(end);
                    stream.Position = end;
                }
                else
                {
                    stream.Position = end;
                }
            }
            return filename;
        }

        private Texture3D? LoadTexture(string reference)
        {
            if (_textures.TryGetValue(reference, out var cached))
                return cached;
            Texture3D? loaded = null;
            if (ResolveTexture(directory, reference) is { } file)
            {
                var bytes = File.ReadAllBytes(file);
                loaded = new Texture3D(bytes, Texture3D.Sniff(bytes, Path.GetExtension(file)), Path.GetFileNameWithoutExtension(file));
            }
            _textures[reference] = loaded;
            return loaded;
        }

        private void ReadObject(long objectEnd, List<RawMesh> meshes, CancellationToken cancellationToken)
        {
            var name = ReadNullTerminatedString(objectEnd);
            while (stream.Position < objectEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (id, end) = ReadHeader(objectEnd);
                if (id == TriMeshChunk)
                    meshes.Add(ReadTriMesh(name, end, cancellationToken));
                else
                    stream.Position = end;
            }
        }

        private RawMesh ReadTriMesh(string name, long meshEnd, CancellationToken cancellationToken)
        {
            var mesh = new RawMesh(name);
            while (stream.Position < meshEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (id, end) = ReadHeader(meshEnd);
                switch (id)
                {
                    case VertexListChunk:
                        mesh.Vertices = ReadVertices(end);
                        break;
                    case TexCoordsChunk:
                        mesh.TexCoords = ReadTexCoords(end);
                        break;
                    case FaceListChunk:
                        ReadFaceList(end, mesh, cancellationToken);
                        break;
                    default:
                        stream.Position = end;
                        break;
                }
            }
            return mesh;
        }

        private Vector3[] ReadVertices(long chunkEnd)
        {
            var remaining = chunkEnd - stream.Position;
            if (remaining < 2)
                throw Refuse();
            var count = ReadUInt16();
            var byteCount = (long)count * 12;
            if (remaining != 2 + byteCount)
                throw Refuse();
            var data = ReadBuffer((int)byteCount);
            var vertices = new Vector3[count];
            for (var i = 0; i < count; i++)
            {
                var offset = i * 12;
                var v = new Vector3(
                    BinaryPrimitives.ReadSingleLittleEndian(data[offset..]),
                    BinaryPrimitives.ReadSingleLittleEndian(data[(offset + 4)..]),
                    BinaryPrimitives.ReadSingleLittleEndian(data[(offset + 8)..]));
                if (!IsFinite(v))
                    throw Refuse();
                vertices[i] = v;
            }
            return vertices;
        }

        private Vector2[] ReadTexCoords(long chunkEnd)
        {
            var remaining = chunkEnd - stream.Position;
            if (remaining < 2)
                throw Refuse();
            var count = ReadUInt16();
            var byteCount = (long)count * 8;
            if (remaining != 2 + byteCount)
                throw Refuse();
            var data = ReadBuffer((int)byteCount);
            var uvs = new Vector2[count];
            for (var i = 0; i < count; i++)
            {
                var offset = i * 8;
                var u = BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
                var v = BinaryPrimitives.ReadSingleLittleEndian(data[(offset + 4)..]);
                if (!float.IsFinite(u) || !float.IsFinite(v))
                    throw Refuse();
                uvs[i] = new Vector2(u, v);
            }
            return uvs;
        }

        private void ReadFaceList(long chunkEnd, RawMesh mesh, CancellationToken cancellationToken)
        {
            var remaining = chunkEnd - stream.Position;
            if (remaining < 2)
                throw Refuse();
            var faceCount = ReadUInt16();
            var faceBytes = (long)faceCount * 8;
            if (remaining < 2 + faceBytes)
                throw Refuse();

            var data = ReadBuffer((int)faceBytes);
            var faces = new ushort[faceCount * 3];
            for (var f = 0; f < faceCount; f++)
            {
                var offset = f * 8;
                faces[f * 3] = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
                faces[f * 3 + 1] = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 2)..]);
                faces[f * 3 + 2] = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 4)..]);
                // offset + 6 is the 2-byte face flags word (edge visibility / wrap), not needed for triangles.
            }
            mesh.Faces = faces;

            while (stream.Position < chunkEnd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (id, end) = ReadHeader(chunkEnd);
                switch (id)
                {
                    case FaceMaterialChunk:
                        var materialName = ReadNullTerminatedString(end);
                        var left = end - stream.Position;
                        if (left < 2)
                            throw Refuse();
                        var entryCount = ReadUInt16();
                        var entryBytes = (long)entryCount * 2;
                        if (left != 2 + entryBytes)
                            throw Refuse();
                        var indexData = ReadBuffer((int)entryBytes);
                        var groupFaces = new ushort[entryCount];
                        for (var i = 0; i < entryCount; i++)
                        {
                            var faceIndex = BinaryPrimitives.ReadUInt16LittleEndian(indexData[(i * 2)..]);
                            if (faceIndex >= faceCount)
                                throw Refuse();
                            groupFaces[i] = faceIndex;
                        }
                        mesh.MaterialGroups.Add((materialName, groupFaces));
                        break;
                    case SmoothingGroupsChunk:
                        var smoothBytes = end - stream.Position;
                        if (smoothBytes != (long)faceCount * 4)
                            throw Refuse();
                        var smoothData = ReadBuffer((int)smoothBytes);
                        var smoothing = new uint[faceCount];
                        for (var f = 0; f < faceCount; f++)
                            smoothing[f] = BinaryPrimitives.ReadUInt32LittleEndian(smoothData[(f * 4)..]);
                        mesh.SmoothingGroups = smoothing;
                        break;
                    default:
                        stream.Position = end;
                        break;
                }
            }
        }

        private ushort ReadUInt16()
        {
            Span<byte> bytes = stackalloc byte[2];
            ReadExactly(bytes);
            return BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        }

        private string ReadNullTerminatedString(long limit)
        {
            var max = (int)Math.Min(limit - stream.Position, 4096);
            if (max <= 0)
                throw Refuse();
            var start = stream.Position;
            var span = ReadBuffer(max);
            var nul = span.IndexOf((byte)0);
            if (nul < 0)
                throw Refuse();
            stream.Position = start + nul + 1;
            return Encoding.Latin1.GetString(span[..nul]);
        }

        private ReadOnlySpan<byte> ReadBuffer(int count)
        {
            if (count == 0)
                return [];
            if (_buffer.Length < count)
                _buffer = new byte[count];
            var slice = _buffer.AsSpan(0, count);
            ReadExactly(slice);
            return slice;
        }

        private void ReadExactly(Span<byte> destination)
        {
            var read = stream.ReadAtLeast(destination, destination.Length, throwOnEndOfStream: false);
            if (read != destination.Length)
                throw Refuse();
        }
    }
}
