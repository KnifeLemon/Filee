// The four corners of a paper page in a photo (#1603), and the perspective warp that makes them a rectangle: shared by
// "Clean scan" and by Crop's Perspective. ImageMagick alone, no model. On a small copy the paper is the bright part
// (Otsu); its largest region gives the corners. A photo where the page isn't clear gives none and is left as it is:
// a wrong page would cut content off, a missed one only leaves the corners to the user.

using ImageMagick;

namespace Filee.Engines.Magick;

internal static class PageCorners
{
    /// <summary>Long edge of the copy the page is looked for on.</summary>
    private const uint SearchEdge = 800;

    /// <summary>The smallest part of the photo a page covers.</summary>
    private const double MinCover = 0.2;

    /// <summary>A second bright area this large beside the largest: which of the two is the page isn't known.</summary>
    private const double MaxSecond = 0.2;

    /// <summary>How far, in pixels of the small copy, from an edge the paper and what surrounds it are compared.</summary>
    private const int EdgeStep = 8;

    /// <summary>
    /// The part of what lies around the page that may be fine detail. A table has little; print there means the photo is
    /// all paper, and the bright area only a white panel on it.
    /// </summary>
    private const double MaxDetailAround = 0.02;

    /// <summary>
    /// The page's corners as fractions of the picture (0 to 1), clockwise from the top left; null when no clear page
    /// lies whole inside the photo.
    /// </summary>
    public static (double X, double Y)[]? Find(IMagickImage<byte> image)
    {
        using var small = image.Clone();
        small.Resize(new MagickGeometry(SearchEdge, SearchEdge) { Greater = true });
        if (small.ColorSpace == ColorSpace.CMYK)
            small.ColorSpace = ColorSpace.sRGB;
        if (small.HasAlpha)
        {
            small.BackgroundColor = MagickColors.White;
            small.Alpha(AlphaAction.Remove);
        }
        var printed = Bytes(small);
        // The ink closed away, else a frame printed around the text would split the page into two areas.
        small.Morphology(new MorphologySettings { Method = MorphologyMethod.Close, Kernel = Kernel.Disk, KernelArguments = "4" });
        small.Blur(0, 1.5);
        var (width, height) = ((int)small.Width, (int)small.Height);
        var colours = Bytes(small);
        using var paper = small.Clone();
        paper.Grayscale();
        paper.AutoThreshold(AutoThresholdMethod.OTSU);
        var bright = Bytes(paper);

        if (LargestArea(bright, width, height) is not { } area || area.Pixels.Count < MinCover * width * height)
            return null;
        var corners = area.Corners;
        if (!LooksLikeAPage(corners, area.Pixels, width) || !StandsOut(corners, colours, width, height)
            || HasPrintAround(corners, printed, width, height))
            return null;
        return [.. corners.Select(c => (c.X / width, c.Y / height))];
    }

    /// <summary>The size of the straightened page: the longer of each pair of opposite sides, at least 1 by 1.</summary>
    public static (int Width, int Height) Size((double X, double Y)[] corners, int width, int height)
    {
        double Side(int a, int b) =>
            Math.Sqrt(Math.Pow((corners[a].X - corners[b].X) * width, 2) + Math.Pow((corners[a].Y - corners[b].Y) * height, 2));

        return (Math.Max(1, (int)Math.Round(Math.Max(Side(0, 1), Side(3, 2)))),
            Math.Max(1, (int)Math.Round(Math.Max(Side(0, 3), Side(1, 2)))));
    }

    /// <summary>Makes the four corners (see <see cref="Find"/>) the whole picture.</summary>
    public static void Warp(IMagickImage<byte> image, (double X, double Y)[] corners)
    {
        var (width, height) = (image.Width, image.Height);
        var (w, h) = Size(corners, (int)width, (int)height);
        image.VirtualPixelMethod = VirtualPixelMethod.Edge;
        var settings = new DistortSettings(DistortMethod.Perspective) { Viewport = new MagickGeometry(0, 0, (uint)w, (uint)h) };
        image.Distort(settings,
        [
            corners[0].X * width, corners[0].Y * height, 0, 0,
            corners[1].X * width, corners[1].Y * height, w, 0,
            corners[2].X * width, corners[2].Y * height, w, h,
            corners[3].X * width, corners[3].Y * height, 0, h,
        ]);
        image.ResetPage();
    }

    private static byte[] Bytes(IMagickImage<byte> image)
    {
        using var pixels = image.GetPixels();
        return pixels.ToByteArray(PixelMapping.RGB)!;
    }

    /// <summary>
    /// The largest connected bright area and its outermost points along both diagonals: the corners of a page turned
    /// less than 45°. Null when there is none, or a second one is large too (a window, another sheet).
    /// </summary>
    private static (List<int> Pixels, (double X, double Y)[] Corners)? LargestArea(byte[] bright, int width, int height)
    {
        var seen = new bool[width * height];
        List<int> largest = [];
        var second = 0;
        for (var start = 0; start < seen.Length; start++)
        {
            if (seen[start] || bright[start * 3] == 0)
                continue;
            List<int> area = [start]; // grows while it is walked
            seen[start] = true;
            for (var i = 0; i < area.Count; i++)
            {
                var (x, y) = (area[i] % width, area[i] / width);
                if (x > 0) Visit(area[i] - 1);
                if (x < width - 1) Visit(area[i] + 1);
                if (y > 0) Visit(area[i] - width);
                if (y < height - 1) Visit(area[i] + width);
            }
            second = Math.Max(second, Math.Min(area.Count, largest.Count));
            if (area.Count > largest.Count)
                largest = area;

            void Visit(int pixel)
            {
                if (seen[pixel] || bright[pixel * 3] == 0)
                    return;
                seen[pixel] = true;
                area.Add(pixel);
            }
        }
        if (largest.Count == 0 || second > largest.Count * MaxSecond)
            return null;

        (double X, double Y) At(int pixel, int right, int down) => (pixel % width + right, pixel / width + down);
        return (largest,
        [
            At(largest.MinBy(p => p % width + p / width), 0, 0),
            At(largest.MaxBy(p => p % width - p / width), 1, 0),
            At(largest.MaxBy(p => p % width + p / width), 1, 1),
            At(largest.MinBy(p => p % width - p / width), 0, 1),
        ]);
    }

    /// <summary>Four corners of 45° to 135°, with the bright area filling the shape between them and hardly going past it.</summary>
    private static bool LooksLikeAPage((double X, double Y)[] corners, List<int> pixels, int width)
    {
        var size = 0.0;
        for (var i = 0; i < 4; i++)
        {
            var (last, here, next) = (corners[(i + 3) % 4], corners[i], corners[(i + 1) % 4]);
            var turn = Cross(last, here, next);
            var along = (here.X - last.X) * (next.X - here.X) + (here.Y - last.Y) * (next.Y - here.Y);
            // atan2 of the turn at the corner: 90° for a rectangle, the inner angle being 180° minus it.
            if (Math.Atan2(turn, along) * 180 / Math.PI is < 45 or > 135)
                return false;
            size += (here.X * next.Y - next.X * here.Y) / 2;
        }
        var outside = pixels.Count(p =>
        {
            var point = (p % width + 0.5, p / width + 0.5);
            return Enumerable.Range(0, 4).Any(i => FromEdge(corners[i], corners[(i + 1) % 4], point) < -2);
        });
        return outside <= pixels.Count * 0.02 && pixels.Count - outside >= size * 0.7;
    }

    /// <summary>
    /// Whether the paper is clearly brighter than what lies beyond each of its edges, and that is one table: the same on
    /// every side and past the corners. Beyond a shadow's edge, or a dark picture's, the page goes on and ends in line
    /// with its sides, so there the brightness past the corner differs.
    /// </summary>
    private static bool StandsOut((double X, double Y)[] corners, byte[] colours, int width, int height)
    {
        var beyond = new List<double[]>();
        for (var i = 0; i < 4; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % 4]);
            var length = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));
            var (inX, inY) = (-(b.Y - a.Y) / length * EdgeStep, (b.X - a.X) / length * EdgeStep);
            double[] inside = [0, 0, 0], outside = [0, 0, 0];
            const int steps = 40;
            for (var s = 1; s < steps; s++)
            {
                var (x, y) = (a.X + (b.X - a.X) * s / steps, a.Y + (b.Y - a.Y) * s / steps);
                if (!Add(inside, x + inX, y + inY) || !Add(outside, x - inX, y - inY))
                    return false; // the page goes past the photo's edge
            }
            if (outside.Sum() > inside.Sum() * 0.75)
                return false;
            for (var c = 0; c < 3; c++)
                outside[c] /= steps - 1;
            beyond.Add(outside);

            var (alongX, alongY) = ((b.X - a.X) / length, (b.Y - a.Y) / length);
            foreach (var (corner, way) in new[] { (a, -1), (b, 1) })
            {
                double[] past = [0, 0, 0];
                var count = 0;
                for (var d = 12; d <= 28; d += 2)
                {
                    if (Add(past, corner.X + alongX * d * way - inX, corner.Y + alongY * d * way - inY))
                        count++;
                }
                if (count > 0 && Enumerable.Range(0, 3).Any(c => Math.Abs(past[c] / count - outside[c]) > 30))
                    return false;
            }
        }
        return Enumerable.Range(0, 3).All(c => beyond.Max(side => side[c]) - beyond.Min(side => side[c]) <= 40);

        bool Add(double[] sum, double x, double y)
        {
            var (column, row) = ((int)Math.Floor(x), (int)Math.Floor(y));
            if (column < 0 || row < 0 || column >= width || row >= height)
                return false;
            for (var c = 0; c < 3; c++)
                sum[c] += colours[(row * width + column) * 3 + c];
            return true;
        }
    }

    /// <summary>
    /// Whether there is print around the area found: a flyer or a form with a coloured edge that fills the photo, whose
    /// header and footer would be cut off with it.
    /// </summary>
    private static bool HasPrintAround((double X, double Y)[] corners, byte[] printed, int width, int height)
    {
        int around = 0, detail = 0;
        for (var y = 2; y < height - 2; y++)
        {
            for (var x = 2; x < width - 2; x++)
            {
                var nearest = double.MaxValue;
                for (var i = 0; i < 4; i++)
                    nearest = Math.Min(nearest, FromEdge(corners[i], corners[(i + 1) % 4], (x, y)));
                if (nearest > -EdgeStep)
                    continue;
                around++;
                if (Math.Abs(Light(x + 2, y) - Light(x - 2, y)) > 60 || Math.Abs(Light(x, y + 2) - Light(x, y - 2)) > 60)
                    detail++;
            }
        }
        return detail > around * MaxDetailAround;

        int Light(int x, int y)
        {
            var at = (y * width + x) * 3;
            return (printed[at] + printed[at + 1] + printed[at + 2]) / 3;
        }
    }

    private static double Cross((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
        (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);

    /// <summary>How far a point lies inside (above 0) or outside (below 0) the edge from a to b, in pixels.</summary>
    private static double FromEdge((double X, double Y) a, (double X, double Y) b, (double X, double Y) point) =>
        Cross(a, b, point) / Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));
}
