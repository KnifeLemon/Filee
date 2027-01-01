// Rhino .3dm (openNURBS) through Rhino3dm (MIT): V1–V8 archives, meshes, Breps, extrusions, surfaces, SubDs and block
// instances. Cached render or analysis meshes are used first; without one, NURBS faces are tessellated by
// RhinoSurfaceTessellator at the preset's mesh quality. Units come from the document (converted to millimetres), and
// layers, visibility, object and material colours, vertex colours, UVs and vertex normals are kept where present.

using System.Drawing;
using System.Numerics;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Rhino;
using Rhino.DocObjects;
using Rhino.FileIO;
using Rhino.Geometry;

namespace Filee.Engines.Models3D;

internal static class Rhino3dmFormat
{
    private const long MaxFileBytes = 512L * 1024 * 1024;
    private const int MaxTriangles = 2_000_000;
    private const int MaxInstanceDepth = 6;
    private static ReadOnlySpan<byte> Magic => "3D Geometry File Format"u8;

    public static Model3D Read(string path, MeshQuality quality, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var length = new FileInfo(path).Length;
        if (length < Magic.Length)
            throw new ConversionRefusedException("error.3dm_invalid");
        if (length > MaxFileBytes)
            throw new ConversionRefusedException("error.3dm_too_large");
        using (var stream = File.OpenRead(path))
        {
            Span<byte> head = stackalloc byte[Magic.Length];
            stream.ReadExactly(head);
            if (!head.SequenceEqual(Magic))
                throw new ConversionRefusedException("error.3dm_invalid");
        }
        // ReadArchiveVersion also initializes openNURBS; without that call the geometry tables on old archives are empty.
        var version = File3dm.ReadArchiveVersion(path);
        if (version is <= 0 or > 90)
            throw new ConversionRefusedException("error.3dm_invalid");

        File3dm? doc = null;
        try
        {
            doc = File3dm.ReadWithLog(path, out var log);
            if (doc is null)
            {
                if (log.Contains("encrypt", StringComparison.OrdinalIgnoreCase) || log.Contains("password", StringComparison.OrdinalIgnoreCase))
                    throw new ConversionRefusedException("error.3dm_encrypted");
                throw new ConversionRefusedException("error.3dm_invalid");
            }
            var model = new Document(doc, quality, cancellationToken).Build(progress);
            progress?.Report(1);
            return model;
        }
        catch (ConversionRefusedException) { throw; }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new InvalidDataException($"The Rhino model could not be read: {ex.Message}", ex);
        }
        finally
        {
            doc?.Dispose();
        }
    }

    /// <summary>One .3dm document's tables and the state shared while converting its objects.</summary>
    private sealed class Document
    {
        private readonly File3dm _doc;
        private readonly MeshQuality _quality;
        private readonly CancellationToken _cancellationToken;
        private readonly float _unitScale;
        private readonly Matrix4x4 _toFilee;
        private readonly List<Layer> _layers = [];
        private readonly List<Material> _materials = [];
        private readonly Dictionary<Guid, File3dmObject> _definitionObjects = [];
        private readonly Dictionary<Guid, InstanceDefinitionGeometry> _definitions = [];
        private readonly Dictionary<(string Name, Vector4 Color), int> _materialIds = [];
        private readonly Model3D _model = new();

        public Document(File3dm doc, MeshQuality quality, CancellationToken cancellationToken)
        {
            _doc = doc;
            _quality = quality;
            _cancellationToken = cancellationToken;
            _unitScale = UnitScale(doc.Settings.ModelUnitSystem);
            _toFilee = Matrix4x4.CreateScale(_unitScale) * MeshMath.ZUpToYUp;
            foreach (var layer in doc.AllLayers)
                _layers.Add(layer);
            foreach (var material in doc.AllMaterials)
                _materials.Add(material);
            foreach (var definition in doc.AllInstanceDefinitions)
                _definitions[definition.Id] = definition;
            foreach (var obj in doc.Objects)
                if (obj.Attributes.IsInstanceDefinitionObject)
                {
                    var id = obj.Attributes.ObjectId;
                    _definitionObjects.TryAdd(id, obj);
                }
        }

        public Model3D Build(IProgress<double>? progress)
        {
            var count = 0;
            foreach (var obj in _doc.Objects)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                count++;
                if (obj.Attributes.IsInstanceDefinitionObject || !Visible(obj.Attributes))
                    continue;
                AddObject(obj, null, 0);
                if (count % 25 == 0)
                    progress?.Report(Math.Min(0.55, 0.55 * count / Math.Max(1, _doc.Objects.Count)));
                if (_model.TriangleCount > MaxTriangles)
                    throw new ConversionRefusedException("error.3dm_too_many_triangles");
            }
            if (_model.Parts.Count == 0)
                throw new ConversionRefusedException("error.3dm_no_mesh");
            progress?.Report(0.6);
            return _model;
        }

        // Instance references carry a Rhino transform; nested blocks compose it with their parent's transform.
        private void AddObject(File3dmObject obj, Transform? transform, int depth)
        {
            if (depth > MaxInstanceDepth || _model.TriangleCount > MaxTriangles)
                return;
            var attributes = obj.Attributes;
            var geometry = WithTransform(obj.Geometry, transform);
            if (geometry is InstanceReferenceGeometry instance)
            {
                if (!_definitions.TryGetValue(instance.ParentIdefId, out var definition))
                    return;
                var composed = transform is { } outer ? instance.Xform * outer : instance.Xform;
                foreach (var memberId in definition.GetObjectIds())
                    if (_definitionObjects.TryGetValue(memberId, out var member))
                        AddObject(member, composed, depth + 1);
                return;
            }
            if (geometry is null || !Visible(attributes))
                return;
            var material = MaterialIndex(attributes);
            var name = attributes.Name;
            if (string.IsNullOrEmpty(name) && attributes.LayerIndex >= 0 && attributes.LayerIndex < _layers.Count)
                name = _layers[attributes.LayerIndex].Name;
            AddGeometry(geometry, name ?? "", material);
        }

        // Rhino saves render meshes with most objects; without one, NURBS and SubD geometry is meshed here.
        private void AddGeometry(GeometryBase geometry, string name, int material)
        {
            switch (geometry)
            {
                case Mesh mesh:
                    AddMesh(mesh, name, material);
                    break;
                case Brep brep:
                    foreach (var face in brep.Faces)
                        AddFace(face, name, material);
                    break;
                case Extrusion extrusion:
                    var cached = extrusion.GetMesh(MeshType.Render) ?? extrusion.GetMesh(MeshType.Analysis);
                    var brepForm = cached is null ? extrusion.ToBrep(true) : null;
                    if (brepForm is not null)
                        foreach (var face in brepForm.Faces)
                            AddFace(face, name, material);
                    else if (cached is not null)
                        AddMesh(cached, name, material);
                    break;
                case SubD subd:
                    AddPart(RhinoSurfaceTessellator.TessellateSubD(subd, _quality, _cancellationToken), name, material);
                    break;
                case Surface surface:
                    AddPart(RhinoSurfaceTessellator.TessellateSurface(surface, _quality, _unitScale, _cancellationToken), name, material);
                    break;
            }
        }

        private void AddFace(BrepFace face, string name, int material)
        {
            var cached = face.GetMesh(MeshType.Render) ?? face.GetMesh(MeshType.Analysis);
            if (cached is not null)
                AddMesh(cached, name, material);
            else
                AddPart(RhinoSurfaceTessellator.TessellateFace(face, _quality, _unitScale, _cancellationToken), name, material);
        }

        private void AddMesh(Mesh mesh, string name, int material)
        {
            var count = mesh.Vertices.Count;
            if (count == 0 || mesh.Faces.Count == 0)
                return;
            var part = new MeshPart { Name = name, Material = material };
            var normals = mesh.Normals.Count == count ? mesh.Normals : null;
            var uvs = mesh.TextureCoordinates.Count == count ? mesh.TextureCoordinates : null;
            var colors = mesh.VertexColors.Count == count ? mesh.VertexColors : null;
            if (normals is not null)
                part.Normals = [];
            if (uvs is not null)
                part.TexCoords = [];
            if (colors is not null)
                part.Colors = [];
            for (var i = 0; i < count; i++)
            {
                var p = mesh.Vertices.Point3dAt(i);
                var normal = normals is null ? null : (Vector3?)new Vector3(normals[i].X, normals[i].Y, normals[i].Z);
                var uv = uvs is null ? null : (Vector2?)new Vector2(uvs[i].X, 1 - uvs[i].Y);
                var color = colors is null ? null : (Vector4?)ToColor(colors[i]);
                part.AddVertex(new Vector3((float)p.X, (float)p.Y, (float)p.Z), normal, uv, color);
            }
            for (var i = 0; i < mesh.Faces.Count; i++)
            {
                var face = mesh.Faces.GetFace(i);
                if (face.IsQuad)
                {
                    AddFace(part, face.A, face.B, face.C);
                    AddFace(part, face.A, face.C, face.D);
                }
                else if (face.IsTriangle)
                    AddFace(part, face.A, face.B, face.C);
            }
            AddPart(part, name, material);
        }

        /// <summary>Rhino's cached meshes can contain collapsed faces; Filee's writers expect real triangles.</summary>
        private static void AddFace(MeshPart part, int a, int b, int c)
        {
            var ab = part.Position(b) - part.Position(a);
            var ac = part.Position(c) - part.Position(a);
            if (Vector3.Cross(ab, ac).LengthSquared() > 1e-14f)
                part.AddTriangle(a, b, c);
        }

        private void AddPart(MeshPart part, string name, int material)
        {
            if (part.TriangleCount == 0)
                return;
            if (_model.TriangleCount + part.TriangleCount > MaxTriangles)
                throw new ConversionRefusedException("error.3dm_too_many_triangles");
            if (part.Name.Length == 0)
                part.Name = name;
            if (part.Material < 0)
                part.Material = material;
            if (part.Normals is null)
                part.ComputeNormals();
            part.Transform(_toFilee);
            _model.Parts.Add(part);
        }
        private static Vector4 ToColor(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);

        private static GeometryBase? WithTransform(GeometryBase? geometry, Transform? transform) =>
            transform is null || transform.Value.IsIdentity ? geometry : geometry?.Duplicate() is { } copy && copy.Transform(transform.Value) ? copy : null;

        private bool Visible(ObjectAttributes attributes)
        {
            if (!attributes.Visible)
                return false;
            return attributes.LayerIndex < 0 || attributes.LayerIndex >= _layers.Count || _layers[attributes.LayerIndex].IsVisible;
        }

        // Object materials win over layer materials; object or layer display colour fills in when there is no material.
        private int MaterialIndex(ObjectAttributes attributes)
        {
            var material = attributes.MaterialSource == ObjectMaterialSource.MaterialFromObject
                ? At(_materials, attributes.MaterialIndex)
                : attributes.LayerIndex >= 0 && attributes.LayerIndex < _layers.Count
                    ? At(_materials, _layers[attributes.LayerIndex].RenderMaterialIndex) ?? At(_materials, attributes.MaterialIndex)
                    : At(_materials, attributes.MaterialIndex);
            var color = attributes.ColorSource switch
            {
                ObjectColorSource.ColorFromObject => (Color?)attributes.ObjectColor,
                ObjectColorSource.ColorFromLayer when attributes.LayerIndex >= 0 && attributes.LayerIndex < _layers.Count
                    => _layers[attributes.LayerIndex].Color,
                _ => null,
            };
            var rgba = material is not null
                ? FromMaterial(material)
                : color is { } c ? ToColor(c) : Vector4.One;
            if (material is null && (rgba.X + rgba.Y + rgba.Z) <= 0)
                rgba = Vector4.One;
            var name = material?.Name ?? "";
            var linear = MeshMath.SrgbToLinear(new Vector4(rgba.X, rgba.Y, rgba.Z, rgba.W));
            var key = (name, linear);
            if (_materialIds.TryGetValue(key, out var id))
                return id;
            id = _model.Materials.Count;
            _model.Materials.Add(new Material3D { Name = name, BaseColor = linear });
            _materialIds[key] = id;
            return id;
        }

        private static Vector4 FromMaterial(Material material)
        {
            var c = material.DiffuseColor;
            var alpha = (c.A / 255f) * (1 - Math.Clamp((float)material.Transparency, 0, 1));
            return new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, alpha);
        }

        private static T? At<T>(List<T> items, int index) where T : class =>
            index >= 0 && index < items.Count ? items[index] : null;

        private static float UnitScale(UnitSystem unit) => unit switch
        {
            UnitSystem.Microns => 0.001f,
            UnitSystem.Millimeters => 1,
            UnitSystem.Centimeters => 10,
            UnitSystem.Meters => 1000,
            UnitSystem.Kilometers => 1_000_000,
            UnitSystem.Microinches => 0.0000254f,
            UnitSystem.Mils => 0.0254f,
            UnitSystem.Inches => 25.4f,
            UnitSystem.Feet => 304.8f,
            UnitSystem.Miles => 1_609_344f,
            UnitSystem.Decimeters => 100,
            UnitSystem.Dekameters => 10_000,
            UnitSystem.Hectometers => 100_000,
            UnitSystem.Megameters => 1e9f,
            UnitSystem.Gigameters => 1e12f,
            UnitSystem.Yards => 914.4f,
            UnitSystem.PrinterPoints => 25.4f / 72,
            UnitSystem.PrinterPicas => 25.4f / 6,
            UnitSystem.NauticalMiles => 1_852_000f,
            UnitSystem.AstronomicalUnits => 1.495978707e11f,
            UnitSystem.LightYears => 9.4607304725808e15f,
            UnitSystem.Parsecs => 3.0856775814913673e16f,
            UnitSystem.Angstroms => 1e-7f,
            UnitSystem.Nanometers => 1e-6f,
            _ => 1,
        };
    }
}
