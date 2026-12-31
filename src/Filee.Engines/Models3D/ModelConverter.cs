// 3D models in managed code only (SharpGLTF for glTF, Filee's own readers and writers for the rest): GLB, glTF, STL,
// OBJ, 3MF and PLY into each other through one in-memory model (Model3D), FBX, 3DS and Source engine models (MDL, with
// their textures; read only) into any of them, studiomdl data (SMD) to and from them (from an MDL with its bones and
// weights), an MDL decompiled into the QC and SMDs studiomdl builds it from (SourceDecompiler),
// and an isometric preview picture.
// See docs/ENGINES.md, "3D models", for units, axes and what each format keeps.

using System.Numerics;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Archives;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using ImageMagick;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Engines.Models3D;

/// <summary>Converts 3D models between GLB, glTF, STL, OBJ, 3MF and PLY, reads FBX and 3DS, writes STEP, and renders them to pictures.</summary>
public sealed class ModelConverter(ILogger? logger = null) : IConverter, IImageTransformer
{
    /// <summary>The 3D formats, each readable and writable.</summary>
    public static readonly string[] Formats = ["glb", "gltf", "stl", "obj", "3mf", "ply"];

    /// <summary>Every 3D format that can be read: <see cref="Formats"/>, FBX, 3DS, Source engine models (MDL) and SMD.</summary>
    public static readonly string[] InputFormats = [.. Formats, "fbx", "3ds", "mdl", "smd"];

    /// <summary>Long edge of the preview picture before the preset's resize.</summary>
    internal const int PreviewSize = 1024;

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public string Id => "model3d";
    public string DisplayName => "3D models (built-in)";

    /// <summary>The rendered picture goes through the image options, rotation and flip included.</summary>
    public bool Transforms(string from, string to) => ImageEncoder.Writable.Contains(to);

    /// <summary>A large mesh takes a few hundred MB while it is converted, so only a few run at once.</summary>
    public int MaxParallelism => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        .. from source in InputFormats from target in Formats where source != target select new ConversionEdge(source, target),
        // SMD, the source studiomdl compiles: from an MDL with its skeleton, from the others as a static prop.
        .. from source in InputFormats where source != "smd" select new ConversionEdge(source, "smd"),
        // STEP for CAD programs (#793): flat triangle faces. Reading it is Mayo's part.
        .. from source in InputFormats select new ConversionEdge(source, "step"),
        // A Source model decompiled into the folder studiomdl builds it from: a QC with its SMDs, physics and animations.
        new ConversionEdge("mdl", FormatRegistry.Folder),
        .. from source in InputFormats from target in ImageEncoder.Writable select ImageEncoder.Edge(source, target),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available("GLB, glTF, STL, OBJ, 3MF, PLY, SMD ↔ each other; FBX, 3DS, MDL → each of them; all → STEP; MDL → QC and SMDs",
        $"{EngineVersions.BuiltIn} · {EngineVersions.Library("SharpGLTF", typeof(SharpGLTF.Schema2.ModelRoot))}");

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            // A Source model keeps its skeleton and weights in an SMD, which Filee's static model has no place for.
            if (step.From == "mdl" && step.To == "smd")
                return WriteSkeletalSmd(step, cancellationToken);
            if (step.From == "mdl" && step.To == FormatRegistry.Folder)
                return Decompile(step, cancellationToken);
            var reading = progress is null ? null : new SubProgress(progress, 0, 0.6);
            var model = Read(step.InputPath, step.From, reading, cancellationToken);
            // A file without a unit, in another one than millimetres as the preset says (#2303).
            if (step.From is "stl" or "obj" or "ply" or "3ds" && MillimetresPer(step.Preset.Model.FileUnit) is var scale and not 1)
                foreach (var part in model.Parts)
                    part.Transform(Matrix4x4.CreateScale(scale));
            _logger.LogDebug("{File}: {Parts} parts, {Vertices} vertices, {Triangles} triangles, {Materials} materials",
                step.InputPath, model.Parts.Count, model.VertexCount, model.TriangleCount, model.Materials.Count);
            progress?.Report(0.6);

            var outputs = new List<string>();
            try
            {
                Write(model, step.To, step.Output, step.Preset.Image, outputs, cancellationToken);
            }
            catch
            {
                foreach (var output in outputs)
                    TryDelete(output);
                throw;
            }
            progress?.Report(1);
            return outputs;
        }, cancellationToken);

    private static float MillimetresPer(ModelUnit unit) => unit switch
    {
        ModelUnit.Centimetre => 10,
        ModelUnit.Metre => 1000,
        ModelUnit.Inch => 25.4f,
        _ => 1,
    };

    /// <summary>Reads a model of format <paramref name="format"/> and checks it.</summary>
    internal static Model3D Read(string path, string format, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var model = format switch
        {
            "stl" => StlFormat.Read(path, progress, cancellationToken),
            "obj" => ObjFormat.Read(path, progress, cancellationToken),
            "ply" => PlyFormat.Read(path, progress, cancellationToken),
            "3mf" => ThreeMfFormat.Read(path, progress, cancellationToken),
            "glb" or "gltf" => GltfFormat.Read(path, progress, cancellationToken),
            "fbx" => FbxFormat.Read(path, progress, cancellationToken),
            "3ds" => ThreeDsFormat.Read(path, progress, cancellationToken),
            "mdl" => SourceModel.Load(path, cancellationToken).ToModel3D(path, cancellationToken),
            "smd" => SmdFormat.Read(path, progress, cancellationToken),
            _ => throw new NotSupportedException($"Unknown 3D format '{format}'."),
        };
        model.Validate();
        return model;
    }

    /// <summary>Writes <paramref name="model"/> as <paramref name="format"/>; every file written is added to <paramref name="outputs"/>.</summary>
    internal static void Write(Model3D model, string format, IOutputAllocator output, ImageOptions imageOptions, List<string> outputs, CancellationToken cancellationToken)
    {
        if (format == "obj")
        {
            WriteObj(model, output, outputs, cancellationToken);
            return;
        }
        if (output.Allocate(format) is not { } path)
            return;
        outputs.Add(path);
        if (!Formats.Contains(format) && format is not ("smd" or "step"))
        {
            WriteImage(model, format, imageOptions, path, cancellationToken);
            return;
        }
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        switch (format)
        {
            case "stl":
                StlFormat.Write(model, stream, cancellationToken);
                break;
            case "ply":
                PlyFormat.Write(model, stream, cancellationToken);
                break;
            case "3mf":
                ThreeMfFormat.Write(model, stream, cancellationToken);
                break;
            case "smd":
                SmdFormat.Write(model, stream, cancellationToken);
                break;
            case "step":
                StepFormat.Write(model, stream, Path.GetFileNameWithoutExtension(path), cancellationToken);
                break;
            case "glb":
            case "gltf":
                GltfFormat.Write(model, stream, binary: format == "glb", cancellationToken);
                break;
        }
    }

    /// <summary>A Source model as a reference SMD with its bones, bind pose and weights.</summary>
    private static IReadOnlyList<string> WriteSkeletalSmd(ConversionStep step, CancellationToken cancellationToken)
    {
        var model = SourceModel.Load(step.InputPath, cancellationToken);
        if (step.Output.Allocate("smd") is not { } path)
            return [];
        try
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            SmdFormat.WriteSkeletal(model, stream, cancellationToken);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
        return [path];
    }

    /// <summary>A Source model decompiled into a new folder (named as the output rule says): its QC and SMDs.</summary>
    private static IReadOnlyList<string> Decompile(ConversionStep step, CancellationToken cancellationToken)
    {
        if (step.Output.Allocate("") is not { } folder)
            return [];
        Directory.CreateDirectory(folder);
        try
        {
            SourceDecompiler.Decompile(step.InputPath, folder, cancellationToken);
        }
        catch
        {
            ArchiveFiles.TryDeleteFolder(folder);
            throw;
        }
        return [folder];
    }

    /// <summary>The .obj, the .mtl next to it (when the model has materials) and the textures next to that.</summary>
    private static void WriteObj(Model3D model, IOutputAllocator output, List<string> outputs, CancellationToken cancellationToken)
    {
        if (output.Allocate("obj") is not { } obj)
            return;
        outputs.Add(obj);
        string? mtl = null;
        var textures = new Dictionary<Texture3D, string>();
        if (model.Materials.Count > 0)
        {
            mtl = output.Allocate("mtl");
            if (mtl is not null)
            {
                outputs.Add(mtl);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var texture in model.Materials.Select(m => m.BaseColorTexture).OfType<Texture3D>().Distinct())
                {
                    var name = SafeName(texture.Name);
                    for (var i = 2; !names.Add(name); i++)
                        name = $"{SafeName(texture.Name)}_{i}";
                    if (output.Allocate(texture.Extension.Length > 0 ? texture.Extension : "png", "_" + name) is not { } file)
                        continue;
                    outputs.Add(file);
                    File.WriteAllBytes(file, texture.Data);
                    textures[texture] = file;
                }
            }
        }
        ObjFormat.Write(model, obj, mtl, textures, cancellationToken);
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string([.. name.Where(c => !invalid.Contains(c) && !char.IsWhiteSpace(c))]);
        return clean.Length == 0 ? "texture" : clean.Length > 40 ? clean[..40] : clean;
    }

    /// <summary>An isometric preview, then the preset's image options (resize, background, quality) as for other pictures.</summary>
    private static void WriteImage(Model3D model, string format, ImageOptions options, string path, CancellationToken cancellationToken)
    {
        var png = MeshRenderer.RenderPng(model, PreviewSize, cancellationToken);
        using var image = new MagickImage(png);
        ImageEncoder.ApplyOptions(image, options, format);
        image.Write(path, ImageEncoder.ToMagickFormat(format));
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Maps 0–1 progress of one phase onto a slice of the step's progress, synchronously.</summary>
    private sealed class SubProgress(IProgress<double> parent, double start, double length) : IProgress<double>
    {
        public void Report(double value) => parent.Report(start + length * value);
    }
}
