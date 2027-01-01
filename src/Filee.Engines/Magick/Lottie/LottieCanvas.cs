// Software rasterizer for .tgs frames: premultiplied RGBA canvas with coverage-antialiased polygon fills,
// gradient shading, strokes, clipping masks and Lottie blend modes.

namespace Filee.Engines.Magick.Lottie;

internal sealed class LottieCanvas
{
    private readonly byte[] _pixels;

    public int Width { get; }
    public int Height { get; }

    public LottieCanvas(int width, int height)
    {
        Width = width;
        Height = height;
        _pixels = new byte[width * height * 4];
    }

    public void Clear() => Array.Clear(_pixels);

    public int RawLength => _pixels.Length;

    public byte GetAlpha(int index) => _pixels[index];

    public void SetAlpha(int index, byte value) => _pixels[index] = value;

    /// <summary>Fills contours with <paramref name="paint"/>, using the even-odd or non-zero fill rule.</summary>
    public void Fill(List<LottieContour> contours, LottiePaint paint, int fillRule, double opacity, int blendMode,
        LottieCanvas? clip = null)
    {
        if (contours.Count == 0 || paint.Alpha == 0 || opacity <= 0)
            return;
        var (x0, y0, x1, y1) = Bounds(contours);
        if (x1 < x0 || y1 < y0)
            return;
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
        var coverage = new byte[bw * bh];
        const int subrows = 4;
        var intersections = new List<(double X, int Winding)>();
        for (int row = 0; row < bh; row++)
        {
            for (int s = 0; s < subrows; s++)
            {
                double sy = y0 + row + (s + 0.5) / subrows;
                intersections.Clear();
                CollectIntersections(contours, sy, intersections);
                intersections.Sort((a, b) => a.X.CompareTo(b.X));
                if (fillRule == 2)
                    AddEvenOdd(intersections, x0, x1, coverage, row * bw, subrows);
                else
                    AddNonZero(intersections, x0, x1, coverage, row * bw, subrows);
            }
        }
        ApplyCoverage(coverage, x0, y0, bw, bh, paint, opacity, blendMode, clip);
    }

    /// <summary>Strokes contours with round/square caps and round joins, honouring dash patterns.</summary>
    public void Stroke(List<LottieContour> contours, LottiePaint paint, double width, double opacity, int blendMode,
        int lineCap, double[]? dashes, LottieCanvas? clip = null)
    {
        if (contours.Count == 0 || paint.Alpha == 0 || opacity <= 0 || width <= 0)
            return;
        double half = Math.Max(0.15, width * 0.5);
        var segments = new List<(LottiePoint A, LottiePoint B)>();
        foreach (var contour in contours)
        {
            var points = contour.Points;
            if (dashes is { Length: >= 2 })
                AddDashedSegments(segments, points, contour.Closed, dashes);
            else
            {
                for (int i = 0; i + 1 < points.Count; i++)
                    segments.Add((points[i], points[i + 1]));
                if (contour.Closed && points.Count > 2)
                    segments.Add((points[^1], points[0]));
            }
        }
        if (segments.Count == 0)
            return;
        double pad = half + 1.5;
        double minX = segments.Min(s => Math.Min(s.A.X, s.B.X)) - pad;
        double minY = segments.Min(s => Math.Min(s.A.Y, s.B.Y)) - pad;
        double maxX = segments.Max(s => Math.Max(s.A.X, s.B.X)) + pad;
        double maxY = segments.Max(s => Math.Max(s.A.Y, s.B.Y)) + pad;
        int x0 = Math.Max(0, (int)Math.Floor(minX));
        int y0 = Math.Max(0, (int)Math.Floor(minY));
        int x1 = Math.Min(Width - 1, (int)Math.Ceiling(maxX));
        int y1 = Math.Min(Height - 1, (int)Math.Ceiling(maxY));
        if (x1 < x0 || y1 < y0)
            return;
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
        var coverage = new float[bw * bh];
        foreach (var (a, b) in segments)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len2 = dx * dx + dy * dy;
            var start = a;
            var end = b;
            if (lineCap == 3 && len2 > 1e-9)
            {
                double len = Math.Sqrt(len2), ext = half / len;
                start = new LottiePoint(a.X - dx * ext, a.Y - dy * ext);
                end = new LottiePoint(b.X + dx * ext, b.Y + dy * ext);
                dx = end.X - start.X;
                dy = end.Y - start.Y;
                len2 = dx * dx + dy * dy;
            }
            int sx0 = Math.Max(0, (int)Math.Floor(Math.Min(start.X, end.X) - half - 1));
            int sy0 = Math.Max(0, (int)Math.Floor(Math.Min(start.Y, end.Y) - half - 1));
            int sx1 = Math.Min(Width - 1, (int)Math.Ceiling(Math.Max(start.X, end.X) + half + 1));
            int sy1 = Math.Min(Height - 1, (int)Math.Ceiling(Math.Max(start.Y, end.Y) + half + 1));
            for (int y = sy0; y <= sy1; y++)
            {
                double py = y + 0.5;
                int row = (y - y0) * bw;
                for (int x = sx0; x <= sx1; x++)
                {
                    double px = x + 0.5;
                    double t = len2 < 1e-9 ? 0 : Math.Clamp(((px - start.X) * dx + (py - start.Y) * dy) / len2, 0, 1);
                    double ex = px - (start.X + dx * t), ey = py - (start.Y + dy * t);
                    double dist = Math.Sqrt(ex * ex + ey * ey);
                    float cov = (float)Math.Clamp(half + 0.5 - dist, 0, 1);
                    int index = row + (x - x0);
                    if (cov > coverage[index])
                        coverage[index] = cov;
                }
            }
        }
        var bytes = new byte[bw * bh];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)Math.Round(coverage[i] * 255);
        ApplyCoverage(bytes, x0, y0, bw, bh, paint, opacity, blendMode, clip);
    }

    /// <summary>Blends another canvas on top, multiplied by <paramref name="opacity"/> and an optional clip mask.</summary>
    public void Composite(LottieCanvas source, double opacity, int blendMode, LottieCanvas? clip = null)
    {
        double alphaScale = Math.Clamp(opacity, 0, 1);
        if (alphaScale <= 0)
            return;
        for (int y = 0; y < Height; y++)
        {
            int row = y * Width * 4;
            for (int x = 0; x < Width; x++)
            {
                int index = row + x * 4;
                byte sa = source._pixels[index + 3];
                if (sa == 0)
                    continue;
                double clipA = clip is null ? 1 : clip._pixels[index + 3] / 255.0;
                if (clipA <= 0)
                    continue;
                double srcA = sa / 255.0 * alphaScale * clipA;
                BlendAt(index,
                    source._pixels[index] / 255.0, source._pixels[index + 1] / 255.0, source._pixels[index + 2] / 255.0,
                    srcA, blendMode);
            }
        }
    }

    /// <summary>Multiplies this canvas's alpha by a mask canvas (used for layer masks and track mattes).</summary>
    public void ApplyAlpha(LottieCanvas mask, bool inverted = false)
    {
        for (int i = 3; i < _pixels.Length; i += 4)
        {
            double m = mask._pixels[i] / 255.0;
            if (inverted)
                m = 1 - m;
            _pixels[i] = (byte)Math.Round(_pixels[i] * m);
            int r = i - 3;
            _pixels[r] = (byte)Math.Round(_pixels[r] * m);
            _pixels[r + 1] = (byte)Math.Round(_pixels[r + 1] * m);
            _pixels[r + 2] = (byte)Math.Round(_pixels[r + 2] * m);
        }
    }

    /// <summary>Turns luma (Rec. 709) into an alpha mask canvas for luma track mattes.</summary>
    public LottieCanvas ToLumaMask()
    {
        var mask = new LottieCanvas(Width, Height);
        for (int i = 0; i < _pixels.Length; i += 4)
        {
            byte a = _pixels[i + 3];
            if (a == 0)
                continue;
            double lum = (0.2126 * _pixels[i] + 0.7152 * _pixels[i + 1] + 0.0722 * _pixels[i + 2]) / a;
            mask._pixels[i + 3] = (byte)Math.Round(Math.Clamp(lum, 0, 255));
        }
        return mask;
    }

    /// <summary>Copies a decoded RGBA image into a rectangle on this canvas (for image layers/assets).</summary>
    public void DrawImage(byte[] rgba, int imageWidth, int imageHeight, LottieMatrix matrix, double opacity, int blendMode,
        LottieCanvas? clip = null)
    {
        double[] xs = [0, imageWidth, imageWidth, 0];
        double[] ys = [0, 0, imageHeight, imageHeight];
        var corners = new LottiePoint[4];
        for (int i = 0; i < 4; i++)
            corners[i] = matrix.Apply(new LottiePoint(xs[i], ys[i]));
        // Only affine transforms are supported by Lottie layers; invert to map canvas pixels into image space.
        double det = matrix.M00 * matrix.M11 - matrix.M01 * matrix.M10;
        if (Math.Abs(det) < 1e-9)
            return;
        double i00 = matrix.M11 / det, i01 = -matrix.M01 / det, i10 = -matrix.M10 / det, i11 = matrix.M00 / det;
        double minX = corners.Min(p => p.X), maxX = corners.Max(p => p.X);
        double minY = corners.Min(p => p.Y), maxY = corners.Max(p => p.Y);
        int x0 = Math.Max(0, (int)Math.Floor(minX)), x1 = Math.Min(Width - 1, (int)Math.Ceiling(maxX));
        int y0 = Math.Max(0, (int)Math.Floor(minY)), y1 = Math.Min(Height - 1, (int)Math.Ceiling(maxY));
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double px = x + 0.5 - matrix.Tx, py = y + 0.5 - matrix.Ty;
                double u = i00 * px + i10 * py;
                double v = i01 * px + i11 * py;
                int ix = (int)Math.Floor(u), iy = (int)Math.Floor(v);
                if (ix < 0 || iy < 0 || ix >= imageWidth || iy >= imageHeight)
                    continue;
                int src = (iy * imageWidth + ix) * 4;
                double a = rgba[src + 3] / 255.0 * Math.Clamp(opacity, 0, 1);
                if (a <= 0)
                    continue;
                double clipA = clip is null ? 1 : clip._pixels[(y * Width + x) * 4 + 3] / 255.0;
                BlendAt((y * Width + x) * 4, rgba[src] / 255.0, rgba[src + 1] / 255.0, rgba[src + 2] / 255.0,
                    a * clipA, blendMode);
            }
        }
    }

    /// <summary>Unpremultiplies the canvas into straight RGBA bytes, as Magick.NET's ReadPixels expects.</summary>
    public byte[] ToStraightRgba()
    {
        var result = new byte[_pixels.Length];
        for (int i = 0; i < _pixels.Length; i += 4)
        {
            byte a = _pixels[i + 3];
            if (a == 0)
                continue;
            double inv = 255.0 / a;
            result[i] = (byte)Math.Clamp(Math.Round(_pixels[i] * inv), 0, 255);
            result[i + 1] = (byte)Math.Clamp(Math.Round(_pixels[i + 1] * inv), 0, 255);
            result[i + 2] = (byte)Math.Clamp(Math.Round(_pixels[i + 2] * inv), 0, 255);
            result[i + 3] = a;
        }
        return result;
    }

    private void ApplyCoverage(byte[] coverage, int x0, int y0, int bw, int bh, LottiePaint paint, double opacity,
        int blendMode, LottieCanvas? clip)
    {
        for (int row = 0; row < bh; row++)
        {
            int y = y0 + row;
            int dstRow = y * Width * 4;
            int covRow = row * bw;
            for (int col = 0; col < bw; col++)
            {
                byte cov = coverage[covRow + col];
                if (cov == 0)
                    continue;
                int x = x0 + col;
                double clipA = clip is null ? 1 : clip._pixels[dstRow + x * 4 + 3] / 255.0;
                if (clipA <= 0)
                    continue;
                var (r, g, b, a) = paint.Sample(x + 0.5, y + 0.5, cov / 255.0 * Math.Clamp(opacity, 0, 1) * clipA);
                BlendAt(dstRow + x * 4, r / 255.0, g / 255.0, b / 255.0, a / 255.0, blendMode);
            }
        }
    }

    private void BlendAt(int index, double sr, double sg, double sb, double sa, int blendMode)
    {
        if (sa <= 0)
            return;
        byte dstA = _pixels[index + 3];
        double da = dstA / 255.0;
        double outA = sa + da * (1 - sa);
        if (outA <= 0)
            return;
        double br = _pixels[index] / 255.0, bg = _pixels[index + 1] / 255.0, bb = _pixels[index + 2] / 255.0;
        if (da > 0)
        {
            br /= da;
            bg /= da;
            bb /= da;
        }
        double cr, cg, cb;
        if (blendMode == 0)
        {
            cr = sr;
            cg = sg;
            cb = sb;
        }
        else
        {
            cr = Blend(blendMode, br, sr);
            cg = Blend(blendMode, bg, sg);
            cb = Blend(blendMode, bb, sb);
            cr = (1 - sa) * br + sa * ((1 - da) * sr + da * cr);
            cg = (1 - sa) * bg + sa * ((1 - da) * sg + da * cg);
            cb = (1 - sa) * bb + sa * ((1 - da) * sb + da * cb);
        }
        _pixels[index] = (byte)Math.Clamp(Math.Round(cr * outA * 255), 0, 255);
        _pixels[index + 1] = (byte)Math.Clamp(Math.Round(cg * outA * 255), 0, 255);
        _pixels[index + 2] = (byte)Math.Clamp(Math.Round(cb * outA * 255), 0, 255);
        _pixels[index + 3] = (byte)Math.Clamp(Math.Round(outA * 255), 0, 255);
    }

    private static double Blend(int mode, double b, double s) => mode switch
    {
        1 => b * s, // multiply
        2 => b + s - b * s, // screen
        3 => b < 0.5 ? 2 * b * s : 1 - 2 * (1 - b) * (1 - s), // overlay
        4 => Math.Min(b, s), // darken
        5 => Math.Max(b, s), // lighten
        6 => s >= 1 ? 1 : Math.Min(1, b / (1 - s)), // color dodge
        7 => s <= 0 ? 0 : 1 - Math.Min(1, (1 - b) / s), // color burn
        8 => s < 0.5 ? 2 * b * s : 1 - 2 * (1 - b) * (1 - s), // hard light
        9 => SoftLight(b, s),
        10 => Math.Abs(b - s), // difference
        11 => b + s - 2 * b * s, // exclusion
        _ => s,
    };

    private static double SoftLight(double b, double s) =>
        s <= 0.5 ? b - (1 - 2 * s) * b * (1 - b)
            : b + (2 * s - 1) * (Math.Sqrt(b) - b);

    private static void CollectIntersections(List<LottieContour> contours, double y,
        List<(double X, int Winding)> intersections)
    {
        foreach (var contour in contours)
        {
            var points = contour.Points;
            int count = points.Count;
            int segments = count - 1 + (contour.Closed ? 1 : 0);
            for (int i = 0; i < segments; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % count];
                if ((a.Y <= y && b.Y > y) || (b.Y <= y && a.Y > y))
                {
                    double x = a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                    intersections.Add((x, b.Y > a.Y ? 1 : -1));
                }
            }
        }
    }

    private static void AddEvenOdd(List<(double X, int Winding)> intersections, int x0, int x1, byte[] coverage,
        int rowOffset, int subrows)
    {
        for (int i = 0; i + 1 < intersections.Count; i += 2)
            AddSpan(intersections[i].X, intersections[i + 1].X, x0, x1, coverage, rowOffset, subrows);
    }

    private static void AddNonZero(List<(double X, int Winding)> intersections, int x0, int x1, byte[] coverage,
        int rowOffset, int subrows)
    {
        int winding = 0;
        double start = 0;
        for (int i = 0; i < intersections.Count; i++)
        {
            int prev = winding;
            winding += intersections[i].Winding;
            if (prev == 0 && winding != 0)
                start = intersections[i].X;
            else if (prev != 0 && winding == 0)
                AddSpan(start, intersections[i].X, x0, x1, coverage, rowOffset, subrows);
        }
    }

    private static void AddSpan(double from, double to, int x0, int x1, byte[] coverage, int rowOffset, int subrows)
    {
        if (to <= from)
            return;
        int first = Math.Max(x0, (int)Math.Floor(from));
        int last = Math.Min(x1, (int)Math.Ceiling(to) - 1);
        for (int x = first; x <= last; x++)
        {
            double overlap = Math.Min(to, x + 1) - Math.Max(from, x);
            if (overlap > 0)
                coverage[rowOffset + (x - x0)] = (byte)Math.Min(255,
                    coverage[rowOffset + (x - x0)] + (byte)Math.Round(overlap * 255 / subrows));
        }
    }

    private static void AddDashedSegments(List<(LottiePoint A, LottiePoint B)> segments, List<LottiePoint> points,
        bool closed, double[] dashes)
    {
        double dash = Math.Max(0.1, dashes[0]);
        double gap = Math.Max(0.1, dashes.Length > 1 ? dashes[1] : dash);
        double offset = dashes.Length > 2 ? dashes[2] : 0;
        double cycle = dash + gap;
        double at = -((offset % cycle + cycle) % cycle);
        int count = points.Count - 1 + (closed ? 1 : 0);
        for (int i = 0; i < count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9)
                continue;
            double pos = 0;
            while (pos < len)
            {
                double phase = ((at + pos) % cycle + cycle) % cycle;
                double step = phase < dash ? Math.Min(dash - phase, len - pos) : Math.Min(cycle - phase, len - pos);
                if (phase < dash)
                {
                    double u0 = pos / len, u1 = (pos + step) / len;
                    segments.Add((new LottiePoint(a.X + dx * u0, a.Y + dy * u0),
                        new LottiePoint(a.X + dx * u1, a.Y + dy * u1)));
                }
                pos += Math.Max(step, 1e-6);
            }
            at += len;
        }
    }

    private (int X0, int Y0, int X1, int Y1) Bounds(List<LottieContour> contours)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var contour in contours)
        {
            foreach (var p in contour.Points)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
        }
        return (Math.Max(0, (int)Math.Floor(minX - 1)), Math.Max(0, (int)Math.Floor(minY - 1)),
            Math.Min(Width - 1, (int)Math.Ceiling(maxX + 1)), Math.Min(Height - 1, (int)Math.Ceiling(maxY + 1)));
    }
}
