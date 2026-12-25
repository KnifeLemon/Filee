// The slide renderer's 3D (SlideThreeD), of shapes and of letters (ECMA-376 Part 1, 20.1.5 and 20.1.10.9, .30, .47, .50):
//
// - The front face turned in space about the box's centre and projected (parallel, oblique or in perspective), so fills,
//   pictures and lines turn with it and stay vector. Text on it turns with it: in one piece in a parallel view, letter by
//   letter (each through its own place in the view) in perspective, so it can still be selected.
// - The extrusion: the sides between the front outline and the same outline the depth behind, and the back face, shaded
//   by their normals and drawn back to front; a face turned away from the viewer is drawn under its sides.
// - Bevels: a picture of light and shade over the face, clipped to its outline. Each point's height comes from its
//   distance to the outline and the bevel's profile, its normal from the height's slope, its shade from the lights and
//   the material. The outline itself doesn't move, and the back edge's bevel is not drawn.
// - Contour: the outline stroked under the face and the back.
//
// The standard names the light rigs, materials and bevel profiles but doesn't define how they look: the numbers here
// (Lights, Surface, Slope) are Filee's own, so that a flat face square to the viewer keeps its own colour and the rest is
// lighter or darker from there. LibreOffice's older extrusions (no light rig) are lit from the upper left, the face as is.

using Filee.Engines.Rendering;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Slides;

internal sealed partial class SlideRenderer
{
    /// <summary>Points of a shape's outlines drawn as an extrusion's edge at most (curves are cut into straight pieces).</summary>
    private const int MaxExtrusionPoints = 8192;

    /// <summary>Points of the letters of one text drawn as extrusions at most; longer text has no depth.</summary>
    private const int MaxLetterPoints = 60_000;

    /// <summary>Straight pieces per curve of an outline drawn as an extrusion's edge.</summary>
    private const int CurvePieces = 8;

    /// <summary>The viewer's distance in perspective without a field of view, in sizes of the shape's larger side.</summary>
    private const float ViewerDistance = 3;

    /// <summary>Glyphs of a text set letter by letter in perspective at most; longer text is turned in one piece.</summary>
    private const int MaxPerspectiveGlyphs = 5000;

    /// <summary>Pixels of a bevel's picture at most.</summary>
    private const long MaxBevelPixels = 3_000_000;

    /// <summary>The light of extrusions without a rig: from the upper left, in front (y down, z towards the viewer).</summary>
    private static readonly (float X, float Y, float Z) Light = Normalize(-0.4f, -0.6f, 0.7f);

    // ───────────────────────── Projection ─────────────────────────

    /// <summary>How far the viewer is from a box in perspective.</summary>
    private static float Distance(SlideThreeD three, float width, float height)
    {
        var size = Math.Max(1, Math.Max(width, height));
        return three.FieldOfView > 0 && float.IsFinite(three.FieldOfView)
            ? size / 2 / MathF.Tan(Math.Clamp(three.FieldOfView, 1, 150) * MathF.PI / 360)
            : ViewerDistance * size;
    }

    /// <summary>
    /// The front face of a solid turned in space, mapping the box's own coordinates onto the flat box: null for one that
    /// faces the viewer.
    /// </summary>
    private static SKMatrix? Front(SlideThreeD three, float w, float h)
    {
        if (three.IsFlat)
            return null;
        var r = Rotation(three);
        SKMatrix face;
        if (three.Perspective)
        {
            var d = Distance(three, w, h);
            face = new SKMatrix(r[0], r[1], 0, r[3], r[4], 0, -r[6] / d, -r[7] / d, 1);
        }
        else
        {
            var (sx, sy) = Skew(three);
            face = new SKMatrix(r[0] + sx * r[6], r[1] + sx * r[7], 0, r[3] + sy * r[6], r[4] + sy * r[7], 0, 0, 0, 1);
        }
        return SKMatrix.CreateTranslation(w / 2, h / 2).PreConcat(face).PreConcat(SKMatrix.CreateTranslation(-w / 2, -h / 2));
    }

    /// <summary>The turn of a 3D shape, row-major 3 × 3: about z first, then y, then x (ODF's order).</summary>
    private static float[] Rotation(SlideThreeD three)
    {
        static float Rad(float degrees) => float.IsFinite(degrees) ? degrees * MathF.PI / 180 : 0;
        var (a, b, c) = (Rad(three.RotationX), Rad(three.RotationY), Rad(three.RotationZ));
        // x: y' = y cos a − z sin a, z' = y sin a + z cos a (the top goes away for a > 0, y being down).
        float[] rx = [1, 0, 0, 0, MathF.Cos(a), -MathF.Sin(a), 0, MathF.Sin(a), MathF.Cos(a)];
        // y: x' = x cos b + z sin b, z' = −x sin b + z cos b (the right side goes away).
        float[] ry = [MathF.Cos(b), 0, MathF.Sin(b), 0, 1, 0, -MathF.Sin(b), 0, MathF.Cos(b)];
        // z: clockwise on the page.
        float[] rz = [MathF.Cos(c), -MathF.Sin(c), 0, MathF.Sin(c), MathF.Cos(c), 0, 0, 0, 1];
        return Multiply(rx, Multiply(ry, rz));
    }

    private static float[] Multiply(float[] m, float[] n)
    {
        var result = new float[9];
        for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
                result[i * 3 + j] = m[i * 3] * n[j] + m[i * 3 + 1] * n[3 + j] + m[i * 3 + 2] * n[6 + j];
        return result;
    }

    /// <summary>How far a point moves on the page per point of depth towards the viewer, in an oblique parallel view.</summary>
    private static (float X, float Y) Skew(SlideThreeD three)
    {
        if (three.Perspective || !(three.SkewAmount > 0) || !float.IsFinite(three.SkewAngle))
            return (0, 0);
        var amount = Math.Min(three.SkewAmount, 10);
        var angle = three.SkewAngle * MathF.PI / 180;
        // A point behind (z < 0) moves along the angle, counter-clockwise from the right with y up.
        return (-amount * MathF.Cos(angle), amount * MathF.Sin(angle));
    }

    private static (float X, float Y, float Z) Normalize(float x, float y, float z)
    {
        var length = MathF.Sqrt(x * x + y * y + z * z);
        return length > 0 ? (x / length, y / length, z / length) : (0, 0, 1);
    }

    // ───────────────────────── Solids ─────────────────────────

    /// <summary>The solid a shape makes, with its box's coordinates → the page's; null for a flat shape.</summary>
    private Solid3D? Solid(SlideShape shape, SKMatrix matrix)
    {
        if (shape.ThreeD is not { } three || three.IsFlat && !three.HasSurface || shape.Fill is null && shape.Line is null)
            return null;
        var paths = shape.Paths.Where(p => p.Fill != PathFill.None || p.Stroke).Select(p => p.Path).ToList();
        var color = three.Color ?? (shape.Fill is { } fill ? SlidePaint.Representative(fill) : shape.Line is { } line ? SlidePaint.Representative(line.Fill) : SKColors.Gray);
        // The edge of a shape with an outline is the outline's outer one.
        var width = shape.Line is { } edge && shape.Fill is not null ? Math.Max(edge.Width, SlideLine.Hairline) : 0;
        return new Solid3D(this, three, new SKSize(shape.Bounds.Width, shape.Bounds.Height), matrix, Outlines(paths),
            canvas => Outlines(canvas, shape, SKMatrix.Identity, new SKRect(0, 0, shape.Bounds.Width, shape.Bounds.Height), SKColors.Black), _ => color, width);
    }

    /// <summary>A turned, extruded, bevelled body in its box's coordinates.</summary>
    /// <param name="outlines">The polygons of its edge.</param>
    /// <param name="mask">Draws its face in one opaque colour, in the box's coordinates.</param>
    /// <param name="color">The colour of the sides behind outline i.</param>
    /// <param name="edgeWidth">The width of the line round the face, half of it outside the outlines.</param>
    private sealed class Solid3D(SlideRenderer renderer, SlideThreeD three, SKSize size, SKMatrix matrix, List<List<SKPoint>> outlines,
        Action<SKCanvas> mask, Func<int, SKColor> color, float edgeWidth)
    {
        private readonly float[] _r = Rotation(three);
        private readonly SKMatrix _front = Front(three, size.Width, size.Height) ?? SKMatrix.Identity;
        private readonly float _depth = float.IsFinite(three.Depth) ? Math.Clamp(three.Depth, 0, 10 * Math.Max(1, Math.Max(size.Width, size.Height))) : 0;

        /// <summary>The box's coordinates → the page, for the front face.</summary>
        public SKMatrix Face => matrix.PreConcat(_front);

        /// <summary>Its face is seen without perspective.</summary>
        public bool IsAffine => _front.Persp0 == 0 && _front.Persp1 == 0;

        public bool IsTranslucent => Surface.Of(three.Material).Alpha < 1;

        private float Contour => float.IsFinite(three.ContourWidth) ? Math.Clamp(three.ContourWidth, 0, 200) : 0;

        /// <summary>The page area the solid takes whose face takes <paramref name="flat"/> in the box's coordinates.</summary>
        public SKRect Bounds(SKRect flat)
        {
            var area = SKRect.Empty;
            flat = SKRect.Inflate(flat, Contour + 1, Contour + 1);
            foreach (var z in new[] { 0, -_depth })
                foreach (var corner in new[] { new SKPoint(flat.Left, flat.Top), new SKPoint(flat.Right, flat.Top), new SKPoint(flat.Right, flat.Bottom), new SKPoint(flat.Left, flat.Bottom) })
                {
                    var p = Project(corner, z).Point;
                    area = Union(area, new SKRect(p.X - 1, p.Y - 1, p.X + 1, p.Y + 1));
                }
            return Finite(matrix.MapRect(area));
        }

        private (SKPoint Point, float Z) Project(SKPoint p, float z)
        {
            var (cx, cy) = (size.Width / 2, size.Height / 2);
            var (x, y) = (p.X - cx, p.Y - cy);
            var X = _r[0] * x + _r[1] * y + _r[2] * z;
            var Y = _r[3] * x + _r[4] * y + _r[5] * z;
            var Z = _r[6] * x + _r[7] * y + _r[8] * z;
            if (three.Perspective)
            {
                var d = Distance(three, size.Width, size.Height);
                var s = d / Math.Max(d - Z, d * 0.05f);
                return (new SKPoint(cx + X * s, cy + Y * s), Z);
            }
            var (sx, sy) = Skew(three);
            return (new SKPoint(cx + X + sx * Z, cy + Y + sy * Z), Z);
        }

        /// <summary>A normal of the solid as the viewer sees it, towards the viewer.</summary>
        private (float X, float Y, float Z) Seen(float x, float y, float z)
        {
            var (nx, ny, nz) = Normalize(_r[0] * x + _r[1] * y + _r[2] * z, _r[3] * x + _r[4] * y + _r[5] * z, _r[6] * x + _r[7] * y + _r[8] * z);
            return nz < 0 ? (-nx, -ny, -nz) : (nx, ny, nz);
        }

        private SKColor Side(SKColor basis, float x, float y, float z)
        {
            var normal = Seen(x, y, z);
            float k;
            if (three.Light is null)
                k = 0.35f + 0.55f * Math.Max(0, normal.X * Light.X + normal.Y * Light.Y + normal.Z * Light.Z);
            else
                k = Math.Clamp(Lit.Of(three).Shade(normal).Diffuse, 0.25f, 1.1f);
            byte Channel(byte c) => (byte)Math.Min(255, c * k);
            return new SKColor(Channel(basis.Red), Channel(basis.Green), Channel(basis.Blue), basis.Alpha);
        }

        /// <summary>The whole solid, its front face drawn by <paramref name="face"/> (through <see cref="Face"/>).</summary>
        public void Draw(SKCanvas canvas, Action face)
        {
            var veil = Surface.Of(three.Material).Alpha;
            if (veil < 1)
            {
                using var paint = new SKPaint { Color = SKColors.Black.WithAlpha((byte)(veil * 255)) };
                canvas.SaveLayer(paint);
            }
            var away = _r[8] < 0;
            if (Contour > 0)
                Edge(canvas);
            if (away)
                face();
            if (_depth > 0 && outlines.Count > 0)
                Extrusion(canvas, away);
            if (!away)
            {
                face();
                Relief(canvas);
            }
            if (veil < 1)
                canvas.Restore();
        }

        /// <summary>What lies under a face that is drawn on its own (letters stay text): contour, back and sides.</summary>
        public void Under(SKCanvas canvas)
        {
            if (Contour > 0)
                Edge(canvas);
            if (_depth > 0 && outlines.Count > 0)
                Extrusion(canvas, _r[8] < 0);
        }

        /// <summary>What lies over such a face: its light and shade.</summary>
        public void Over(SKCanvas canvas)
        {
            if (_r[8] >= 0)
                Relief(canvas);
        }

        /// <summary>The contour: a line round the front and the back face, under them.</summary>
        private void Edge(SKCanvas canvas)
        {
            using var paint = new SKPaint
            {
                Color = three.ContourColor ?? SKColors.Black,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2 * Contour + edgeWidth,
                StrokeJoin = SKStrokeJoin.Round,
            };
            canvas.Save();
            canvas.Concat(in matrix);
            foreach (var z in _depth > 0 ? new[] { -_depth, 0 } : [0])
            {
                using var path = new SKPath();
                foreach (var outline in outlines)
                    path.AddPoly([.. outline.Select(p => Project(p, z).Point)]);
                canvas.DrawPath(path, paint);
            }
            canvas.Restore();
        }

        /// <summary>The sides and the back face, farthest first.</summary>
        private void Extrusion(SKCanvas canvas, bool away)
        {
            var faces = new List<(SKPoint[] Points, float Z, SKColor Color)>();
            for (var o = 0; o < outlines.Count; o++)
            {
                var outline = outlines[o];
                var basis = color(o);
                for (var i = 0; i < outline.Count; i++)
                {
                    var (a, b) = (outline[i], outline[(i + 1) % outline.Count]);
                    if (a == b)
                        continue;
                    var (fa, za) = Project(a, 0);
                    var (fb, zb) = Project(b, 0);
                    var (bb, zbb) = Project(b, -_depth);
                    var (ba, zba) = Project(a, -_depth);
                    faces.Add(([fa, fb, bb, ba], (za + zb + zbb + zba) / 4, Side(basis, b.Y - a.Y, a.X - b.X, 0)));
                }
            }
            faces.Sort((x, y) => x.Z.CompareTo(y.Z));
            canvas.Save();
            canvas.Concat(in matrix);
            using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            using var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.5f, StrokeJoin = SKStrokeJoin.Round };
            void Back()
            {
                foreach (var group in Enumerable.Range(0, outlines.Count).GroupBy(color))
                {
                    using var back = new SKPath { FillType = SKPathFillType.EvenOdd };
                    foreach (var o in group)
                        back.AddPoly([.. outlines[o].Select(p => Project(p, -_depth).Point)]);
                    paint.Color = Side(group.Key, 0, 0, -1);
                    canvas.DrawPath(back, paint);
                }
            }
            if (!away)
                Back();
            foreach (var (points, _, shade) in faces)
            {
                using var quad = new SKPath();
                quad.AddPoly(points);
                paint.Color = shade;
                edge.Color = shade;
                canvas.DrawPath(quad, paint);
                // The same colour round each side closes the hairline gaps between neighbours.
                canvas.DrawPath(quad, edge);
            }
            if (away)
                Back();
            canvas.Restore();
        }

        /// <summary>The light and shade on the front face: its bevelled edge, and the face as a whole when it is turned.</summary>
        private void Relief(SKCanvas canvas)
        {
            if (three.Light is null && three.BevelTop is null)
                return;
            var lit = Lit.Of(three);
            var flat = Tone(lit.Shade(Seen(0, 0, 1)), 0.7f, 1.12f);
            var page = Face;
            if (three.BevelTop is not { Width: > 0, Height: > 0 } bevel || !float.IsFinite(bevel.Width) || !float.IsFinite(bevel.Height))
            {
                if (flat.Alpha == 0)
                    return;
                // An even tone needs no pixels: the face's silhouette under a veil.
                using var veil = new SKPaint { Color = SKColors.Black.WithAlpha(flat.Alpha) };
                using var white = flat.Red == 0 ? null : SKColorFilter.CreateBlendMode(SKColors.White, SKBlendMode.SrcIn);
                veil.ColorFilter = white;
                if (!renderer.Layers || white is not null)
                    renderer.Bake(canvas, Bounds(Flat()), 0, target => Veil(target, veil, page));
                else
                    Veil(canvas, veil, page);
                return;
            }
            canvas.Save();
            canvas.Concat(in page);
            Bevel(canvas, lit, bevel, flat);
            canvas.Restore();
        }

        private void Veil(SKCanvas canvas, SKPaint veil, SKMatrix page)
        {
            canvas.SaveLayer(veil);
            canvas.Concat(in page);
            mask(canvas);
            canvas.Restore();
        }

        /// <summary>The face's area in the box's coordinates.</summary>
        private SKRect Flat()
        {
            var area = SKRect.Empty;
            foreach (var outline in outlines)
                foreach (var p in outline)
                    area = Union(area, new SKRect(p.X - 0.01f, p.Y - 0.01f, p.X + 0.01f, p.Y + 0.01f));
            return Finite(SKRect.Inflate(area, edgeWidth / 2 + 1, edgeWidth / 2 + 1));
        }

        /// <summary>The bevelled face's light and shade as a picture in the box's coordinates.</summary>
        private void Bevel(SKCanvas canvas, Lit lit, SlideBevel bevel, SKColor flat)
        {
            var area = Flat();
            if (!(area.Width > 0 && area.Height > 0))
                return;
            var matrixScale = Math.Max(canvas.TotalMatrix.MapVector(1, 0).Length, canvas.TotalMatrix.MapVector(0, 1).Length);
            var scale = Math.Clamp(float.IsFinite(matrixScale) ? matrixScale : 1, SharpScale, 16);
            var limit = renderer._effectPixels > MaxTotalPixels ? MaxLatePixels : MaxBevelPixels;
            scale = Math.Min(scale, MathF.Sqrt(limit / (area.Width * area.Height)));
            var width = (int)Math.Clamp(Math.Ceiling(area.Width * scale), 1, 16384);
            var height = (int)Math.Clamp(Math.Ceiling(area.Height * scale), 1, 16384);
            renderer._effectPixels += (long)width * height;
            renderer._cancellationToken.ThrowIfCancellationRequested();

            using var cover = new SKBitmap(new SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul));
            using (var target = new SKCanvas(cover))
            {
                target.Clear(SKColors.Transparent);
                target.Scale(scale);
                target.Translate(-area.Left, -area.Top);
                mask(target);
            }
            var stride = cover.RowBytes;
            var coverage = cover.GetPixelSpan();
            var distance = DistanceField.Signed(coverage, width, height, stride);
            var reach = Math.Min(bevel.Width, 1000) * scale;
            var steep = Math.Min(bevel.Height, 1000) / Math.Min(bevel.Width, 1000);
            using var picture = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            var pixels = new byte[(long)width * height * 4];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var alpha = coverage[y * stride + x];
                    if (alpha == 0)
                        continue;
                    var i = y * width + x;
                    var tone = flat;
                    var d = Math.Max(0, distance[i]);
                    if (d < reach)
                    {
                        // The way in from the edge, and how steeply the surface rises along it.
                        var gx = distance[y * width + Math.Min(x + 1, width - 1)] - distance[y * width + Math.Max(x - 1, 0)];
                        var gy = distance[Math.Min(y + 1, height - 1) * width + x] - distance[Math.Max(y - 1, 0) * width + x];
                        var length = MathF.Sqrt(gx * gx + gy * gy);
                        if (length > 1e-4f)
                        {
                            var slope = Slope(bevel.Preset, Math.Clamp(d / reach, 0, 1)) * steep * Math.Min(1, length / 1.4f);
                            tone = Tone(lit.Shade(Seen(-slope * gx / length, -slope * gy / length, 1)), 0.12f, 2.2f);
                        }
                    }
                    pixels[i * 4] = tone.Red;
                    pixels[i * 4 + 1] = tone.Green;
                    pixels[i * 4 + 2] = tone.Blue;
                    pixels[i * 4 + 3] = (byte)(tone.Alpha * alpha / 255);
                }
            }
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, picture.GetPixels(), pixels.Length);
            picture.SetImmutable();
            using var image = SKImage.FromBitmap(picture);
            canvas.DrawImage(image, SKRect.Create(area.Left, area.Top, width / scale, height / scale), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        }

        /// <summary>What lies over a colour to make it lighter or darker: black or white with an opacity.</summary>
        private static SKColor Tone((float Diffuse, float Shine) light, float darkest, float lightest)
        {
            var k = Math.Clamp(light.Diffuse, darkest, lightest);
            var shine = Math.Clamp(light.Shine, 0, 0.9f);
            if (k <= 1 && shine <= 1 - k)
                return SKColors.Black.WithAlpha((byte)((1 - k - shine) * 255));
            return SKColors.White.WithAlpha((byte)(Math.Clamp((k - 1) * 0.55f + shine, 0, 0.92f) * 255));
        }
    }

    // ───────────────────────── Bevels ─────────────────────────

    /// <summary>
    /// How steeply a bevel's profile rises (its height and width taken as 1) at <paramref name="t"/> of the way in from
    /// the edge. The standard only names the profiles (ST_BevelPresetType).
    /// </summary>
    private static float Slope(string preset, float t) => preset switch
    {
        // Up over the first part, then a shallow dip before the face.
        "relaxedInset" => t < 0.55f ? 2.6f * MathF.Sin(MathF.PI * t / 0.55f) : -0.45f * MathF.Sin(MathF.PI * (t - 0.55f) / 0.45f),
        "slope" => 2 * t,
        "cross" => t is < 0.3f or > 0.7f ? 1.6f : 0,
        "angle" => 1,
        "softRound" => 6 * t * (1 - t),
        "convex" => 2 * (1 - t),
        "coolSlant" => t < 0.2f ? 2.5f : t < 0.35f ? 0 : 0.75f,
        // A groove: up to the rim, then down into the face.
        "divot" => t < 0.4f ? 1.8f * MathF.Cos(MathF.PI / 2 * t / 0.4f) : -1.4f * MathF.Sin(MathF.PI * (t - 0.4f) / 0.6f),
        "riblet" => 1.8f * MathF.Cos(MathF.PI * 3 * t),
        "hardEdge" => t < 0.6f ? 1.7f : 0,
        "artDeco" => t % (1f / 3) < 1f / 6 ? 2 : 0,
        // circle: a quarter of one.
        _ => Math.Min(5, (1 - t) / MathF.Sqrt(Math.Max(1e-4f, 1 - (1 - t) * (1 - t)))),
    };

    // ───────────────────────── Lights and materials ─────────────────────────

    /// <summary>
    /// How a material takes light: <paramref name="Contrast"/> is how strongly shade shows, <paramref name="Shine"/> how
    /// bright its highlights are and <paramref name="Focus"/> how small.
    /// </summary>
    private readonly record struct Surface(float Contrast, float Shine, float Focus, float Alpha = 1)
    {
        /// <summary>ST_PresetMaterialType.</summary>
        public static Surface Of(string? material) => material switch
        {
            "matte" or "legacyMatte" => new(1, 0, 1),
            "plastic" or "legacyPlastic" => new(1, 0.55f, 24),
            "metal" or "legacyMetal" => new(1.45f, 0.6f, 12),
            "softmetal" => new(1.2f, 0.35f, 8),
            "dkEdge" => new(1.5f, 0.15f, 12),
            "softEdge" => new(0.65f, 0.08f, 6),
            "flat" => new(0.15f, 0, 1),
            "powder" => new(0.75f, 0.05f, 4),
            "translucentPowder" => new(0.75f, 0.05f, 4, 0.75f),
            "clear" => new(0.8f, 0.6f, 30, 0.5f),
            // warmMatte, the default.
            _ => new(0.9f, 0.12f, 8),
        };
    }

    /// <summary>The lights of a solid with its material.</summary>
    private sealed class Lit(float ambient, (float X, float Y, float Z, float Power)[] lights, Surface surface)
    {
        private readonly (float X, float Y, float Z, float Power, float Hx, float Hy, float Hz)[] _lights = [.. lights.Select(l =>
        {
            var (x, y, z) = Normalize(l.X, l.Y, l.Z);
            var half = Normalize(x, y, z + 1);
            return (x, y, z, l.Power, half.X, half.Y, half.Z);
        })];
        private readonly float _front = Math.Max(0.05f, ambient + lights.Sum(l => l.Power * Math.Max(0, Normalize(l.X, l.Y, l.Z).Z)));
        private readonly float _shine = lights.Sum(l => l.Power * MathF.Pow(Math.Max(0, Normalize(l.X, l.Y, l.Z + MathF.Sqrt(l.X * l.X + l.Y * l.Y + l.Z * l.Z)).Z), surface.Focus)) * surface.Shine;

        /// <summary>The rig and material of <paramref name="three"/>; the default rig without one.</summary>
        public static Lit Of(SlideThreeD three)
        {
            // Ambient light, then the lights as the rig stands with its direction "t": x right, y down, z to the viewer.
            var (ambient, lights) = three.Light?.Rig switch
            {
                "balanced" => (0.4f, new[] { (-0.6f, -0.7f, 0.8f, 0.5f), (0.8f, -0.2f, 0.7f, 0.3f), (0, 0.9f, 0.4f, 0.15f) }),
                "soft" => (0.5f, [(-0.3f, -0.8f, 0.9f, 0.55f), (0.6f, 0.2f, 0.9f, 0.15f)]),
                "harsh" or "legacyHarsh1" or "legacyHarsh2" or "legacyHarsh3" or "legacyHarsh4" => (0.12f, [(-0.6f, -0.8f, 0.6f, 1f)]),
                "flood" or "legacyFlat1" or "legacyFlat2" or "legacyFlat3" or "legacyFlat4" => (0.65f, [(-0.3f, -0.5f, 1f, 0.35f)]),
                "contrasting" => (0.2f, [(-0.8f, -0.5f, 0.5f, 0.7f), (0.8f, 0.5f, 0.5f, 0.45f)]),
                "morning" or "sunrise" => (0.35f, [(-0.9f, -0.4f, 0.6f, 0.75f)]),
                "sunset" => (0.3f, [(0.9f, -0.3f, 0.6f, 0.75f)]),
                "chilly" or "freezing" => (0.45f, [(-0.4f, -0.8f, 0.7f, 0.55f), (0.5f, 0.3f, 0.6f, 0.2f)]),
                "flat" => (0.85f, [(0f, -0.3f, 1f, 0.15f)]),
                "twoPt" => (0.3f, [(-0.6f, -0.6f, 0.8f, 0.6f), (0.7f, -0.3f, 0.7f, 0.35f)]),
                "glow" => (0.5f, [(0f, -1f, 0.25f, 0.5f), (0f, 0.9f, 0.4f, 0.25f)]),
                "brightRoom" => (0.6f, [(-0.5f, -0.7f, 0.8f, 0.4f), (0.6f, -0.4f, 0.8f, 0.2f)]),
                // threePt, legacyNormal*: a key light, a weaker one from the other side and one from behind.
                _ => (0.25f, [(-0.5f, -0.75f, 0.85f, 0.65f), (0.9f, -0.05f, 0.6f, 0.22f), (0f, -0.95f, -0.1f, 0.2f)]),
            };
            var turn = three.Light?.Direction switch { "tr" => 45f, "r" => 90, "br" => 135, "b" => 180, "bl" => 225, "l" => 270, "tl" => 315, _ => 0 };
            if (three.Light is { Turn: var more } && float.IsFinite(more))
                turn += more;
            var (sin, cos) = MathF.SinCos(turn * MathF.PI / 180);
            return new Lit(ambient, [.. lights.Select(l => (l.Item1 * cos - l.Item2 * sin, l.Item1 * sin + l.Item2 * cos, l.Item3, l.Item4))], Surface.Of(three.Material));
        }

        /// <summary>
        /// How much lighter a surface with this normal is than one square to the viewer (1 = the same), and the
        /// highlight on it beyond that one's.
        /// </summary>
        public (float Diffuse, float Shine) Shade((float X, float Y, float Z) normal)
        {
            var (light, shine) = (ambient, 0f);
            foreach (var l in _lights)
            {
                light += l.Power * Math.Max(0, normal.X * l.X + normal.Y * l.Y + normal.Z * l.Z);
                if (surface.Shine > 0)
                    shine += l.Power * MathF.Pow(Math.Max(0, normal.X * l.Hx + normal.Y * l.Hy + normal.Z * l.Hz), surface.Focus);
            }
            return (1 + (light / _front - 1) * surface.Contrast, Math.Max(0, shine * surface.Shine - _shine));
        }
    }

    // ───────────────────────── Text ─────────────────────────

    /// <summary>A shape's text on the page: turned with its solid, or letters that are solids of their own.</summary>
    private PageContent ShapeText(PageContent page, SlideShape shape, SlideTextFrame frame, SKMatrix upright, Solid3D? solid)
    {
        var size = new SKSize(shape.Bounds.Width, shape.Bounds.Height);
        var pageSize = new SKSize(page.Width, page.Height);
        var flipped = shape.FlipVertical ? SKMatrix.CreateRotationDegrees(180, size.Width / 2, size.Height / 2) : SKMatrix.Identity;
        var text = Text(pageSize, frame, size, flipped);
        var letters = frame.ThreeD is { } own && (!own.IsFlat || own.HasSurface) ? own : null;
        // A shape turns its text with it also where it has nothing else to draw.
        var turned = solid is not null || shape.ThreeD is { IsFlat: false } ? shape.ThreeD : null;
        var front = turned is null ? null : Front(turned, size.Width, size.Height);
        var result = new PageContent(page.Width, page.Height);
        if (letters is null)
        {
            Turned(result, text, upright, front);
            return result;
        }

        // Letters: their sides and back under them, the light and shade of their bevels over them.
        if (Front(letters, size.Width, size.Height) is { } face)
            front = front is { } outer ? outer.PreConcat(face) : face;
        var items = text.Items.Where(i => i is GlyphItem { Run: { Glyphs.Length: > 0, Color.Alpha: > 1 } } or DrawingItem { Letters: not null }).ToList();
        var outlines = new List<List<SKPoint>>();
        var colors = new List<SKColor>();
        foreach (var item in items)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SKPath path;
            SKColor color;
            if (item is GlyphItem { Run: var run })
            {
                (path, color) = (SlideOutput.Outline(run), run.Color);
            }
            else
            {
                var drawing = (DrawingItem)item;
                path = new SKPath(drawing.Letters!.Path);
                path.Transform(drawing.Place);
                color = SlidePaint.Representative(drawing.Letters.Fill ?? drawing.Letters.Line?.Fill ?? new SolidFill(SKColors.Gray));
            }
            using (path)
            {
                var polygons = Outlines([path], MaxLetterPoints - outlines.Sum(o => o.Count) + 1);
                outlines.AddRange(polygons);
                colors.AddRange(Enumerable.Repeat(letters.Color ?? color, polygons.Count));
            }
        }
        if (outlines.Sum(o => o.Count) > MaxLetterPoints)
            letters = letters with { Depth = 0, ContourWidth = 0 };
        // The body's own turn holds for the letters on it too; it comes with the matrix.
        var place = turned is null || Front(turned, size.Width, size.Height) is not { } bodyTurn ? upright : upright.PreConcat(bodyTurn);
        var words = new Solid3D(this, letters, size, place, outlines, canvas =>
        {
            foreach (var item in items)
                Ink(canvas, item, SKColors.Black);
        }, i => colors[i], 0);
        var turnedText = new PageContent(page.Width, page.Height);
        Turned(turnedText, text, upright, front);
        result.Draw(canvas => words.Under(canvas));
        foreach (var item in turnedText.Items)
            result.Add(item);
        // (An SVG knows no perspective: the light on such letters is a picture there.)
        result.Draw(canvas =>
        {
            if (Layers || words.IsAffine)
                words.Over(canvas);
            else
                Bake(canvas, words.Bounds(new SKRect(0, 0, size.Width, size.Height)), 0, words.Over);
        });
        return result;
    }

    /// <summary>Puts laid-out text (box coordinates) on the page through its face's projection.</summary>
    private void Turned(PageContent page, PageContent text, SKMatrix upright, SKMatrix? front)
    {
        if (front is not { } face)
        {
            page.Add(text, upright);
            return;
        }
        if (face.Persp0 == 0 && face.Persp1 == 0 || text.Items.OfType<GlyphItem>().Sum(g => (long)g.Run.Glyphs.Length) > MaxPerspectiveGlyphs)
        {
            page.Add(text, upright.PreConcat(new SKMatrix(face.ScaleX, face.SkewX, face.TransX, face.SkewY, face.ScaleY, face.TransY, 0, 0, 1)));
            return;
        }
        // In perspective no flat turn fits a whole line, but one fits each letter well.
        foreach (var item in text.Items)
        {
            var layer = new PageContent(page.Width, page.Height);
            if (item is not GlyphItem { Run: { Glyphs.Length: > 0 } run })
            {
                // Letters and lines take the projection themselves: a canvas that writes SVG has none.
                var projected = item is DrawingItem drawing && HasOutline(item) ? Projected(drawing, face) : null;
                layer.Add(projected ?? item);
                page.Add(layer, item is GlyphItem || projected is not null ? upright : upright.PreConcat(face));
                continue;
            }
            foreach (var part in Clusters(run))
            {
                var place = part.Transform ?? SKMatrix.Identity;
                var middle = place.MapPoint(new SKPoint((part.Positions[0].X + part.Positions[^1].X) / 2 + part.Size * 0.25f, part.Positions[0].Y - part.Size * 0.3f));
                layer = new PageContent(page.Width, page.Height);
                layer.DrawGlyphs(part);
                page.Add(layer, upright.PreConcat(Near(face, middle)));
            }
        }
    }

    private DrawingItem Projected(DrawingItem drawing, SKMatrix face)
    {
        var matrix = face.PreConcat(drawing.Place);
        var path = drawing.Letters is { } own ? new SKPath(own.Path) : Path(drawing.Bars!, SKMatrix.Identity);
        path.Transform(matrix);
        return Inked(drawing.Letters is { } letters ? letters with { Path = path, Box = matrix.MapRect(letters.Box) }
            : new SlideLetters(path, new SolidFill(drawing.Bars!.Count > 0 ? drawing.Bars[0].Color : SKColors.Transparent), null, path.Bounds), drawing.Effects);
    }

    /// <summary>A run cluster by cluster; the run itself when its clusters don't run forward.</summary>
    private static IEnumerable<GlyphRun> Clusters(GlyphRun run)
    {
        for (var i = 1; i < run.Clusters.Length; i++)
        {
            if (run.Clusters[i] < run.Clusters[i - 1])
            {
                yield return run;
                yield break;
            }
        }
        var start = 0;
        while (start < run.Glyphs.Length)
        {
            var end = start + 1;
            while (end < run.Glyphs.Length && run.Clusters[end] == run.Clusters[start])
                end++;
            yield return VerticalText.Part(run, start, end);
            start = end;
        }
    }

    /// <summary>The flat mapping that is closest to the projection <paramref name="m"/> near <paramref name="at"/>.</summary>
    private static SKMatrix Near(SKMatrix m, SKPoint at)
    {
        var w = m.Persp0 * at.X + m.Persp1 * at.Y + m.Persp2;
        if (!(Math.Abs(w) > 1e-3f))
            w = 1e-3f;
        var p = new SKPoint((m.ScaleX * at.X + m.SkewX * at.Y + m.TransX) / w, (m.SkewY * at.X + m.ScaleY * at.Y + m.TransY) / w);
        var (a, b) = ((m.ScaleX - p.X * m.Persp0) / w, (m.SkewX - p.X * m.Persp1) / w);
        var (c, d) = ((m.SkewY - p.Y * m.Persp0) / w, (m.ScaleY - p.Y * m.Persp1) / w);
        return new SKMatrix(a, b, p.X - a * at.X - b * at.Y, c, d, p.Y - c * at.X - d * at.Y, 0, 0, 1);
    }

    // ───────────────────────── Outlines ─────────────────────────

    /// <summary>The contours of <paramref name="paths"/> as polygons, curves cut into straight pieces, up to <paramref name="limit"/> points in all.</summary>
    internal static List<List<SKPoint>> Outlines(IEnumerable<SKPath> paths, int limit = MaxExtrusionPoints)
    {
        var result = new List<List<SKPoint>>();
        var total = 0;
        var points = new SKPoint[4];
        foreach (var path in paths)
        {
            using var iterator = path.CreateRawIterator();
            List<SKPoint>? current = null;
            SKPathVerb verb;
            while ((verb = iterator.Next(points)) != SKPathVerb.Done && total < limit)
            {
                switch (verb)
                {
                    case SKPathVerb.Move:
                        if (current is { Count: > 1 })
                            result.Add(current);
                        current = [points[0]];
                        total++;
                        break;
                    case SKPathVerb.Line:
                        current?.Add(points[1]);
                        total++;
                        break;
                    case SKPathVerb.Quad:
                        for (var i = 1; i <= CurvePieces && current is not null; i++)
                        {
                            var t = i / (float)CurvePieces;
                            var u = 1 - t;
                            current.Add(new SKPoint(u * u * points[0].X + 2 * u * t * points[1].X + t * t * points[2].X,
                                u * u * points[0].Y + 2 * u * t * points[1].Y + t * t * points[2].Y));
                        }
                        total += CurvePieces;
                        break;
                    case SKPathVerb.Conic:
                        {
                            var quads = SKPath.ConvertConicToQuads(points[0], points[1], points[2], iterator.ConicWeight(), 1);
                            for (var q = 0; q + 2 < quads.Length && current is not null; q += 2)
                            {
                                for (var i = 1; i <= CurvePieces; i++)
                                {
                                    var t = i / (float)CurvePieces;
                                    var u = 1 - t;
                                    current.Add(new SKPoint(u * u * quads[q].X + 2 * u * t * quads[q + 1].X + t * t * quads[q + 2].X,
                                        u * u * quads[q].Y + 2 * u * t * quads[q + 1].Y + t * t * quads[q + 2].Y));
                                }
                                total += CurvePieces;
                            }
                            break;
                        }
                    case SKPathVerb.Cubic:
                        for (var i = 1; i <= CurvePieces && current is not null; i++)
                        {
                            var t = i / (float)CurvePieces;
                            var u = 1 - t;
                            current.Add(new SKPoint(
                                u * u * u * points[0].X + 3 * u * u * t * points[1].X + 3 * u * t * t * points[2].X + t * t * t * points[3].X,
                                u * u * u * points[0].Y + 3 * u * u * t * points[1].Y + 3 * u * t * t * points[2].Y + t * t * t * points[3].Y));
                        }
                        total += CurvePieces;
                        break;
                }
            }
            if (current is { Count: > 1 })
                result.Add(current);
        }
        return result;
    }
}
