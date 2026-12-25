// 3D scenes (dr3d:scene, OpenDocument 1.3 Part 3, 10.5) drawn as shaded faces, a group of filled polygons in the slide
// model, so every output (pictures, PDF, PPTX) shows them; the group keeps the scene itself for the ODP writer:
//
// - Objects: dr3d:cube (min-edge to max-edge), dr3d:sphere (centre and size, its graphic style's horizontal and
//   vertical segments), dr3d:extrude (its svg:d polygons extruded dr3d:depth, the back face scaled by dr3d:back-scale,
//   front and back closed unless dr3d:close-front / -back say otherwise) and dr3d:rotate (the polygons turned about the
//   y axis through dr3d:end-angle in horizontal segments, closed by front and back faces when not a full turn); nested
//   scenes; each through its dr3d:transform (matrix, rotatex/y/z, scale, translate, applied in the order given) inside
//   its scene's.
// - The camera: from dr3d:vrp looking against dr3d:vpn with dr3d:vup up, in perspective (dr3d:projection) when the
//   eye stands in front of the scene, else in parallel. The projection is scaled, unevenly, so the projected bounding
//   box fills the scene's svg:x / svg:y / svg:width / svg:height (10.5.2).
// - Shading: by the scene's ambient colour and its enabled dr3d:light elements (their diffuse colour along their
//   direction, which points to the light in the camera's coordinates), on the fill colour of the object's graphic style,
//   with its emissive colour, and highlights in its specular colour from the lights that make them (dr3d:specular).
//   A face of a smooth surface is lit at its corners, by the normals of the surface there (dr3d:normals-kind), and
//   filled with the linear gradient that fits them best, in pieces where a highlight is: close to what phong asks for. dr3d:shade-mode flat
//   lights each face once, draft draws the edges alone; without one a scene is smooth. An outline's corners are smooth
//   below 40 degrees. Faces are drawn back to front, solid ones a hair larger than they are, so no gaps show between
//   them. Textures, shadows and edge rounding are left out, as is backface culling (dr3d:lighting-mode standard).
//
// Hostile input: segments are cut to 2–256 (as consumers support, 20.85), polygons to OdfEnhancedGeometry.MaxTokens,
// each face counts as an object against the document budget and its points against the deck's path commands, scenes
// nest within the budget's depth.

using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using Filee.Engines.Slides;
using SkiaSharp;
using OdfNames = Filee.Engines.Hwp.Hwpx.Odt.Odf;

namespace Filee.Engines.Odf.Draw;

internal sealed partial class OdfDrawReader
{
    /// <summary>Segments of a sphere or rotation object at most (and at least 2).</summary>
    private const int MaxSegments = 256;

    /// <summary>Faces of one scene at most.</summary>
    private const int MaxSceneFaces = 200_000;

    /// <summary>LibreOffice's 3D fill when a style gives none.</summary>
    private static readonly SKColor Default3DFill = new(0x72, 0x9F, 0xCF);

    /// <summary>Corners of an outline that turn less than this are smooth.</summary>
    private static readonly float SmoothCosine = MathF.Cos(40 * MathF.PI / 180);

    /// <summary>How far solid faces reach over their edges, in points.</summary>
    private const float Overlap = 0.3f;

    /// <summary>Pieces along each side of a face that is lit too unevenly for one gradient, and from which misfit on (of 255).</summary>
    private const int Pieces = 4;
    private const float Uneven = 5;

    /// <summary>What an object's surface is like.</summary>
    /// <param name="Exponent">How sharp its highlights are.</param>
    private sealed record SceneMaterial(SKColor Color, SKColor Emissive, SKColor Specular, float Exponent);

    /// <summary>One face of an object: its corners, and the surface's normals there, null for a flat face.</summary>
    private readonly record struct Facet(Vector3[] Points, Vector3[]? Normals = null);

    /// <summary>One face of a scene.</summary>
    private readonly record struct Face(Vector3[] Points, Vector3 Normal, Vector3[]? Normals, SceneMaterial Material);

    /// <summary>A light: its direction (towards it) and colour, and whether it makes highlights.</summary>
    private readonly record struct SceneLight(Vector3 Direction, SKColor Color, bool Specular);

    /// <summary>A scene: its faces projected, shaded and fitted into its box, drawn back to front; null when it shows nothing.</summary>
    private SlideGroup? Scene(XElement scene, PageContext context, OdfScope scope)
    {
        _budget.Object();
        if (Place(scene, context) is not { } place || place.Bounds.Width <= 0 || place.Bounds.Height <= 0)
            return null;
        var faces = new List<Face>();
        var kept = Kept(scene, SceneAttributes, OdfProps.None);
        Collect(scene, Matrix4x4.Identity, faces, kept, context, scope);
        if (faces.Count == 0)
            return null;

        // The camera.
        var eye = Vector(Attr(scene, Dr3d + "vrp")) ?? new Vector3(0, 0, 1);
        var normal = Vector(Attr(scene, Dr3d + "vpn")) is { } vpn && vpn.LengthSquared() > 0 ? Vector3.Normalize(vpn) : Vector3.UnitZ;
        var up = Vector(Attr(scene, Dr3d + "vup")) ?? Vector3.UnitY;
        var right = Vector3.Cross(up, normal);
        if (right.LengthSquared() < 1e-12f)
            right = Vector3.Cross(Math.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, normal);
        right = Vector3.Normalize(right);
        var trueUp = Vector3.Cross(normal, right);
        // x right, y up, z towards the eye (negative in front of it).
        Vector3 Turned(Vector3 d) => new(Vector3.Dot(d, right), Vector3.Dot(d, trueUp), Vector3.Dot(d, normal));
        var viewed = faces.Select(f => f with { Points = [.. f.Points.Select(p => Turned(p - eye))], Normal = Turned(f.Normal), Normals = f.Normals is { } n ? [.. n.Select(Turned)] : null }).ToList();
        var nearest = viewed.SelectMany(f => f.Points).Max(p => p.Z);
        var perspective = Attr(scene, Dr3d + "projection") != "parallel" && nearest < 0;

        // Lights, in the camera's coordinates.
        var ambient = OdfGraphicStyles.Color(Attr(scene, Dr3d + "ambient-color")) ?? new SKColor(0x66, 0x66, 0x66);
        var lights = new List<SceneLight>();
        foreach (var light in scene.Elements(Dr3d + "light").Take(8))
        {
            if (Attr(light, Dr3d + "enabled") == "false" || Vector(Attr(light, Dr3d + "direction")) is not { } direction || direction.LengthSquared() <= 0)
                continue;
            lights.Add(new SceneLight(Vector3.Normalize(direction), OdfGraphicStyles.Color(Attr(light, Dr3d + "diffuse-color")) ?? new SKColor(0xCC, 0xCC, 0xCC), Attr(light, Dr3d + "specular") == "true"));
        }
        if (lights.Count == 0)
            lights.Add(new SceneLight(Vector3.UnitZ, new SKColor(0xCC, 0xCC, 0xCC), false));
        if (Attr(scene, Dr3d + "lighting-mode") == "false")
            (ambient, lights) = (SKColors.White, []);
        var (smooth, draft) = Attr(scene, Dr3d + "shade-mode") switch { "flat" => (false, false), "draft" => (false, true), _ => (true, false) };

        SKPoint Project(Vector3 p) => perspective ? new SKPoint(p.X / -p.Z, -p.Y / -p.Z) : new SKPoint(p.X, -p.Y);
        var projected = new List<(SKPoint[] Points, float Depth, Vector3[] Light, SKColor Color)>(viewed.Count);
        foreach (var face in viewed)
        {
            var points = face.Points;
            // Lit from the side the viewer sees.
            var middle = points.Aggregate(Vector3.Zero, (a, b) => a + b) / points.Length;
            var facing = Vector3.Dot(face.Normal, perspective ? -middle : Vector3.UnitZ) >= 0 ? face.Normal : -face.Normal;
            Vector3 Light(Vector3 n, Vector3 at) => draft
                ? new Vector3(face.Material.Color.Red, face.Material.Color.Green, face.Material.Color.Blue)
                : Lit(face.Material, n, perspective ? Vector3.Normalize(-at) : Vector3.UnitZ, ambient, lights);
            if (!smooth || face.Normals is not { } normals)
            {
                projected.Add(([.. points.Select(Project)], middle.Z, [Light(facing, middle)], face.Material.Color));
                continue;
            }
            var sum = normals.Aggregate(Vector3.Zero, (a, b) => a + b);
            var side = Vector3.Dot(sum, facing) >= 0 ? 1 : -1;
            Vector3[] light = [.. points.Select((p, i) => Light(side * normals[i], p))];
            // One gradient can't show the rim of a highlight: such a face is drawn in pieces.
            var mean = light.Aggregate(Vector3.Zero, (a, b) => a + b) / light.Length;
            if (points.Length is not (3 or 4) || face.Material.Specular == SKColors.Black || projected.Count + Pieces * Pieces > MaxSceneFaces
                || Vector3.Distance(sum.LengthSquared() > 1e-9f ? Light(side * Vector3.Normalize(sum), middle) : mean, mean) < Uneven
                && (points.Length == 3 || (light[0] + light[2] - light[1] - light[3]).Length() / 4 < Uneven))
            {
                projected.Add(([.. points.Select(Project)], middle.Z, light, face.Material.Color));
                continue;
            }
            foreach (var piece in Split(points, normals))
            {
                _budget.Object();
                Commands(piece.Points.Length);
                projected.Add(([.. piece.Points.Select(Project)], middle.Z, [.. piece.Points.Select((p, i) => Light(side * piece.Normals![i], p))], face.Material.Color));
            }
        }

        // The projection fills the scene's box (10.5.2).
        var all = projected.SelectMany(f => f.Points).Where(p => float.IsFinite(p.X) && float.IsFinite(p.Y)).ToList();
        if (all.Count == 0)
            return null;
        var (minX, maxX, minY, maxY) = (all.Min(p => p.X), all.Max(p => p.X), all.Min(p => p.Y), all.Max(p => p.Y));
        var box = place.Bounds;
        var sx = maxX - minX > 1e-9f ? box.Width / (maxX - minX) : 1;
        var sy = maxY - minY > 1e-9f ? box.Height / (maxY - minY) : 1;
        var group = new SlideGroup { Bounds = box, ChildBounds = box, Rotation = place.Rotation, FlipVertical = place.FlipVertical, Scene = kept };
        foreach (var (points, _, light, color) in projected.OrderBy(f => f.Depth))
        {
            SKPoint[] placed = [.. points.Select(p => new SKPoint(box.Left + (p.X - minX) * sx, box.Top + (p.Y - minY) * sy))];
            var bounds = Bounds(placed);
            if (!float.IsFinite(bounds.Left) || !float.IsFinite(bounds.Top) || !float.IsFinite(bounds.Right) || !float.IsFinite(bounds.Bottom)
                || bounds.Width * bounds.Height <= 0)
                continue;
            if (placed.Length <= 4 && color.Alpha == 255 && !draft)
                placed = Wider(placed, box);
            bounds = Bounds(placed);
            var path = new SKPath();
            path.AddPoly([.. placed.Select(p => new SKPoint(p.X - bounds.Left, p.Y - bounds.Top))]);
            var fill = Shaded(placed, light, bounds, color.Alpha);
            group.Children.Add(draft
                ? new SlideShape { Bounds = bounds, Paths = [new SlidePath(path, PathFill.None)], Line = new SlideLine(fill, 0.5f) }
                : new SlideShape { Bounds = bounds, Paths = [new SlidePath(path, Stroke: false)], Fill = fill });
        }
        return group.Children.Count == 0 ? null : group;
    }

    /// <summary>A face of three or four corners cut into pieces, with the surface's normals between its corners'.</summary>
    private static IEnumerable<Facet> Split(Vector3[] points, Vector3[] normals)
    {
        static Vector3 At(Vector3[] v, int i, int j)
        {
            var (s, t) = (i / (float)Pieces, j / (float)Pieces);
            return Vector3.Lerp(Vector3.Lerp(v[0], v[1], s), Vector3.Lerp(v[^1], v[2], s), t);
        }
        for (var j = 0; j < Pieces; j++)
            for (var i = 0; i < Pieces; i++)
            {
                (int I, int J)[] corners = [(i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1)];
                yield return new Facet([.. corners.Select(c => At(points, c.I, c.J))],
                    [.. corners.Select(c => At(normals, c.I, c.J) is var n && n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : normals[0])]);
            }
    }

    private static SKRect Bounds(SKPoint[] points) =>
        new(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));

    /// <summary>A face with its sides moved out by <see cref="Overlap"/>, inside the scene's box.</summary>
    private static SKPoint[] Wider(SKPoint[] points, SKRect box)
    {
        // Outwards is to the right of an outline that goes round clockwise on the page, else to its left.
        var area = 0f;
        for (var i = 0; i < points.Length; i++)
            area += points[i].X * points[(i + 1) % points.Length].Y - points[(i + 1) % points.Length].X * points[i].Y;
        SKPoint Out(int i)
        {
            var d = points[(i + 1) % points.Length] - points[i % points.Length];
            var length = d.Length * Math.Sign(area);
            return Math.Abs(length) > 1e-3f ? new SKPoint(d.Y / length, -d.X / length) : SKPoint.Empty;
        }
        return [.. points.Select((p, i) =>
        {
            // Both sides at the corner moved out, a sharp corner no further than twice as far.
            var (a, b) = (Out(i + points.Length - 1), Out(i));
            var by = Overlap / Math.Max(0.5f, 1 + a.X * b.X + a.Y * b.Y);
            return new SKPoint(Math.Clamp(p.X + (a.X + b.X) * by, Math.Min(box.Left, p.X), Math.Max(box.Right, p.X)),
                Math.Clamp(p.Y + (a.Y + b.Y) * by, Math.Min(box.Top, p.Y), Math.Max(box.Bottom, p.Y)));
        })];
    }

    /// <summary>The colour (0–255 per channel) of a surface with the unit normal <paramref name="n"/> seen from <paramref name="eye"/>.</summary>
    private static Vector3 Lit(SceneMaterial material, Vector3 n, Vector3 eye, SKColor ambient, List<SceneLight> lights)
    {
        static Vector3 Rgb(SKColor c) => new Vector3(c.Red, c.Green, c.Blue) / 255;
        var diffuse = Rgb(ambient);
        var shine = Vector3.Zero;
        foreach (var light in lights)
        {
            var k = Vector3.Dot(n, light.Direction);
            if (!(k > 0))
                continue;
            diffuse += Rgb(light.Color) * k;
            if (light.Specular && (light.Direction + eye) is var half && half.LengthSquared() > 1e-9f)
                shine += Rgb(light.Color) * MathF.Pow(Math.Clamp(Vector3.Dot(n, Vector3.Normalize(half)), 0, 1), material.Exponent);
        }
        var color = (Rgb(material.Color) * diffuse + Rgb(material.Emissive) + Rgb(material.Specular) * shine) * 255;
        return Vector3.Clamp(new Vector3(MathF.Round(color.X), MathF.Round(color.Y), MathF.Round(color.Z)), Vector3.Zero, new Vector3(255));
    }

    /// <summary>The fill of a face lit so at its corners: the linear gradient that fits them best, or one colour.</summary>
    private static SlideFill Shaded(SKPoint[] points, Vector3[] light, SKRect bounds, byte alpha)
    {
        static byte Channel(float value) => (byte)Math.Clamp(MathF.Round(value), 0, 255);
        SKColor Color(Vector3 c) => new(Channel(c.X), Channel(c.Y), Channel(c.Z), alpha);
        var mean = light.Aggregate(Vector3.Zero, (a, b) => a + b) / light.Length;
        if (light.Length != points.Length)
            return new SolidFill(Color(mean));

        // The plane through the corners' brightness (least squares): its slope is the gradient's direction.
        var (x, y) = (points.Average(p => p.X), points.Average(p => p.Y));
        double xx = 0, xy = 0, yy = 0, xi = 0, yi = 0;
        for (var i = 0; i < points.Length; i++)
        {
            var (dx, dy) = (points[i].X - x, points[i].Y - y);
            var d = Vector3.Dot(light[i] - mean, Vector3.One);
            xx += dx * dx;
            xy += dx * dy;
            yy += dy * dy;
            xi += dx * d;
            yi += dy * d;
        }
        var det = xx * yy - xy * xy;
        if (!(det > 1e-6 * xx * yy))
            return new SolidFill(Color(mean));
        var (gx, gy) = ((xi * yy - yi * xy) / det, (yi * xx - xi * xy) / det);
        var slope = Math.Sqrt(gx * gx + gy * gy);
        if (!(slope * (bounds.Width + bounds.Height) > 2))
            return new SolidFill(Color(mean));

        // Along it each channel its own line, from the first corner to the last.
        var (ux, uy) = ((float)(gx / slope), (float)(gy / slope));
        var half = (bounds.Width * MathF.Abs(ux) + bounds.Height * MathF.Abs(uy)) / 2;
        var along = points.Select(p => ((p.X - bounds.MidX) * ux + (p.Y - bounds.MidY) * uy + half) / (2 * half)).ToArray();
        var (first, last, middle) = (along.Min(), along.Max(), along.Average());
        var spread = along.Sum(t => (t - middle) * (t - middle));
        if (!(spread > 1e-9f))
            return new SolidFill(Color(mean));
        var line = Vector3.Zero;
        for (var i = 0; i < points.Length; i++)
            line += (light[i] - mean) * (along[i] - middle);
        line /= spread;
        return new GradientFill([new(Math.Clamp(first, 0, 1), Color(mean + line * (first - middle))), new(Math.Clamp(last, 0, 1), Color(mean + line * (last - middle)))],
            GradientShape.Linear, MathF.Atan2(uy, ux) * 180 / MathF.PI, false, SKRect.Empty);
    }

    // ───────────────────────── The scene for the writer ─────────────────────────

    private static readonly string[] SceneAttributes =
        ["dr3d:vrp", "dr3d:vpn", "dr3d:vup", "dr3d:projection", "dr3d:distance", "dr3d:focal-length", "dr3d:shadow-slant", "dr3d:shade-mode", "dr3d:ambient-color", "dr3d:lighting-mode", "dr3d:transform"];

    private static readonly string[] LightAttributes = ["dr3d:diffuse-color", "dr3d:direction", "dr3d:enabled", "dr3d:specular"];

    private static readonly string[] ObjectAttributes =
        ["dr3d:transform", "dr3d:min-edge", "dr3d:max-edge", "dr3d:center", "dr3d:size", "svg:viewBox", "svg:d"];

    private static readonly string[] ObjectProperties =
    [
        "dr3d:horizontal-segments", "dr3d:vertical-segments", "dr3d:edge-rounding", "dr3d:edge-rounding-mode", "dr3d:back-scale", "dr3d:depth", "dr3d:backface-culling", "dr3d:end-angle",
        "dr3d:close-front", "dr3d:close-back", "dr3d:lighting-mode", "dr3d:normals-kind", "dr3d:normals-direction", "dr3d:texture-generation-mode-x", "dr3d:texture-generation-mode-y",
        "dr3d:texture-kind", "dr3d:texture-filter", "dr3d:texture-mode", "dr3d:ambient-color", "dr3d:diffuse-color", "dr3d:emissive-color", "dr3d:specular-color", "dr3d:shininess", "dr3d:shadow",
    ];

    /// <summary>What the writer needs of an element: the attributes and properties named, where their values are plain ones.</summary>
    private static SlideSceneNode Kept(XElement element, string[] attributes, OdfProps props, SlideFill? fill = null, SlideLine? line = null)
    {
        static List<(string, string)> Plain(IEnumerable<string> names, Func<XName, string?> value) =>
        [
            .. from name in names
               let found = value((name.StartsWith("svg:", StringComparison.Ordinal) ? Svg : Dr3d) + name[(name.IndexOf(':') + 1)..])
               where found is { Length: > 0 } && found.All(c => char.IsAsciiLetterOrDigit(c) || " \t\r\n().,+-%#".Contains(c))
               select (name, found),
        ];
        return new SlideSceneNode(element.Name.LocalName, Plain(attributes, name => Attr(element, name)), Plain(ObjectProperties, name => props[name]), fill, line);
    }

    // ───────────────────────── Objects ─────────────────────────

    /// <summary>The faces of a scene's objects (and nested scenes) in the outer scene's coordinates, with their normals.</summary>
    private void Collect(XElement scene, Matrix4x4 outer, List<Face> faces, SlideSceneNode kept, PageContext context, OdfScope scope)
    {
        var transform = Transform3D(Attr(scene, Dr3d + "transform")) * outer;
        using var level = _budget.Enter();
        foreach (var element in scene.Elements())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (element.Name.Namespace != Dr3d)
                continue;
            Visit();
            if (element.Name.LocalName == "light")
            {
                kept.Children.Add(Kept(element, LightAttributes, OdfProps.None));
                continue;
            }
            if (element.Name.LocalName == "scene")
            {
                var inner = Kept(element, SceneAttributes, OdfProps.None);
                kept.Children.Add(inner);
                Collect(element, transform, faces, inner, context, scope);
                continue;
            }
            if (element.Name.LocalName is not ("cube" or "sphere" or "extrude" or "rotate"))
                continue;
            var props = OdfGraphicStyles.Props(StyleChain(element, context, scope), "graphic-properties");
            var fill = _styles.Fill(props, solid: true);
            var color = fill is null ? Default3DFill : SlidePaint.Representative(fill);
            if (props[Draw + "fill"] is null && props[Draw + "fill-color"] is null)
                fill = new SolidFill(color = Default3DFill);
            kept.Children.Add(Kept(element, ObjectAttributes, props, fill, _styles.Line(props, stroke: false)));
            var shininess = Math.Clamp(OdfNames.Percent(props[Dr3d + "shininess"]) ?? 15, 0, 100);
            var material = new SceneMaterial(color, OdfGraphicStyles.Color(props[Dr3d + "emissive-color"]) ?? SKColors.Black,
                OdfGraphicStyles.Color(props[Dr3d + "specular-color"]) ?? SKColors.Black, (float)Math.Max(1, shininess * 1.28));
            var local = Transform3D(Attr(element, Dr3d + "transform")) * transform;
            var made = element.Name.LocalName switch
            {
                "cube" => Cube(element),
                "sphere" => Sphere(element, props),
                "extrude" => Extrude(element, props),
                "rotate" => Lathe(element, props),
                _ => [],
            };
            var normals = props[Dr3d + "normals-kind"];
            var center = normals == "sphere" ? Center(made) : default;
            var turned = Matrix4x4.Invert(local, out var inverse) ? Matrix4x4.Transpose(inverse) : (Matrix4x4?)null;
            foreach (var (points, own) in made)
            {
                if (faces.Count >= MaxSceneFaces)
                    throw Documents.DocumentLimits.Exceeded($"A 3D scene has more than {Documents.DocumentLimits.Count(MaxSceneFaces)} faces.");
                _budget.Object();
                Commands(points.Length);
                var world = points.Select(p => Vector3.Transform(p, local)).ToArray();
                if (Normal(world) is not { } n)
                    continue;
                var smooth = normals switch { "flat" => null, "sphere" => points.Select(p => p - center).ToArray(), _ => own };
                var corners = turned is { } t && smooth is not null ? smooth.Select(s => Vector3.TransformNormal(s, t)).ToArray() : null;
                if (corners is not null && corners.All(c => c.LengthSquared() is > 1e-30f and < float.PositiveInfinity))
                    corners = [.. corners.Select(c => c / c.Length())];
                else
                    corners = null;
                faces.Add(new Face(world, n, corners, material));
            }
        }
    }

    /// <summary>The middle of an object's box.</summary>
    private static Vector3 Center(List<Facet> facets)
    {
        if (facets.Count == 0)
            return default;
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        foreach (var point in facets.SelectMany(f => f.Points))
            (min, max) = (Vector3.Min(min, point), Vector3.Max(max, point));
        return (min + max) / 2;
    }

    /// <summary>A face's normal from its first corner that isn't in line with its neighbours; null for a face without area.</summary>
    private static Vector3? Normal(Vector3[] points)
    {
        var sum = Vector3.Zero;
        // Newell's method: robust for any planar polygon.
        for (var i = 0; i < points.Length; i++)
        {
            var (a, b) = (points[i], points[(i + 1) % points.Length]);
            sum += new Vector3((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
        }
        return sum.LengthSquared() > 1e-18f && float.IsFinite(sum.X) && float.IsFinite(sum.Y) && float.IsFinite(sum.Z) ? Vector3.Normalize(sum) : null;
    }

    private static List<Facet> Cube(XElement cube)
    {
        var min = Vector(Attr(cube, Dr3d + "min-edge")) ?? new Vector3(-2500);
        var max = Vector(Attr(cube, Dr3d + "max-edge")) ?? new Vector3(2500);
        Vector3 C(int x, int y, int z) => new(x == 0 ? min.X : max.X, y == 0 ? min.Y : max.Y, z == 0 ? min.Z : max.Z);
        return
        [
            new([C(0, 0, 1), C(1, 0, 1), C(1, 1, 1), C(0, 1, 1)]), // front
            new([C(1, 0, 0), C(0, 0, 0), C(0, 1, 0), C(1, 1, 0)]), // back
            new([C(0, 0, 0), C(0, 0, 1), C(0, 1, 1), C(0, 1, 0)]), // left
            new([C(1, 0, 1), C(1, 0, 0), C(1, 1, 0), C(1, 1, 1)]), // right
            new([C(0, 1, 1), C(1, 1, 1), C(1, 1, 0), C(0, 1, 0)]), // top
            new([C(0, 0, 0), C(1, 0, 0), C(1, 0, 1), C(0, 0, 1)]), // bottom
        ];
    }

    private static int Segments(OdfProps props, string name, int fallback) =>
        int.TryParse(props[Dr3d + name], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 2, MaxSegments) : fallback;

    private static List<Facet> Sphere(XElement sphere, OdfProps props)
    {
        var center = Vector(Attr(sphere, Dr3d + "center")) ?? Vector3.Zero;
        // dr3d:size is the sphere's extent along each axis.
        var radius = (Vector(Attr(sphere, Dr3d + "size")) ?? new Vector3(5000)) / 2;
        var around = Segments(props, "horizontal-segments", 24);
        var down = Segments(props, "vertical-segments", 24);
        Vector3 Out(int i, int j)
        {
            var longitude = 2 * MathF.PI * i / around;
            var latitude = MathF.PI * j / down - MathF.PI / 2;
            return new Vector3(MathF.Cos(latitude) * MathF.Sin(longitude), MathF.Sin(latitude), MathF.Cos(latitude) * MathF.Cos(longitude));
        }
        // (Square to an ellipsoid: divided by its radii; one without a side has no normals.)
        static float Per(float r) => r != 0 ? 1 / r : 0;
        var across = new Vector3(Per(radius.X), Per(radius.Y), Per(radius.Z)) * Math.Max(Math.Abs(radius.X), Math.Max(Math.Abs(radius.Y), Math.Abs(radius.Z)));
        var result = new List<Facet>(around * down);
        for (var j = 0; j < down; j++)
            for (var i = 0; i < around; i++)
            {
                Vector3[] quad = [Out(i, j), Out(i + 1, j), Out(i + 1, j + 1), Out(i, j + 1)];
                // The poles' triangles.
                Vector3[] corners = j == 0 ? [quad[0], quad[2], quad[3]] : j == down - 1 ? [quad[0], quad[1], quad[2]] : quad;
                result.Add(new Facet([.. corners.Select(c => center + radius * c)], [.. corners.Select(c => across * c)]));
            }
        return result;
    }

    /// <summary>The polygons of a dr3d:extrude or dr3d:rotate (svg:d in svg:viewBox), y up as the scene has it.</summary>
    private List<List<Vector2>> Polygons(XElement element)
    {
        var d = Attr(element, Svg + "d") ?? "";
        if (d.Length == 0)
            return [];
        using var path = OdfPathData.Parse(d, (x, y) => new SKPoint((float)Math.Clamp(x, -1e9, 1e9), (float)Math.Clamp(-y, -1e9, 1e9)), 1, 1,
            OdfEnhancedGeometry.MaxTokens, out var commands);
        Commands(commands + 1);
        var result = new List<List<Vector2>>();
        foreach (var outline in SlideRenderer.Outlines([path]))
        {
            // Without corners given twice (a closed outline's end on its start): they have no side and no normal.
            var polygon = new List<Vector2>(outline.Count);
            foreach (var point in outline.Select(p => new Vector2(p.X, p.Y)))
            {
                if (polygon.Count == 0 || polygon[^1] != point)
                    polygon.Add(point);
            }
            if (polygon.Count > 2 && polygon[0] == polygon[^1])
                polygon.RemoveAt(polygon.Count - 1);
            if (polygon.Count >= 2)
                result.Add(polygon);
        }
        return result;
    }

    /// <summary>The normals at both ends of each side of an outline: shared with the next side where the corner is smooth.</summary>
    private static (Vector2 Start, Vector2 End)[] SideNormals(List<Vector2> polygon)
    {
        var count = polygon.Count;
        var sides = new Vector2[count];
        for (var i = 0; i < count; i++)
        {
            var along = polygon[(i + 1) % count] - polygon[i];
            sides[i] = along.LengthSquared() > 0 ? Vector2.Normalize(new Vector2(along.Y, -along.X)) : Vector2.UnitY;
        }
        static Vector2 At(Vector2 own, Vector2 other) => Vector2.Dot(own, other) > SmoothCosine ? Vector2.Normalize(own + other) : own;
        return [.. sides.Select((side, i) => (At(side, sides[(i + count - 1) % count]), At(side, sides[(i + 1) % count])))];
    }

    private List<Facet> Extrude(XElement element, OdfProps props)
    {
        var polygons = Polygons(element);
        // In the scene's units (1/100 mm, as LibreOffice writes them).
        var depth = Math.Clamp((Points(props[Dr3d + "depth"]) ?? 0) * 2540 / 72, 0, 1e9f);
        var scale = (float)(OdfNames.Percent(props[Dr3d + "back-scale"]) is { } s ? Math.Clamp(s, 0, 10_000) / 100 : 1);
        var result = new List<Facet>();
        foreach (var polygon in polygons)
        {
            var normals = SideNormals(polygon);
            var center = polygon.Aggregate(Vector2.Zero, (a, b) => a + b) / polygon.Count;
            Vector3 Front(Vector2 p) => new(p.X, p.Y, depth);
            Vector3 Back(Vector2 p) => new(center.X + (p.X - center.X) * scale, center.Y + (p.Y - center.Y) * scale, 0);
            if (props[Dr3d + "close-front"] != "false")
                result.Add(new Facet([.. polygon.Select(Front)]));
            if (depth <= 0)
                continue;
            if (props[Dr3d + "close-back"] != "false")
                result.Add(new Facet([.. polygon.Select(Back).Reverse()]));
            for (var i = 0; i < polygon.Count; i++)
            {
                var (a, b) = (polygon[i], polygon[(i + 1) % polygon.Count]);
                var (start, end) = (new Vector3(normals[i].Start, 0), new Vector3(normals[i].End, 0));
                result.Add(new Facet([Front(a), Back(a), Back(b), Front(b)], scale == 1 ? [start, start, end, end] : null));
            }
        }
        return result;
    }

    private List<Facet> Lathe(XElement element, OdfProps props)
    {
        var polygons = Polygons(element);
        var steps = Segments(props, "horizontal-segments", 24);
        // More than a full turn looks like one (the back scale isn't drawn along the turn).
        var end = props[Dr3d + "end-angle"] is { } angle && Degrees(angle, wrap: false) is > 0 and var a ? Math.Min(a, 360) : 360;
        var full = Math.Abs(end - 360) < 1e-3;
        var sweep = end * MathF.PI / 180;
        Vector3 At(Vector2 p, int step)
        {
            var t = sweep * step / steps;
            return new Vector3(p.X * MathF.Cos(t), p.Y, -p.X * MathF.Sin(t));
        }
        var result = new List<Facet>();
        foreach (var polygon in polygons)
        {
            var normals = SideNormals(polygon);
            for (var step = 0; step < steps; step++)
                for (var i = 0; i < polygon.Count - (full ? 1 : 0); i++)
                {
                    var (p, q) = (polygon[i], polygon[(i + 1) % polygon.Count]);
                    var (from, to) = normals[i];
                    result.Add(new Facet([At(p, step), At(q, step), At(q, step + 1), At(p, step + 1)], [At(from, step), At(to, step), At(to, step + 1), At(from, step + 1)]));
                }
            if (!full)
            {
                if (props[Dr3d + "close-front"] != "false")
                    result.Add(new Facet([.. polygon.Select(p => At(p, 0))]));
                if (props[Dr3d + "close-back"] != "false")
                    result.Add(new Facet([.. polygon.Select(p => At(p, steps)).Reverse()]));
            }
        }
        return result;
    }

    /// <summary>A vector3D ("(x y z)"); null when it is none.</summary>
    private static Vector3? Vector(string? value)
    {
        var parts = (value ?? "").Trim().TrimStart('(').TrimEnd(')').Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3)
            return null;
        var numbers = new float[3];
        for (var i = 0; i < 3; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
                return null;
            numbers[i] = (float)Math.Clamp(v, -1e9, 1e9);
        }
        return new Vector3(numbers[0], numbers[1], numbers[2]);
    }

    /// <summary>
    /// A dr3d:transform (19.107) as a matrix for row vectors (System.Numerics): the transforms applied in the order given
    /// (the first one to the point last, as SVG and draw:transform have it).
    /// </summary>
    private static Matrix4x4 Transform3D(string? transform)
    {
        var result = Matrix4x4.Identity;
        if (string.IsNullOrWhiteSpace(transform))
            return result;
        var at = 0;
        for (var count = 0; count < MaxTransformOperations && at < transform.Length; count++)
        {
            var open = transform.IndexOf('(', at);
            var close = open < 0 ? -1 : transform.IndexOf(')', open);
            if (close < 0)
                break;
            var name = transform[at..open].Trim();
            var values = transform[(open + 1)..close].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                .Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? (float)Math.Clamp(n, -1e9, 1e9) : 0f)
                .ToArray();
            at = close + 1;
            float V(int i) => i < values.Length ? values[i] : 0;
            float Angle(int i) => V(i) * MathF.PI / 180;
            Matrix4x4? operation = name switch
            {
                // ( a d g j / b e h k / c f i l ) for column vectors: the transpose for row vectors.
                "matrix" when values.Length >= 12 => new Matrix4x4(V(0), V(1), V(2), 0, V(3), V(4), V(5), 0, V(6), V(7), V(8), 0, V(9), V(10), V(11), 1),
                "rotatex" => Matrix4x4.CreateRotationX(Angle(0)),
                "rotatey" => Matrix4x4.CreateRotationY(Angle(0)),
                "rotatez" => Matrix4x4.CreateRotationZ(Angle(0)),
                "scale" => Matrix4x4.CreateScale(V(0), values.Length > 1 ? V(1) : V(0), values.Length > 2 ? V(2) : V(0)),
                "translate" => Matrix4x4.CreateTranslation(V(0), V(1), V(2)),
                _ => null,
            };
            // The later operation is applied to the point first.
            if (operation is { } op)
                result = op * result;
        }
        return result;
    }
}
