// 2D chemical structure depiction for MOL V2000 files (#954).
//
// Draws the molecule's 2D coordinates (ignoring Z) onto a SkiaSharp SKCanvas: white background, antialiased black
// lines and text, scaled so the median bond length is a fixed pixel size and capped at 4096 px per side.
// One drawing routine serves both PNG (SKBitmap) and SVG (SKSvgCanvas).
//
// Bond conventions:
// - Single (1): solid line; stereo 1 = filled wedge (narrow at atom 1, wide at atom 2), stereo 6 = perpendicular
//   hash lines, stereo 4 = wavy line.
// - Double (2): inside a detected 3–8 membered ring, main axis line plus a shortened inner line inset toward the
//   ring centroid; outside rings, a centred parallel pair.
// - Triple (3): three parallel lines.
// - Aromatic (4): solid outer line plus a dashed inner line inset toward the ring centroid (or a centred solid +
//   dashed pair if not part of a small ring). This is deterministic on all aromatic ring sizes and fused systems.
//
// Atom labels:
// - Carbon skeleton atoms are unlabelled unless charged, isotopically labelled, or isolated (degree 0).
// - Heteroatoms and labelled carbons show implicit hydrogens from standard valences (e.g. O with one bond → OH,
//   N with one bond → NH2), formal charges as trailing superscripts (+, 2−), and isotopes as leading superscripts.
// - Bond lines are clipped cleanly against padded label bounding boxes so bonds never run through text.

using System.Globalization;
using Filee.Core.Conversion;
using Filee.Engines.Cad;
using SkiaSharp;

namespace Filee.Engines.Vector.Chemistry;

/// <summary>Renders a <see cref="MolFile"/> to PNG or SVG with SkiaSharp.</summary>
internal static class MolDepiction
{
    /// <summary>Target length of the median bond in pixels before capping.</summary>
    public const float TargetBondPx = 60f;

    /// <summary>Padding around the molecule extents in pixels before capping.</summary>
    public const float PaddingPx = 48f;

    /// <summary>Minimum output width and height in pixels (keeps single atoms readable).</summary>
    public const int MinSidePx = 128;

    /// <summary>Maximum output width or height in pixels.</summary>
    public const int MaxSidePx = 4096;

    private const float BaseStrokeWidth = 2.4f;
    private const float BaseHashStrokeWidth = 1.8f;
    private const float BaseMainFontSize = 22f;
    private const float BaseScriptFontSize = 15f;
    private const float BaseRingDoubleOffset = 8.5f;
    private const float BaseCenteredDoubleOffset = 4.6f;
    private const float BaseTripleOffset = 6.8f;
    private const float BaseWedgeHalfWidth = 6.5f;
    private const float BaseLabelPad = 4.0f;

    /// <summary>Maximum ring size detected for inset double/aromatic bonds.</summary>
    private const int MaxRingSize = 8;

    /// <summary>Maximum BFS edges scanned per bond during ring detection (DoS guard).</summary>
    private const int MaxRingSearchEdges = 256;

    /// <summary>Renders <paramref name="mol"/> as a PNG file, writing via a sibling temp file.</summary>
    public static void WritePng(MolFile mol, string outputPath, CancellationToken ct = default)
    {
        var layout = BuildLayout(mol, ct);
        using var bitmap = RenderBitmap(layout, ct);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("Skia could not encode the PNG.");

        WriteAtomically(outputPath, stream => encoded.SaveTo(stream), ct);
    }

    /// <summary>Renders <paramref name="mol"/> as an SVG file, writing via a sibling temp file.</summary>
    public static void WriteSvg(MolFile mol, string outputPath, CancellationToken ct = default)
    {
        var layout = BuildLayout(mol, ct);
        WriteAtomically(outputPath, stream =>
        {
            using (var canvas = SKSvgCanvas.Create(new SKRect(0, 0, layout.Width, layout.Height), stream))
                Draw(canvas, layout, ct);
            stream.Flush();
        }, ct);
    }

    /// <summary>Renders <paramref name="mol"/> into an in-memory <see cref="SKBitmap"/> (used by PNG output and tests).</summary>
    internal static SKBitmap RenderBitmap(MolFile mol, CancellationToken ct = default) =>
        RenderBitmap(BuildLayout(mol, ct), ct);

    /// <summary>Computes the 2D screen layout for <paramref name="mol"/>.</summary>
    internal static Layout BuildLayout(MolFile mol, CancellationToken ct = default)
    {
        var atomCount = mol.Atoms.Count;
        var bondCount = mol.Bonds.Count;

        // Adjacency list and bond-order sums for implicit H calculation and ring detection.
        var adjacency = new List<(int Neighbor, int BondIndex)>[atomCount];
        for (var i = 0; i < atomCount; i++)
            adjacency[i] = [];

        var bondOrderSums = new double[atomCount];
        var positiveLengths = new List<double>(bondCount);

        for (var i = 0; i < bondCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var bond = mol.Bonds[i];
            adjacency[bond.Atom1].Add((bond.Atom2, i));
            adjacency[bond.Atom2].Add((bond.Atom1, i));

            var order = bond.Type switch
            {
                MolBondType.Single => 1.0,
                MolBondType.Double => 2.0,
                MolBondType.Triple => 3.0,
                MolBondType.Aromatic => 1.5,
                _ => 1.0,
            };
            bondOrderSums[bond.Atom1] += order;
            bondOrderSums[bond.Atom2] += order;

            var a = mol.Atoms[bond.Atom1];
            var b = mol.Atoms[bond.Atom2];
            var len = double.Hypot(b.X - a.X, b.Y - a.Y);
            if (double.IsFinite(len) && len > 1e-4)
                positiveLengths.Add(len);
        }

        // Scale so the median bond length is TargetBondPx.
        double scale;
        if (positiveLengths.Count > 0)
        {
            positiveLengths.Sort();
            var mid = positiveLengths.Count / 2;
            var median = positiveLengths.Count % 2 == 1
                ? positiveLengths[mid]
                : (positiveLengths[mid - 1] + positiveLengths[mid]) * 0.5;
            scale = TargetBondPx / median;
        }
        else if (atomCount > 1)
        {
            // Disconnected atoms (e.g. salt ions): standard MOL coordinates are roughly in Ångströms (~1.5 Å/bond).
            scale = TargetBondPx / 1.5;
        }
        else
        {
            scale = TargetBondPx;
        }

        if (!double.IsFinite(scale) || scale <= 0)
            throw new ConversionRefusedException("error.mol_not_mol");

        var typeface = CadFonts.Resolve(null, bold: false, italic: false);
        var (capHeightFraction, _) = CadFonts.Metrics(typeface);
        var minusGlyph = typeface.ContainsGlyph('\u2212') ? "\u2212" : "-";

        // Build unscaled labels first to include label extents in the molecule bounding box.
        var rawLabels = new AtomLabel?[atomCount];
        for (var i = 0; i < atomCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var atom = mol.Atoms[i];
            var degree = adjacency[i].Count;
            if (!ShouldLabel(atom, degree))
                continue;
            var implicitH = ImplicitHydrogens(atom, bondOrderSums[i]);
            rawLabels[i] = BuildAtomLabel(atom, implicitH, typeface, (float)capHeightFraction, minusGlyph, 1f);
        }

        // Compute molecule extents in unshrunk depiction coordinates (Y flipped: screen Y points down).
        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var minY = double.PositiveInfinity;
        var maxY = double.NegativeInfinity;

        for (var i = 0; i < atomCount; i++)
        {
            var ax = mol.Atoms[i].X * scale;
            var ay = -mol.Atoms[i].Y * scale;
            if (!double.IsFinite(ax) || !double.IsFinite(ay))
                throw new ConversionRefusedException("error.mol_not_mol");

            if (rawLabels[i] is { } label)
            {
                minX = Math.Min(minX, ax + label.LocalBox.Left);
                maxX = Math.Max(maxX, ax + label.LocalBox.Right);
                minY = Math.Min(minY, ay + label.LocalBox.Top);
                maxY = Math.Max(maxY, ay + label.LocalBox.Bottom);
            }
            else
            {
                minX = Math.Min(minX, ax - BaseWedgeHalfWidth);
                maxX = Math.Max(maxX, ax + BaseWedgeHalfWidth);
                minY = Math.Min(minY, ay - BaseWedgeHalfWidth);
                maxY = Math.Max(maxY, ay + BaseWedgeHalfWidth);
            }
        }

        if (!double.IsFinite(minX) || !double.IsFinite(maxX) || !double.IsFinite(minY) || !double.IsFinite(maxY))
            throw new ConversionRefusedException("error.mol_not_mol");

        var contentW = Math.Max(0, maxX - minX);
        var contentH = Math.Max(0, maxY - minY);
        var rawW = Math.Max(MinSidePx, contentW + 2.0 * PaddingPx);
        var rawH = Math.Max(MinSidePx, contentH + 2.0 * PaddingPx);
        if (!double.IsFinite(rawW) || !double.IsFinite(rawH))
            throw new ConversionRefusedException("error.mol_not_mol");

        // Uniformly cap output to MaxSidePx per side in double precision so extreme coordinates never overflow float.
        var shrink = Math.Min(1.0, MaxSidePx / Math.Max(rawW, rawH));
        if (!double.IsFinite(shrink) || shrink <= 0)
            throw new ConversionRefusedException("error.mol_not_mol");

        var width = Math.Clamp((int)Math.Ceiling(rawW * shrink), MinSidePx, MaxSidePx);
        var height = Math.Clamp((int)Math.Ceiling(rawH * shrink), MinSidePx, MaxSidePx);

        var effectiveScale = scale * shrink;
        var centerX = minX + (maxX - minX) * 0.5;
        var centerY = minY + (maxY - minY) * 0.5;
        var offsetX = width * 0.5 - centerX * shrink;
        var offsetY = height * 0.5 - centerY * shrink;
        if (!double.IsFinite(effectiveScale) || !double.IsFinite(offsetX) || !double.IsFinite(offsetY))
            throw new ConversionRefusedException("error.mol_not_mol");

        var positions = new SKPoint[atomCount];
        for (var i = 0; i < atomCount; i++)
        {
            var sx = mol.Atoms[i].X * effectiveScale + offsetX;
            var sy = -mol.Atoms[i].Y * effectiveScale + offsetY;
            if (!double.IsFinite(sx) || !double.IsFinite(sy) || !float.IsFinite((float)sx) || !float.IsFinite((float)sy))
                throw new ConversionRefusedException("error.mol_not_mol");
            positions[i] = new SKPoint((float)sx, (float)sy);
        }

        var metricScale = (float)Math.Max(shrink, 0.05);
        AtomLabel?[] labels;
        if (shrink < 0.9999)
        {
            labels = new AtomLabel?[atomCount];
            for (var i = 0; i < atomCount; i++)
            {
                if (rawLabels[i] is null)
                    continue;
                var atom = mol.Atoms[i];
                var implicitH = ImplicitHydrogens(atom, bondOrderSums[i]);
                labels[i] = BuildAtomLabel(atom, implicitH, typeface, (float)capHeightFraction, minusGlyph, metricScale);
            }
        }
        else
        {
            labels = rawLabels;
        }

        // Find smallest-ring centroids (3..8 atoms) for double and aromatic bonds.
        var ringCentroids = new SKPoint?[bondCount];
        for (var i = 0; i < bondCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var bond = mol.Bonds[i];
            if (bond.Type is MolBondType.Double or MolBondType.Aromatic)
                ringCentroids[i] = FindSmallestRingCentroid(bond, i, adjacency, positions);
        }

        return new Layout(mol, width, height, metricScale, typeface, positions, labels, ringCentroids);
    }

    private static SKBitmap RenderBitmap(Layout layout, CancellationToken ct)
    {
        var info = new SKImageInfo(layout.Width, layout.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        try
        {
            using var canvas = new SKCanvas(bitmap);
            Draw(canvas, layout, ct);
            canvas.Flush();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal static void Draw(SKCanvas canvas, Layout layout, CancellationToken ct)
    {
        canvas.Clear(SKColors.White);

        var ms = layout.MetricScale;
        var strokeWidth = Math.Max(0.6f, BaseStrokeWidth * ms);
        var hashStrokeWidth = Math.Max(0.5f, BaseHashStrokeWidth * ms);

        using var linePaint = new SKPaint
        {
            Color = SKColors.Black,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidth,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true,
        };

        using var hashPaint = new SKPaint
        {
            Color = SKColors.Black,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = hashStrokeWidth,
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true,
        };

        using var fillPaint = new SKPaint
        {
            Color = SKColors.Black,
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };

        using var dashEffect = SKPathEffect.CreateDash([Math.Max(2f, 5.5f * ms), Math.Max(1.8f, 4.5f * ms)], 0);
        using var dashedPaint = new SKPaint
        {
            Color = SKColors.Black,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(0.5f, strokeWidth * 0.9f),
            StrokeCap = SKStrokeCap.Butt,
            PathEffect = dashEffect,
            IsAntialias = true,
        };

        for (var i = 0; i < layout.Mol.Bonds.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            DrawBond(canvas, layout, i, linePaint, hashPaint, fillPaint, dashedPaint);
        }

        using var textPaint = new SKPaint
        {
            Color = SKColors.Black,
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };
        using var mainFont = CadFonts.CreateFont(layout.Typeface, BaseMainFontSize * ms);
        using var scriptFont = CadFonts.CreateFont(layout.Typeface, BaseScriptFontSize * ms);

        for (var i = 0; i < layout.Labels.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (layout.Labels[i] is not { } label)
                continue;
            DrawLabel(canvas, layout.Positions[i], label, mainFont, scriptFont, textPaint);
        }
    }

    private static void DrawBond(
        SKCanvas canvas,
        Layout layout,
        int bondIndex,
        SKPaint linePaint,
        SKPaint hashPaint,
        SKPaint fillPaint,
        SKPaint dashedPaint)
    {
        var bond = layout.Mol.Bonds[bondIndex];
        var rawP1 = layout.Positions[bond.Atom1];
        var rawP2 = layout.Positions[bond.Atom2];
        var label1 = layout.Labels[bond.Atom1];
        var label2 = layout.Labels[bond.Atom2];

        var (p1, p2, valid) = ClipBond(rawP1, rawP2, label1, label2);
        if (!valid)
            return;

        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        var len = float.Hypot(dx, dy);
        if (len < 0.5f)
            return;

        var ux = dx / len;
        var uy = dy / len;
        var nx = -uy;
        var ny = ux;
        var ms = layout.MetricScale;

        switch (bond.Type)
        {
            case MolBondType.Single:
                DrawSingleBond(canvas, bond.Stereo, p1, p2, ux, uy, nx, ny, len, ms, linePaint, hashPaint, fillPaint);
                break;

            case MolBondType.Double:
                DrawDoubleBond(canvas, p1, p2, ux, uy, nx, ny, len, ms, label1 is null, label2 is null,
                    layout.RingCentroids[bondIndex], linePaint);
                break;

            case MolBondType.Triple:
                var tripleOff = BaseTripleOffset * ms;
                canvas.DrawLine(p1, p2, linePaint);
                DrawOffsetLine(canvas, p1, p2, nx * tripleOff, ny * tripleOff, linePaint);
                DrawOffsetLine(canvas, p1, p2, -nx * tripleOff, -ny * tripleOff, linePaint);
                break;

            case MolBondType.Aromatic:
                DrawAromaticBond(canvas, p1, p2, ux, uy, nx, ny, len, ms, label1 is null, label2 is null,
                    layout.RingCentroids[bondIndex], linePaint, dashedPaint);
                break;
        }
    }

    private static void DrawSingleBond(
        SKCanvas canvas,
        MolBondStereo stereo,
        SKPoint p1,
        SKPoint p2,
        float ux,
        float uy,
        float nx,
        float ny,
        float len,
        float ms,
        SKPaint linePaint,
        SKPaint hashPaint,
        SKPaint fillPaint)
    {
        var wedgeHalf = Math.Min(BaseWedgeHalfWidth * ms, len * 0.25f);
        switch (stereo)
        {
            case MolBondStereo.Up:
                var tipHalf = Math.Max(0.4f, BaseStrokeWidth * ms * 0.25f);
                using (var path = new SKPath())
                {
                    path.MoveTo(p1.X - nx * tipHalf, p1.Y - ny * tipHalf);
                    path.LineTo(p1.X + nx * tipHalf, p1.Y + ny * tipHalf);
                    path.LineTo(p2.X + nx * wedgeHalf, p2.Y + ny * wedgeHalf);
                    path.LineTo(p2.X - nx * wedgeHalf, p2.Y - ny * wedgeHalf);
                    path.Close();
                    canvas.DrawPath(path, fillPaint);
                }
                break;

            case MolBondStereo.Down:
                var step = Math.Max(3f, 7.5f * ms);
                var count = Math.Clamp((int)MathF.Round(len / step), 3, 12);
                var minHalf = Math.Max(0.8f, 1.1f * ms);
                for (var i = 0; i < count; i++)
                {
                    var t = (i + 0.5f) / count;
                    var cx = p1.X + ux * (t * len);
                    var cy = p1.Y + uy * (t * len);
                    var half = minHalf + (wedgeHalf - minHalf) * t;
                    canvas.DrawLine(cx - nx * half, cy - ny * half, cx + nx * half, cy + ny * half, hashPaint);
                }
                break;

            case MolBondStereo.Either:
                var amp = Math.Min(4.2f * ms, len * 0.2f);
                var halfWaves = Math.Clamp((int)MathF.Round(len / Math.Max(3f, 7.5f * ms)), 2, 12);
                using (var wave = new SKPath())
                {
                    wave.MoveTo(p1);
                    var samples = halfWaves * 4;
                    for (var s = 1; s <= samples; s++)
                    {
                        var t = (float)s / samples;
                        var offset = MathF.Sin(t * halfWaves * MathF.PI) * amp;
                        wave.LineTo(p1.X + ux * (t * len) + nx * offset, p1.Y + uy * (t * len) + ny * offset);
                    }
                    canvas.DrawPath(wave, linePaint);
                }
                break;

            default:
                canvas.DrawLine(p1, p2, linePaint);
                break;
        }
    }

    private static void DrawDoubleBond(
        SKCanvas canvas,
        SKPoint p1,
        SKPoint p2,
        float ux,
        float uy,
        float nx,
        float ny,
        float len,
        float ms,
        bool unlabeled1,
        bool unlabeled2,
        SKPoint? ringCentroid,
        SKPaint linePaint)
    {
        if (ringCentroid is { } centroid)
        {
            // Ring double bond: main line on the bond axis + shortened inner line inset toward ring centroid.
            canvas.DrawLine(p1, p2, linePaint);
            var side = (centroid.X - p1.X) * nx + (centroid.Y - p1.Y) * ny >= 0 ? 1f : -1f;
            var offset = BaseRingDoubleOffset * ms * side;
            var trim1 = unlabeled1 ? Math.Min(len * 0.16f, 11f * ms) : Math.Min(len * 0.04f, 3f * ms);
            var trim2 = unlabeled2 ? Math.Min(len * 0.16f, 11f * ms) : Math.Min(len * 0.04f, 3f * ms);
            if (trim1 + trim2 < len - 1f)
            {
                var q1 = new SKPoint(p1.X + ux * trim1 + nx * offset, p1.Y + uy * trim1 + ny * offset);
                var q2 = new SKPoint(p2.X - ux * trim2 + nx * offset, p2.Y - uy * trim2 + ny * offset);
                canvas.DrawLine(q1, q2, linePaint);
            }
        }
        else
        {
            // Acyclic double bond: centred parallel pair.
            var offset = BaseCenteredDoubleOffset * ms;
            DrawOffsetLine(canvas, p1, p2, nx * offset, ny * offset, linePaint);
            DrawOffsetLine(canvas, p1, p2, -nx * offset, -ny * offset, linePaint);
        }
    }

    private static void DrawAromaticBond(
        SKCanvas canvas,
        SKPoint p1,
        SKPoint p2,
        float ux,
        float uy,
        float nx,
        float ny,
        float len,
        float ms,
        bool unlabeled1,
        bool unlabeled2,
        SKPoint? ringCentroid,
        SKPaint linePaint,
        SKPaint dashedPaint)
    {
        if (ringCentroid is { } centroid)
        {
            canvas.DrawLine(p1, p2, linePaint);
            var side = (centroid.X - p1.X) * nx + (centroid.Y - p1.Y) * ny >= 0 ? 1f : -1f;
            var offset = BaseRingDoubleOffset * ms * side;
            var trim1 = unlabeled1 ? Math.Min(len * 0.14f, 9f * ms) : Math.Min(len * 0.04f, 3f * ms);
            var trim2 = unlabeled2 ? Math.Min(len * 0.14f, 9f * ms) : Math.Min(len * 0.04f, 3f * ms);
            if (trim1 + trim2 < len - 1f)
            {
                var q1 = new SKPoint(p1.X + ux * trim1 + nx * offset, p1.Y + uy * trim1 + ny * offset);
                var q2 = new SKPoint(p2.X - ux * trim2 + nx * offset, p2.Y - uy * trim2 + ny * offset);
                canvas.DrawLine(q1, q2, dashedPaint);
            }
        }
        else
        {
            var offset = BaseCenteredDoubleOffset * ms;
            DrawOffsetLine(canvas, p1, p2, -nx * offset, -ny * offset, linePaint);
            DrawOffsetLine(canvas, p1, p2, nx * offset, ny * offset, dashedPaint);
        }
    }

    private static void DrawOffsetLine(SKCanvas canvas, SKPoint p1, SKPoint p2, float ox, float oy, SKPaint paint) =>
        canvas.DrawLine(p1.X + ox, p1.Y + oy, p2.X + ox, p2.Y + oy, paint);

    private static void DrawLabel(
        SKCanvas canvas,
        SKPoint center,
        AtomLabel label,
        SKFont mainFont,
        SKFont scriptFont,
        SKPaint paint)
    {
        foreach (var piece in label.Pieces)
        {
            var font = piece.IsScript ? scriptFont : mainFont;
            canvas.DrawText(piece.Text, center.X + piece.X, center.Y + piece.BaselineY, font, paint);
        }
    }

    /// <summary>Clips bond endpoints against padded label boxes at either end so bonds stop outside atom text.</summary>
    private static (SKPoint P1, SKPoint P2, bool Valid) ClipBond(SKPoint p1, SKPoint p2, AtomLabel? label1, AtomLabel? label2)
    {
        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        var tStart = 0f;
        var tEnd = 1f;

        if (label1 is { } l1)
        {
            var box = Translate(l1.ClipBox, p1);
            tStart = Math.Max(tStart, RayExitFraction(p1, dx, dy, box));
        }
        if (label2 is { } l2)
        {
            var box = Translate(l2.ClipBox, p2);
            var back = RayExitFraction(p2, -dx, -dy, box);
            tEnd = Math.Min(tEnd, 1f - back);
        }

        if (tEnd <= tStart + 1e-3f)
            return (p1, p2, false);

        return (
            new SKPoint(p1.X + dx * tStart, p1.Y + dy * tStart),
            new SKPoint(p1.X + dx * tEnd, p1.Y + dy * tEnd),
            true);
    }

    /// <summary>
    /// Parameter <c>t in [0, 1]</c> where the ray <c>origin + t * (dx, dy)</c> leaves <paramref name="box"/>
    /// (which contains <paramref name="origin"/>).
    /// </summary>
    private static float RayExitFraction(SKPoint origin, float dx, float dy, SKRect box)
    {
        var tMax = float.PositiveInfinity;

        if (MathF.Abs(dx) > 1e-6f)
        {
            var tx = dx > 0 ? (box.Right - origin.X) / dx : (box.Left - origin.X) / dx;
            if (tx >= 0)
                tMax = Math.Min(tMax, tx);
        }
        if (MathF.Abs(dy) > 1e-6f)
        {
            var ty = dy > 0 ? (box.Bottom - origin.Y) / dy : (box.Top - origin.Y) / dy;
            if (ty >= 0)
                tMax = Math.Min(tMax, ty);
        }

        return float.IsFinite(tMax) ? Math.Clamp(tMax, 0f, 1f) : 0f;
    }

    private static SKRect Translate(SKRect rect, SKPoint origin) =>
        new(rect.Left + origin.X, rect.Top + origin.Y, rect.Right + origin.X, rect.Bottom + origin.Y);

    /// <summary>
    /// Finds the centroid of a smallest ring (3..8 atoms) containing <paramref name="bond"/> via bounded BFS
    /// from atom 1 to atom 2 without traversing the bond directly.
    /// </summary>
    private static SKPoint? FindSmallestRingCentroid(
        MolBond bond,
        int bondIndex,
        List<(int Neighbor, int BondIndex)>[] adjacency,
        SKPoint[] positions)
    {
        var start = bond.Atom1;
        var goal = bond.Atom2;
        var visited = new Dictionary<int, (int Parent, int Depth)> { [start] = (-1, 0) };
        var queue = new Queue<int>();
        queue.Enqueue(start);
        var scannedEdges = 0;

        while (queue.Count > 0 && scannedEdges < MaxRingSearchEdges)
        {
            var current = queue.Dequeue();
            var depth = visited[current].Depth;
            if (depth >= MaxRingSize - 1)
                continue;

            foreach (var (next, edgeIndex) in adjacency[current])
            {
                if (++scannedEdges > MaxRingSearchEdges)
                    return null;
                if (edgeIndex == bondIndex)
                    continue;
                if (next == goal && depth >= 1)
                {
                    // Reconstruct ring vertices: goal + path back to start.
                    var sumX = positions[goal].X;
                    var sumY = positions[goal].Y;
                    var count = 1;
                    var node = current;
                    while (node >= 0)
                    {
                        sumX += positions[node].X;
                        sumY += positions[node].Y;
                        count++;
                        node = visited[node].Parent;
                    }
                    return new SKPoint(sumX / count, sumY / count);
                }

                if (!visited.ContainsKey(next))
                {
                    visited[next] = (current, depth + 1);
                    queue.Enqueue(next);
                }
            }
        }

        return null;
    }

    /// <summary>Carbon skeleton atoms stay unlabelled unless charged, isotopically labelled, or isolated.</summary>
    private static bool ShouldLabel(MolAtom atom, int degree) =>
        !atom.Symbol.Equals("C", StringComparison.OrdinalIgnoreCase)
        || atom.Charge != 0
        || atom.Isotope != 0
        || degree == 0;

    /// <summary>Computes implicit hydrogen count from standard organic valences and formal charge.</summary>
    internal static int ImplicitHydrogens(MolAtom atom, double bondOrderSum)
    {
        var used = (int)Math.Ceiling(bondOrderSum);
        // Radical electrons reduce available bonding capacity (code 2 = doublet = 1 electron, 1/3 = singlet/triplet = 2).
        var radicalElectrons = atom.Radical switch
        {
            2 => 1,
            1 or 3 => 2,
            _ => 0,
        };

        if (atom.ExplicitValence == 15)
            return 0;
        if (atom.ExplicitValence is >= 1 and <= 14)
            return Math.Max(0, atom.ExplicitValence - used - radicalElectrons);

        var valences = StandardValences(atom.Symbol, atom.Charge);
        if (valences.Length == 0)
            return 0;

        foreach (var v in valences)
        {
            if (v >= used + radicalElectrons)
                return Math.Max(0, v - used - radicalElectrons);
        }
        return 0;
    }

    private static int[] StandardValences(string symbol, int charge) => symbol switch
    {
        "C" => Math.Abs(charge) <= 4 ? [Math.Max(0, 4 - Math.Abs(charge))] : [],
        "Si" => Math.Abs(charge) <= 4 ? [Math.Max(0, 4 - Math.Abs(charge))] : [],
        "B" => charge switch { 0 => [3], -1 => [4], 1 => [2], _ => [] },
        "N" => charge switch { 0 => [3], 1 => [4], -1 => [2], -2 => [1], _ => [] },
        "P" => charge switch { 0 => [3, 5], 1 => [4], -1 => [2], _ => [] },
        "O" => charge switch { 0 => [2], 1 => [3], -1 => [1], _ => [] },
        "S" => charge switch { 0 => [2, 4, 6], 1 => [3, 5], -1 => [1], _ => [] },
        "Se" => charge switch { 0 => [2, 4, 6], 1 => [3], -1 => [1], _ => [] },
        "F" or "Cl" or "Br" or "I" => charge switch { 0 => [1], -1 => [0], _ => [] },
        _ => [],
    };

    private static AtomLabel BuildAtomLabel(
        MolAtom atom,
        int implicitH,
        SKTypeface typeface,
        float capHeightFraction,
        string minusGlyph,
        float metricScale)
    {
        var mainSize = BaseMainFontSize * metricScale;
        var scriptSize = BaseScriptFontSize * metricScale;
        var capHeight = mainSize * capHeightFraction;
        var scriptCap = scriptSize * capHeightFraction;

        using var mainFont = CadFonts.CreateFont(typeface, mainSize);
        using var scriptFont = CadFonts.CreateFont(typeface, scriptSize);

        var symWidth = MeasureWidth(mainFont, atom.Symbol, mainSize);
        var baseline = capHeight * 0.5f;
        var pieces = new List<LabelPiece>(5);

        // Anchor the primary element symbol right at (0, 0) so incoming bonds point directly at it.
        var symLeft = -symWidth * 0.5f;
        pieces.Add(new LabelPiece(atom.Symbol, symLeft, baseline, IsScript: false));

        var leftEdge = symLeft;
        var rightEdge = symLeft + symWidth;
        var topEdge = -capHeight * 0.5f;
        var bottomEdge = capHeight * 0.5f;

        // Leading superscript isotope (e.g. 13 before C); inserted first so Pieces stays in left-to-right order.
        if (atom.Isotope > 0)
        {
            var isoText = atom.Isotope.ToString(CultureInfo.InvariantCulture);
            var isoWidth = MeasureWidth(scriptFont, isoText, scriptSize);
            var isoX = symLeft - isoWidth - 0.8f * metricScale;
            var isoBase = baseline - capHeight * 0.42f;
            pieces.Insert(0, new LabelPiece(isoText, isoX, isoBase, IsScript: true));
            leftEdge = Math.Min(leftEdge, isoX);
            topEdge = Math.Min(topEdge, isoBase - scriptCap);
        }

        var cursorX = rightEdge;

        // Trailing implicit hydrogens (e.g. "H" or "H2").
        if (implicitH > 0)
        {
            var hWidth = MeasureWidth(mainFont, "H", mainSize);
            pieces.Add(new LabelPiece("H", cursorX, baseline, IsScript: false));
            cursorX += hWidth;
            rightEdge = Math.Max(rightEdge, cursorX);

            if (implicitH > 1)
            {
                var countText = implicitH.ToString(CultureInfo.InvariantCulture);
                var countWidth = MeasureWidth(scriptFont, countText, scriptSize);
                var subBase = baseline + capHeight * 0.30f;
                pieces.Add(new LabelPiece(countText, cursorX, subBase, IsScript: true));
                cursorX += countWidth;
                rightEdge = Math.Max(rightEdge, cursorX);
                bottomEdge = Math.Max(bottomEdge, subBase);
            }
        }

        // Trailing superscript formal charge (e.g. "+", "2−").
        if (atom.Charge != 0)
        {
            var sign = atom.Charge > 0 ? "+" : minusGlyph;
            var mag = Math.Abs(atom.Charge);
            var chargeText = mag == 1 ? sign : $"{mag.ToString(CultureInfo.InvariantCulture)}{sign}";
            var chargeWidth = MeasureWidth(scriptFont, chargeText, scriptSize);
            var supBase = baseline - capHeight * 0.42f;
            var chargeX = cursorX + 0.5f * metricScale;
            pieces.Add(new LabelPiece(chargeText, chargeX, supBase, IsScript: true));
            rightEdge = Math.Max(rightEdge, chargeX + chargeWidth);
            topEdge = Math.Min(topEdge, supBase - scriptCap);
        }

        var localBox = new SKRect(leftEdge, topEdge, rightEdge, bottomEdge);
        var pad = BaseLabelPad * metricScale;
        var clipBox = new SKRect(leftEdge - pad, topEdge - pad, rightEdge + pad, bottomEdge + pad);
        return new AtomLabel(pieces, localBox, clipBox);
    }

    private static float MeasureWidth(SKFont font, string text, float fontSize)
    {
        var width = font.MeasureText(text);
        return width > 0 ? width : 0.6f * fontSize * text.Length;
    }

    /// <summary>Writes to a sibling temp file and moves into place so a failure never overwrites an existing file.</summary>
    internal static void WriteAtomically(string outputPath, Action<Stream> write, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                write(file);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, outputPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    internal readonly record struct LabelPiece(string Text, float X, float BaselineY, bool IsScript);

    internal sealed record AtomLabel(IReadOnlyList<LabelPiece> Pieces, SKRect LocalBox, SKRect ClipBox);

    internal sealed record Layout(
        MolFile Mol,
        int Width,
        int Height,
        float MetricScale,
        SKTypeface Typeface,
        SKPoint[] Positions,
        AtomLabel?[] Labels,
        SKPoint?[] RingCentroids);
}
