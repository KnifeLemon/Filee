// COLLADA (.dae, #2639), read only. Follow the active visual scene: SketchUp puts reusable components in
// library_nodes and binds materials at each geometry instance. Keep triangle meshes, not animation or controllers.

using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;

namespace Filee.Engines.Models3D;

internal sealed class ColladaFormat
{
    private readonly XNamespace _ns;
    private readonly string _directory;
    private readonly CancellationToken _token;
    private readonly Model3D _model = new();
    private readonly Dictionary<string, XElement> _ids = [];
    private readonly Dictionary<XElement, float[]> _arrays = [];
    private readonly Dictionary<XElement, MeshPart> _meshes = [];
    private readonly Dictionary<XElement, int> _materials = [];
    private readonly Dictionary<string, Texture3D?> _textures = [];

    // Bound the expanded model as well as the XML: a small component can be instanced many times.
    private int _remainingElements = 500_000;
    private int _remainingIndices = 6_000_000;
    private long _remainingTextureBytes = 128 * 1024 * 1024;

    private ColladaFormat(XElement root, string directory, CancellationToken token)
    {
        _ns = root.Name.Namespace;
        _directory = directory;
        _token = token;
        foreach (var element in root.Descendants())
        {
            if (--_remainingElements < 0)
                throw Refuse();
            if ((_remainingElements & 4095) == 0)
                _token.ThrowIfCancellationRequested();
            if (element.Name.Namespace == _ns && element.Attribute("id") is { } id && !_ids.TryAdd(id.Value, element))
                throw Refuse();
        }
    }

    /// <summary>Reads static COLLADA meshes in millimetres with Y up.</summary>
    public static Model3D Read(string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var file = File.OpenRead(path);
            using var xml = XmlReader.Create(file, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 64 * 1024 * 1024,
            });
            var root = XElement.Load(xml);
            if (root.Name.LocalName != "COLLADA" || root.Name.NamespaceName is not
                ("http://www.collada.org/2005/11/COLLADASchema" or "http://www.collada.org/2008/03/COLLADASchema"))
                throw Refuse();
            var reader = new ColladaFormat(root, Path.GetDirectoryName(Path.GetFullPath(path))!, cancellationToken);
            progress?.Report(0.25);
            reader.ReadScene(root);
            progress?.Report(1);
            return reader._model;
        }
        catch (Exception ex) when (ex is XmlException or FormatException or OverflowException)
        {
            throw Refuse();
        }
    }

    private static ConversionRefusedException Refuse() => new("error.unsupported_source");

    private XElement? FindReference(XAttribute? reference, string kind) =>
        reference?.Value is ['#', .. var id] && _ids.TryGetValue(id, out var element) && element.Name == _ns + kind
            ? element : null;

    private XElement Resolve(XAttribute? reference, string kind) => FindReference(reference, kind) ?? throw Refuse();

    private void ReadScene(XElement root)
    {
        var asset = root.Element(_ns + "asset");
        var scale = ((float?)asset?.Element(_ns + "unit")?.Attribute("meter") ?? 1) * 1000;
        if (!float.IsFinite(scale) || scale <= 0)
            throw Refuse();
        var axes = asset?.Element(_ns + "up_axis")?.Value.Trim() switch
        {
            null or "Y_UP" => Matrix4x4.Identity,
            "Z_UP" => MeshMath.ZUpToYUp,
            "X_UP" => Matrix4x4.CreateRotationZ(MathF.PI / 2),
            _ => throw Refuse(),
        };
        var scene = root.Element(_ns + "scene")?.Element(_ns + "instance_visual_scene");
        Visit(Resolve(scene?.Attribute("url"), "visual_scene"), Matrix4x4.CreateScale(scale) * axes, 0);
        if (_model.TriangleCount == 0)
            throw Refuse();
    }

    private void Visit(XElement node, Matrix4x4 world, int depth)
    {
        _token.ThrowIfCancellationRequested();
        if (depth > 64)
            throw Refuse();
        foreach (var child in node.Elements())
        {
            if (--_remainingElements < 0)
                throw Refuse();
            if (child.Name.Namespace != _ns)
                continue;
            switch (child.Name.LocalName)
            {
                // COLLADA post-multiplies column-vector transforms in document order. System.Numerics uses rows.
                case "matrix":
                    var m = Numbers<float>(child, 16);
                    world = new Matrix4x4(
                        m[0], m[4], m[8], m[12],
                        m[1], m[5], m[9], m[13],
                        m[2], m[6], m[10], m[14],
                        m[3], m[7], m[11], m[15]) * world;
                    break;
                case "translate":
                    var t = Numbers<float>(child, 3);
                    world = Matrix4x4.CreateTranslation(t[0], t[1], t[2]) * world;
                    break;
                case "scale":
                    var s = Numbers<float>(child, 3);
                    world = Matrix4x4.CreateScale(s[0], s[1], s[2]) * world;
                    break;
                case "rotate":
                    var r = Numbers<float>(child, 4);
                    var axis = Vector3.Normalize(new Vector3(r[0], r[1], r[2]));
                    world = Matrix4x4.CreateFromAxisAngle(axis, r[3] * (MathF.PI / 180)) * world;
                    break;
                case "node":
                    Visit(child, world, depth + 1);
                    break;
                case "instance_node":
                    Visit(Resolve(child.Attribute("url"), "node"), world, depth + 1);
                    break;
                case "instance_geometry":
                    AddGeometry(child, world);
                    break;
                case "skew" or "lookat" or "instance_controller":
                    throw Refuse();
            }
        }
    }

    private void AddGeometry(XElement instance, Matrix4x4 world)
    {
        var geometry = Resolve(instance.Attribute("url"), "geometry");
        var mesh = geometry.Element(_ns + "mesh") ?? throw Refuse();
        var bindings = new Dictionary<string, XElement>();
        var materials = instance.Element(_ns + "bind_material")?.Element(_ns + "technique_common");
        foreach (var binding in materials?.Elements(_ns + "instance_material") ?? [])
        {
            if (--_remainingElements < 0)
                throw Refuse();
            if (binding.Attribute("symbol") is { } symbol)
                bindings[symbol.Value] = binding;
        }

        foreach (var faces in mesh.Elements())
        {
            _token.ThrowIfCancellationRequested();
            if (--_remainingElements < 0)
                throw Refuse();
            if (faces.Name.Namespace != _ns || faces.Name.LocalName is "source" or "vertices" or "lines" or "linestrips" or "extra")
                continue;
            if (faces.Name.LocalName is not ("triangles" or "polylist" or "polygons"))
                throw Refuse();

            if (!_meshes.TryGetValue(faces, out var original))
                _meshes[faces] = original = ReadFaces(faces);
            _remainingIndices -= original.Indices.Count;
            if (_remainingIndices < 0)
                throw Refuse();
            var part = new MeshPart
            {
                Name = (string?)geometry.Attribute("name") ?? (string?)geometry.Attribute("id") ?? "",
                Normals = [.. original.Normals!],
                TexCoords = original.TexCoords is null ? null : [.. original.TexCoords],
            };
            part.Positions.AddRange(original.Positions);
            part.Indices.AddRange(original.Indices);
            if (faces.Attribute("material") is { } key && bindings.TryGetValue(key.Value, out var binding) &&
                FindReference(binding.Attribute("target"), "material") is { } material)
                part.Material = Material(material);
            part.Transform(world);
            if (part.Positions.Any(v => !float.IsFinite(v)) || part.Normals.Any(v => !float.IsFinite(v)))
                throw Refuse();
            _model.Parts.Add(part);
        }
    }

    // The offset in a <p> tuple selects an index. The accessor's offset and stride then locate the
    // corresponding record in a float array. Unnamed params occupy space but are not output components.
    private sealed record Input(int Slot, float[] Data, int Start, int Stride, int Count, int X, int Y, int Z)
    {
        public Vector3 At(int index)
        {
            if ((uint)index >= (uint)Count)
                throw Refuse();
            var i = Start + index * Stride;
            return new Vector3(Data[i + X], Data[i + Y], Z < 0 ? 0 : Data[i + Z]);
        }
    }

    private Input ReadInput(XElement input, int slot, bool uv)
    {
        var source = Resolve(input.Attribute("source"), "source");
        var accessor = source.Element(_ns + "technique_common")?.Element(_ns + "accessor") ?? throw Refuse();
        var array = Resolve(accessor.Attribute("source"), "float_array");
        if (!_arrays.TryGetValue(array, out var values))
            _arrays[array] = values = Numbers<float>(array, RequiredCount(array));

        var start = (int?)accessor.Attribute("offset") ?? 0;
        var stride = (int?)accessor.Attribute("stride") ?? 1;
        var count = RequiredCount(accessor);
        var names = accessor.Elements(_ns + "param").Select(p => (string?)p.Attribute("name")).ToArray();
        var x = Array.FindIndex(names, n => uv ? n is "S" or "U" or "X" : n == "X");
        var y = Array.FindIndex(names, n => uv ? n is "T" or "V" or "Y" : n == "Y");
        var z = uv ? -1 : Array.IndexOf(names, "Z");
        if (start < 0 || stride < 1 || names.Length > stride || x < 0 || y < 0 || (!uv && z < 0) ||
            start + (long)(count - 1) * stride + names.Length > values.Length)
            throw Refuse();
        return new Input(slot, values, start, stride, count, x, y, z);
    }

    private MeshPart ReadFaces(XElement faces)
    {
        var inputs = faces.Elements(_ns + "input").ToArray();
        static int Slot(XElement input) => (int?)input.Attribute("offset") ?? 0;
        if (inputs.Length == 0 || inputs.Any(i => Slot(i) is < 0 or > 63))
            throw Refuse();
        var width = inputs.Max(Slot) + 1;
        var vertex = inputs.FirstOrDefault(i => (string?)i.Attribute("semantic") == "VERTEX") ?? throw Refuse();
        var vertices = Resolve(vertex.Attribute("source"), "vertices");

        // SketchUp stores normals alongside POSITION under <vertices>, but UVs use their own indices.
        Input? Find(string semantic)
        {
            bool Matches(XElement i) => (string?)i.Attribute("semantic") == semantic;
            if (inputs.FirstOrDefault(Matches) is { } direct)
                return ReadInput(direct, Slot(direct), semantic == "TEXCOORD");
            return vertices.Elements(_ns + "input").FirstOrDefault(Matches) is { } shared
                ? ReadInput(shared, Slot(vertex), semantic == "TEXCOORD") : null;
        }

        var position = Find("POSITION") ?? throw Refuse();
        var normal = Find("NORMAL");
        var uv = Find("TEXCOORD");
        var part = new MeshPart { Normals = normal is null ? null : [], TexCoords = uv is null ? null : [] };
        var indices = new Dictionary<(int, int, int), int>();
        var count = RequiredCount(faces);
        if (faces.Element(_ns + "ph") is not null || count > _remainingIndices / 3)
            throw Refuse();
        var sizes = faces.Name.LocalName == "polylist" ? Numbers<int>(faces.Element(_ns + "vcount"), count) : null;
        var face = 0;
        var corners = new int[3];
        foreach (var p in faces.Elements(_ns + "p"))
        {
            var tuples = Numbers<int>(p);
            var offset = 0;
            while (offset < tuples.Length)
            {
                if (face >= count)
                    throw Refuse();
                var size = faces.Name.LocalName == "polygons" ? tuples.Length / width : sizes?[face] ?? 3;
                if (size < 3 || size > (tuples.Length - offset) / width || size - 2 > (_remainingIndices - part.Indices.Count) / 3)
                    throw Refuse();
                if (corners.Length < size)
                    corners = new int[size];
                for (var j = 0; j < size; j++, offset += width)
                {
                    if ((offset & 4095) == 0)
                        _token.ThrowIfCancellationRequested();
                    var v = tuples[offset + position.Slot];
                    var n = normal is null ? -1 : tuples[offset + normal.Slot];
                    var t = uv is null ? -1 : tuples[offset + uv.Slot];
                    if (!indices.TryGetValue((v, n, t), out var index))
                    {
                        var st = uv?.At(t);
                        index = part.AddVertex(position.At(v), normal?.At(n), st is { } a ? new Vector2(a.X, a.Y) : null);
                        indices.Add((v, n, t), index);
                    }
                    corners[j] = index;
                }
                Triangulator.AddPolygon(part, corners.AsSpan(0, size));
                face++;
            }
        }
        if (face != count)
            throw Refuse();
        if (normal is null)
            part.ComputeNormals();
        return part;
    }

    private int Material(XElement source)
    {
        if (_materials.TryGetValue(source, out var index))
            return index;
        var material = new Material3D { Name = (string?)source.Attribute("name") ?? (string?)source.Attribute("id") ?? "" };
        var effect = FindReference(source.Element(_ns + "instance_effect")?.Attribute("url"), "effect");
        if (effect?.Element(_ns + "profile_COMMON") is { } profile)
        {
            var diffuse = profile.Element(_ns + "technique")?.Elements().Elements(_ns + "diffuse").FirstOrDefault();
            if (diffuse?.Element(_ns + "color") is { } color)
            {
                var c = Numbers<float>(color, 4);
                material.BaseColor = Vector4.Clamp(new Vector4(c[0], c[1], c[2], c[3]), Vector4.Zero, Vector4.One);
            }
            else if (diffuse?.Element(_ns + "texture")?.Attribute("texture") is { } sampler)
            {
                // The texture points to a sampler, which names a surface, which names the image.
                XElement? Param(string? sid) => profile.Elements(_ns + "newparam").FirstOrDefault(p => (string?)p.Attribute("sid") == sid);
                var sampler2D = Param(sampler.Value)?.Element(_ns + "sampler2D");
                var surface = sampler2D?.Element(_ns + "source")?.Value.Trim();
                var imageId = surface is null ? (string?)sampler2D?.Element(_ns + "instance_image")?.Attribute("url")
                    : Param(surface)?.Element(_ns + "surface")?.Element(_ns + "init_from")?.Value.Trim();
                if (_ids.GetValueOrDefault((imageId ?? sampler.Value).TrimStart('#')) is { } image &&
                    image.Name == _ns + "image" && image.Element(_ns + "init_from") is { } init)
                {
                    var reference = (init.Element(_ns + "ref") ?? init).Value.Trim();
                    if (!_textures.TryGetValue(reference, out var texture))
                        _textures[reference] = texture = LoadTexture(reference);
                    material.BaseColorTexture = texture;
                }
            }
        }
        index = _model.Materials.Count;
        _model.Materials.Add(material);
        _materials.Add(source, index);
        return index;
    }

    // Textures are optional. Only read pictures below the model's folder, never URLs or links out of it.
    private Texture3D? LoadTexture(string reference)
    {
        if (reference.Length is 0 or > 4096)
            return null;
        var relative = Uri.UnescapeDataString(reference).Replace('\\', '/');
        if (relative.StartsWith('/') || relative.Contains(':') || relative.Contains('\0'))
            return null;
        try
        {
            var path = _directory;
            foreach (var segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment == ".")
                    continue;
                if (segment == ".." || segment.EndsWith(' ') || segment.EndsWith('.'))
                    return null;
                path = Path.Combine(path, segment);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return null;
            }
            if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif"))
                return null;
            using var stream = File.OpenRead(path);
            if (stream.Length is 0 or > 32 * 1024 * 1024 || stream.Length > _remainingTextureBytes)
                return null;
            var bytes = new byte[stream.Length];
            _remainingTextureBytes -= bytes.Length;
            stream.ReadExactly(bytes);
            var extension = Texture3D.Sniff(bytes, "");
            return extension == "" ? null : new Texture3D(bytes, extension, Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static int RequiredCount(XElement element) =>
        (int?)element.Attribute("count") is int count && count >= 0 ? count : throw Refuse();

    private T[] Numbers<T>(XElement? element, int? expected = null) where T : INumber<T>
    {
        if (element is null || element.HasElements)
            throw Refuse();
        var text = element.Value.AsSpan();
        const int limit = 12_000_000;
        if (expected > limit || expected > text.Length)
            throw Refuse();
        var values = new List<T>(expected ?? 0);
        var style = typeof(T) == typeof(int) ? NumberStyles.Integer : NumberStyles.Float;
        foreach (var range in text.SplitAny(" \r\n\t"))
        {
            var word = text[range];
            if (word.IsEmpty)
                continue;
            if ((values.Count & 4095) == 0)
                _token.ThrowIfCancellationRequested();
            if (values.Count >= (expected ?? limit) || !T.TryParse(word, style, CultureInfo.InvariantCulture, out var value) || !T.IsFinite(value))
                throw Refuse();
            values.Add(value);
        }
        if (expected is int size && values.Count != size)
            throw Refuse();
        return values.ToArray();
    }
}
