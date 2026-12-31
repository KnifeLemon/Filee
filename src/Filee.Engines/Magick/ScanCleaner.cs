// "Clean scan" (#1512): a phone photo of a paper page made to look scanned, with ImageMagick alone (no model, no
// external program). Find the page's corners and take out the perspective (PageCorners, #1603; a photo without a clear
// page skips this), trim the border around the page, straighten it (deskew), then even out the light by dividing
// the page by a heavily blurred copy of itself: shadows and a lamp's falloff go, the paper becomes white. Black and
// white takes one global Otsu threshold of the flattened page: a local threshold eats thin lines and stamps, and the
// flattening already did the local part.

using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Magick;

internal static class ScanCleaner
{
    /// <summary>How far a border pixel may be from the corner's colour and still be trimmed.</summary>
    private static readonly Percentage TrimFuzz = new(12);

    /// <summary>Long edge of the copy the page's tilt is measured on.</summary>
    private const uint MeasureEdge = 800;

    /// <summary>The smallest tilt, in degrees, that is turned straight.</summary>
    private const double MinTilt = 0.2;

    /// <summary>Long edge of the small copy the paper's light is estimated on: fast, and smooth enough.</summary>
    private const uint LightEdge = 200;

    /// <summary>
    /// The colour of the border <see cref="TrimBorder"/> trimmed around the page, kept on the picture until
    /// <see cref="Clean"/> straightens it: the corners the turn uncovers get the border's colour and are trimmed again.
    /// </summary>
    private const string BorderArtifact = "filee:scan-border";

    /// <summary>
    /// Makes a page photographed at an angle a rectangle that fills the picture; nothing without a clear page.
    /// </summary>
    public static void SquareUp(IMagickImage<byte> image, CleanScanMode mode)
    {
        if (mode == CleanScanMode.Off || PageCorners.Find(image) is not { } corners)
            return;
        // Already upright and square: the trim below does it to the pixel, with nothing resampled.
        if (Same(corners[0].X, corners[3].X) && Same(corners[1].X, corners[2].X)
            && Same(corners[0].Y, corners[1].Y) && Same(corners[2].Y, corners[3].Y))
            return;
        PageCorners.Warp(image, corners);
        // Corners found on a small copy are a few pixels off, and paper is never quite flat: a sliver of table along an
        // edge is too thin for the trim, which asks for a border in every corner.
        var sliver = (uint)Math.Max(2, Math.Max(image.Width, image.Height) / 200);
        image.Shave(sliver, sliver);
        image.ResetPage();

        static bool Same(double a, double b) => Math.Abs(a - b) < 0.005;
    }

    /// <summary>Trims the border around the page (a table, the scanner lid), before the picture is resized.</summary>
    public static void TrimBorder(IMagickImage<byte> image, CleanScanMode mode)
    {
        if (mode == CleanScanMode.Off)
            return;
        // Only a border darker than the page on every side (a table, a dark lid): a shadow across paper that fills the
        // photo would otherwise be taken for border and cut off with the paper under it.
        var (width, height) = ((int)image.Width, (int)image.Height);
        var patch = Math.Max(4, Math.Min(width, height) / 50);
        var corners = new[] { (0, 0), (width - patch, 0), (0, height - patch), (width - patch, height - patch) }
            .Select(c => Mean(image, new MagickGeometry(c.Item1, c.Item2, (uint)patch, (uint)patch))).ToList();
        var centre = Mean(image, new MagickGeometry(width / 4, height / 4, (uint)(width / 2), (uint)(height / 2)));
        if (corners.Max(Brightness) > Brightness(centre) * 0.75)
            return;
        WithFuzz(image, () => Trim(image));
        var border = new MagickColor(
            (byte)corners.Average(c => c.R), (byte)corners.Average(c => c.G), (byte)corners.Average(c => c.B));
        image.SetArtifact(BorderArtifact, border.ToHexString());
    }

    private static MagickColor Mean(IMagickImage<byte> image, MagickGeometry area)
    {
        using var part = image.CloneArea(area);
        part.Resize(new MagickGeometry(1, 1) { IgnoreAspectRatio = true });
        using var pixels = part.GetPixels();
        return (MagickColor)pixels.GetPixel(0, 0).ToColor()!;
    }

    private static double Brightness(IMagickColor<byte> colour) => (colour.R + colour.G + colour.B) / 3.0;

    private static void WithFuzz(IMagickImage<byte> image, Action trim)
    {
        var fuzz = image.ColorFuzz;
        image.ColorFuzz = TrimFuzz;
        try
        {
            trim();
        }
        finally
        {
            image.ColorFuzz = fuzz;
        }
    }

    /// <summary>
    /// Straightens the page, evens out the light and makes it colour, grey or black and white, after the picture is
    /// resized: turning a 12 MP photo takes seconds, the page at its final size a fraction of that.
    /// </summary>
    public static void Clean(IMagickImage<byte> image, CleanScanMode mode)
    {
        if (mode == CleanScanMode.Off)
            return;
        if (image.HasAlpha)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }
        // A page on a table: its box still holds wedges of table when it lies crooked. Turned first with the table's
        // colour in the corners, those are trimmed with the rest of the border before the light is evened out.
        var border = image.GetArtifact(BorderArtifact);
        if (border is not null)
        {
            image.RemoveArtifact(BorderArtifact);
            if (Straighten(image, new MagickColor(border)))
            {
                WithFuzz(image, () => Trim(image));
                // The turned page's edge is a blend of paper and table that the fuzz keeps: a dark seam once evened out.
                var seam = (uint)Math.Max(2, Math.Max(image.Width, image.Height) / 500);
                image.Shave(seam, seam);
                image.ResetPage();
            }
        }
        using (var light = image.Clone())
        {
            // The paper's light: the ink closed away on a small copy, blurred. The disk is wider than a solid seal
            // (about 2.5 cm across on A4), else the seal would be taken for shadow and washed out.
            light.VirtualPixelMethod = VirtualPixelMethod.Edge; // the page's edge is not darkened by what lies beyond it
            light.Resize(new MagickGeometry(LightEdge, LightEdge));
            light.Morphology(new MorphologySettings { Method = MorphologyMethod.Close, Kernel = Kernel.Disk, KernelArguments = "12" });
            light.Blur(0, 2);
            light.Resize(new MagickGeometry(image.Width, image.Height) { IgnoreAspectRatio = true });
            image.Composite(light, CompositeOperator.DivideSrc);
        }
        // Paper filling the photo: turned on the flattened page, within its own size, so the white corners the turn
        // uncovers match the paper and the page stays within the preset's size. (Already straight after a border.)
        if (border is null)
        {
            var (width, height) = (image.Width, image.Height);
            if (Straighten(image, MagickColors.White))
            {
                image.Crop(new MagickGeometry(width, height), Gravity.Center);
                image.ResetPage();
            }
        }
        image.Level(new Percentage(8), new Percentage(92));
        if (mode == CleanScanMode.Colour)
            return;
        image.Grayscale();
        if (mode == CleanScanMode.BlackAndWhite)
        {
            image.AutoThreshold(AutoThresholdMethod.OTSU);
            image.ColorType = ColorType.Bilevel;
        }
    }

    /// <summary>Turns the page straight on <paramref name="corners"/>; false when it already is.</summary>
    private static bool Straighten(IMagickImage<byte> image, IMagickColor<byte> corners)
    {
        double angle;
        using (var copy = image.Clone())
        {
            copy.Resize(new MagickGeometry(MeasureEdge, MeasureEdge) { Greater = true });
            angle = copy.Deskew(new Percentage(40));
        }
        // A tilt this small can't be seen, and turning would only soften 1 px lines.
        if (Math.Abs(angle) < MinTilt)
            return false;
        image.BackgroundColor = corners;
        image.Rotate(angle);
        image.ResetPage();
        return true;
    }

    private static void Trim(IMagickImage<byte> image)
    {
        // A blank page, or one whose corner colour runs through it, would be trimmed to a sliver: it is kept whole.
        if (image.BoundingBox is not { } box || box.Width < image.Width / 4 || box.Height < image.Height / 4)
            return;
        image.Crop(box);
        image.ResetPage();
    }
}
