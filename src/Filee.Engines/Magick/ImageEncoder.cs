// Shared ImageMagick logic: applies preset ImageOptions and writes frames in the requested format.
// Used by MagickImageConverter and by PdfiumConverter (PDF pages → images).

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Magick;

internal static class ImageEncoder
{
    /// <summary>
    /// Image formats ImageMagick can read (see <see cref="ImageReader"/> for RAW, layered and metafile sources).
    /// Camera RAW is decoded by LibRaw; HEIC, DICOM, Photo CD, OpenEXR, Radiance HDR, FITS and SRTM HGT are read only.
    /// EMF/WMF are Windows metafiles, which ImageMagick renders through GDI+ on Windows only
    /// (<see cref="Metafiles"/>). APNG is read and written by Filee's own <see cref="Apng"/> (its frames decoded and
    /// encoded by ImageMagick); FITS is read by Filee's own <see cref="Fits"/> and written to TIFF by
    /// <see cref="FitsRendering"/>; SRTM HGT is read by Filee's own <see cref="Hgt"/> (signed 16-bit GeoTIFF via
    /// <see cref="TiffWriter"/>, stretched grayscale for other targets).
    /// ANI (an animated cursor) is read by Filee's own <see cref="Ani"/>, its frames decoded by ImageMagick. CALS
    /// raster (<c>.cal</c>, <c>.cals</c>) is read by Filee's own <see cref="Cals"/> (CCITT Group 4 wrapped in a
    /// one-strip TIFF for ImageMagick, or embedded directly into PDF). Deluxe Paint IFF ILBM / PBM (<c>.lbm</c>,
    /// <c>.ilbm</c>, <c>.iff</c>) is read by Filee's own <see cref="Ilbm"/>, Aseprite sprites (<c>.aseprite</c>) by
    /// <see cref="Aseprite"/>. GIMP's XCF is read and written by Filee's own
    /// <see cref="Xcf"/> and <see cref="XcfWriter"/>.
    /// </summary>
    public static readonly string[] Readable =
    [
        "png", "jpg", "webp", "tiff", "bmp", "gif", "ico", "avif", "heic",
        "jxl", "jp2", "psd", "psb", "tga", "ppm", "xcf", "raw",
        "apng", "mng", "qoi", "dds", "pcx", "cur", "xpm", "xbm", "wbmp", "pam", "pfm", "sgi", "ras", "miff",
        "dcm", "pcd", "exr", "hdr", "dpx", "fits", "hgt", "cal", "ani", "ilbm", "aseprite",
    ];

    /// <summary>Vector metafiles ImageMagick rasterizes (Windows only: it uses GDI+).</summary>
    public static readonly string[] Metafiles = ["emf", "wmf"];

    /// <summary>
    /// Image formats ImageMagick can write. HEIC is missing: the bundled build has no HEVC encoder (patent
    /// licensing), so HEIC is written with the optional FFmpeg download instead (Heic/HeicWriter).
    /// </summary>
    public static readonly string[] Writable =
    [
        "png", "jpg", "webp", "tiff", "bmp", "gif", "ico", "avif",
        "jxl", "jp2", "psd", "psb", "tga", "ppm",
        "apng", "mng", "qoi", "dds", "pcx", "cur", "xpm", "xbm", "wbmp", "pam", "pfm", "sgi", "ras", "miff", "dpx",
    ];

    /// <summary>
    /// Formats that store several frames/pages in one file. A Valve texture (VTF) is an animated texture with them
    /// (<see cref="VtfWriter"/>).
    /// </summary>
    private static readonly HashSet<string> MultiFrame = ["tiff", "gif", "apng", "mng", "vtf"];

    /// <summary>
    /// Formats whose frames are an animation; an AVIF only when it is an image sequence (<see cref="AvifSequence"/>), and
    /// an animated cursor (<see cref="Ani"/>), read only.
    /// Between these, all frames are kept with their timing (an animated GIF becomes an animated WebP, JPEG XL or AVIF
    /// and the other way round); any other target gets the first frame.
    /// </summary>
    private static readonly HashSet<string> Animated = ["gif", "webp", "apng", "mng", "jxl", AvifSequence.Format, "ani", "aseprite"];

    /// <summary>
    /// The edge an image engine offers from a picture in <paramref name="source"/> to <paramref name="target"/>. GIF
    /// holds 256 colours, so a still picture costs more there: it reaches video through a full-colour PNG instead
    /// (FFmpeg), while animations and multi-page files still go through GIF and keep their frames. Still picture → APNG
    /// costs as much, so photos never reach video as a one-frame animation. FITS → TIFF and HGT → TIFF keep raw
    /// scientific/elevation data for further processing: they cost a little more, so other formats are reached through a
    /// stretched PNG or JPG instead.
    /// </summary>
    public static ConversionEdge Edge(string source, string target) =>
        new(source, target, target is "gif" or "apng" && !MultiFrame.Contains(source) && !Animated.Contains(source) ? 12
            : source is "fits" or "hgt" && target == "tiff" ? 11 : 10);

    /// <summary>True when frames of <paramref name="sourceFormat"/> are written as one animation in <paramref name="targetFormat"/>.</summary>
    public static bool KeepsAnimation(string sourceFormat, string targetFormat) =>
        Animated.Contains(sourceFormat) && (targetFormat == "avif" || Animated.Contains(targetFormat));

    /// <summary>
    /// Formats written without an alpha channel: transparent pixels are flattened onto the background colour. HEIC
    /// could carry alpha as an auxiliary picture; Filee's writer (Heic/HeicWriter) does not. XBM and WBMP are 1-bit, PFM
    /// has no alpha, and the alpha planes of PCX and Sun Raster are an ImageMagick extension other programs ignore (its
    /// palette writers drop them altogether).
    /// </summary>
    private static readonly HashSet<string> NoAlpha = ["jpg", "ppm", "heic", "xbm", "wbmp", "pfm", "pcx", "ras"];

    /// <summary>False for formats Filee writes without transparency (<see cref="NoAlpha"/>): nothing to trim there.</summary>
    public static bool HoldsAlpha(string format) => !NoAlpha.Contains(format);

    /// <summary>
    /// Formats read with their ImageMagick coder named instead of guessed from the file: some extensions mean another
    /// format to ImageMagick (.rgb and .bw are headerless pixel data there, SGI here) and WBMP has no signature.
    /// </summary>
    public static readonly HashSet<string> ExplicitCoder =
        ["mng", "qoi", "dds", "pcx", "cur", "xpm", "xbm", "wbmp", "pam", "pfm", "sgi", "ras", "miff", "dcm", "pcd", "exr", "hdr", "dpx"];

    /// <summary>
    /// Formats holding one picture in several sizes (icons, the icon of a program) or mipmaps: the largest is converted.
    /// </summary>
    private static readonly HashSet<string> SizeVariants = ["ico", "cur", "dds", FormatRegistry.Program];

    /// <summary>
    /// Packages of a picture and more, of which the picture is read (<see cref="ImageReader"/>): an iPhone LIVP, a Krita
    /// KRA, an OpenRaster ORA, a Paint.NET PDN (<see cref="PaintNet"/>), a Valve texture (VTF, <see cref="Vtf"/>), a
    /// Blizzard texture (BLP, <see cref="Blp"/>), the icon of a Windows program or library (<see cref="ProgramIcon"/>).
    /// </summary>
    public static readonly string[] Packages = ["livp", "kra", "ora", "pdn", "vtf", "blp", FormatRegistry.Program];

    /// <summary>
    /// Every format ImageMagick reads as input: the raster formats, the picture of <see cref="Packages"/> and, on
    /// Windows, the metafiles.
    /// </summary>
    public static IEnumerable<string> Sources =>
        OperatingSystem.IsWindows() ? [.. Readable, .. Packages, .. Metafiles] : [.. Readable, .. Packages];

    public static MagickFormat ToMagickFormat(string formatId) => formatId switch
    {
        "png" => MagickFormat.Png,
        "jpg" => MagickFormat.Jpeg,
        "webp" => MagickFormat.WebP,
        "tiff" => MagickFormat.Tiff,
        "bmp" => MagickFormat.Bmp,
        "gif" => MagickFormat.Gif,
        "ico" => MagickFormat.Icon,
        "avif" => MagickFormat.Avif,
        "heic" => MagickFormat.Heic,
        "jxl" => MagickFormat.Jxl,
        "jp2" => MagickFormat.Jp2,
        "psd" => MagickFormat.Psd,
        "psb" => MagickFormat.Psb,
        "tga" => MagickFormat.Tga,
        "ppm" => MagickFormat.Ppm,
        "mng" => MagickFormat.Mng,
        "qoi" => MagickFormat.Qoi,
        "dds" => MagickFormat.Dds,
        "pcx" => MagickFormat.Pcx,
        "cur" => MagickFormat.Cur,
        "xpm" => MagickFormat.Xpm,
        "xbm" => MagickFormat.Xbm,
        "wbmp" => MagickFormat.Wbmp,
        "pam" => MagickFormat.Pam,
        "pfm" => MagickFormat.Pfm,
        "sgi" => MagickFormat.Sgi,
        "ras" => MagickFormat.Sun,
        "miff" => MagickFormat.Miff,
        "dcm" => MagickFormat.Dcm,
        "pcd" => MagickFormat.Pcd,
        "exr" => MagickFormat.Exr,
        "hdr" => MagickFormat.Hdr,
        "dpx" => MagickFormat.Dpx,
        // Every frame is a PNG; Apng assembles the animation (ImageMagick would need FFmpeg for it).
        "apng" => MagickFormat.Png,
        _ => throw new NotSupportedException($"ImageMagick cannot handle '{formatId}'."),
    };

    /// <summary>
    /// ImageMagick format and file extension for writing <paramref name="targetFormat"/>. The "ppm" format covers the
    /// Netpbm family: a grayscale result, or a .pgm/.pbm source kept as such, is written as PGM/PBM with its own extension.
    /// </summary>
    /// <param name="sourcePath">Input file of the step, used to keep the Netpbm sub-format of .pgm/.pbm sources.</param>
    public static (MagickFormat Format, string Extension) OutputFormat(string targetFormat, ImageOptions options, string? sourcePath = null)
    {
        if (targetFormat != "ppm")
            return (ToMagickFormat(targetFormat), targetFormat);
        var sourceExtension = sourcePath is null ? "" : Path.GetExtension(sourcePath).TrimStart('.').ToLowerInvariant();
        return sourceExtension switch
        {
            "pbm" => (MagickFormat.Pbm, "pbm"),
            "pgm" => (MagickFormat.Pgm, "pgm"),
            _ when options.Grayscale => (MagickFormat.Pgm, "pgm"),
            _ => (MagickFormat.Ppm, "ppm"),
        };
    }

    /// <summary>
    /// Chooses which frames of a (possibly multi-frame) source are converted.
    /// ICO, CUR, DDS, a program's icon: the largest image. Animations (GIF, WebP, APNG, MNG, JPEG XL, AVIF, ANI): every frame
    /// for an animated or TIFF target, else the first frame.
    /// PSD/PSB: the composite (frame 0; any further frames are layers). Otherwise: all frames/pages.
    /// </summary>
    public static List<IMagickImage<byte>> SelectFrames(MagickImageCollection images, string sourceFormat, string targetFormat)
    {
        if (Animated.Contains(sourceFormat) && images.Count > 1)
            images.Coalesce(); // animation frames can be partial; coalescing makes every frame a full image

        var frames = images.ToList();
        if (frames.Count <= 1)
            return frames;
        if (sourceFormat is "psd" or "psb")
            return [frames[0]];
        if (SizeVariants.Contains(sourceFormat))
            return [frames.OrderByDescending(f => (long)f.Width * f.Height).First()];
        if (Animated.Contains(sourceFormat) && !MultiFrame.Contains(targetFormat) && !KeepsAnimation(sourceFormat, targetFormat))
            return [frames[0]];
        return frames;
    }

    /// <summary>
    /// The longest side a format stores: JPEG 65,535 px (65,500 keeps clear of encoder rounding), WebP 16,383 px,
    /// AVIF 16,384 px, Paint.NET 65,535 px, GIMP 524,288 px. Other formats take more than any image Filee makes.
    /// </summary>
    public static double MaxSide(string targetFormat) => targetFormat switch
    {
        "jpg" or "jpeg" => 65_500,
        "webp" => 16_383,
        "avif" => 16_384,
        "pdn" => PaintNetWriter.MaxSide,
        "xcf" => XcfWriter.MaxSide,
        "vtf" => VtfWriter.MaxSide,
        _ => double.PositiveInfinity,
    };

    /// <summary>
    /// Scales an image down until both sides fit <see cref="MaxSide"/>. A 1200 × 74,673 px long image used to fail as
    /// JPG with "could not write the file" (issue #50).
    /// </summary>
    private static void FitFormat(IMagickImage<byte> image, string targetFormat)
    {
        var scale = Math.Min(1, MaxSide(targetFormat) / Math.Max(image.Width, image.Height));
        if (scale < 1)
            image.Resize((uint)Math.Max(1, Math.Floor(image.Width * scale)), (uint)Math.Max(1, Math.Floor(image.Height * scale)));
    }

    /// <summary>
    /// How much <see cref="ApplyOptions"/> resizes a width x height image before <see cref="FitFormat"/> (1 when it
    /// does not). Custom sizing with the aspect kept takes one scale for both sides (never above 1 for a box that
    /// only shrinks); stretched, the height's factor is what a tall run of pages has to fit.
    /// </summary>
    public static double ResizeScale(double width, double height, ImageOptions options) =>
        options.CustomSize is { Width: > 0, Height: > 0 } custom
            ? custom.LockAspect
                ? custom.FitScale(width, height)
                : custom.ClampedHeight / height
            : options.ClampedMinShortEdge is { } minShortEdge
                ? MinShortEdgeScale(width, height, minShortEdge)
                : options.Resize switch
                {
                    ResizeMode.Percent when options.ResizePercent > 0 => options.ResizePercent / 100.0,
                    ResizeMode.LongEdge when options.LongEdge > 0 => Math.Min(1, options.LongEdge / Math.Max(width, height)),
                    ResizeMode.Width when options.Width > 0 => Math.Min(1, options.Width / width),
                    _ => 1,
                };

    /// <summary>
    /// The most pixels a minimum short edge enlarges a picture to: as many as the largest custom size holds. Without
    /// it a hairline strip (16 x 4000 px, short edge to 4000) would ask for a picture of 4 billion pixels.
    /// </summary>
    internal const double MaxEnlargedPixels = (double)CustomImageSize.MaxSide * CustomImageSize.MaxSide;

    /// <summary>
    /// The factor that brings the shorter edge of a width x height picture up to <paramref name="minShortEdge"/>
    /// (issue #652): 1 when it already reaches it (never below 1, so nothing shrinks), and at most what keeps the
    /// result within <see cref="MaxEnlargedPixels"/>.
    /// </summary>
    public static double MinShortEdgeScale(double width, double height, int minShortEdge)
    {
        var scale = minShortEdge / Math.Min(width, height);
        return scale <= 1 ? 1 : Math.Max(1, Math.Min(scale, Math.Sqrt(MaxEnlargedPixels / (width * height))));
    }

    /// <summary>The ImageMagick filter for <paramref name="filter"/>, or null for Auto (ImageMagick chooses).</summary>
    public static FilterType? Filter(ResizeFilter filter) => filter switch
    {
        ResizeFilter.Lanczos => FilterType.Lanczos,
        ResizeFilter.Mitchell => FilterType.Mitchell,
        ResizeFilter.CatmullRom => FilterType.Catrom,
        ResizeFilter.Bilinear => FilterType.Triangle,
        ResizeFilter.Box => FilterType.Box,
        ResizeFilter.Nearest => FilterType.Point,
        _ => null,
    };

    /// <summary>Turns and mirrors an image as <paramref name="options"/> say (part of <see cref="ApplyOptions"/>).</summary>
    public static void Turn(IMagickImage<byte> image, ImageOptions options)
    {
        switch (options.Rotation)
        {
            case ImageRotation.Right90:
                image.Rotate(90);
                break;
            case ImageRotation.Left90:
                image.Rotate(-90);
                break;
            case ImageRotation.Rotate180:
                image.Rotate(180);
                break;
        }
        // ImageMagick's Flop mirrors left ↔ right, Flip top ↔ bottom.
        if (options.Flip == ImageFlip.Horizontal)
            image.Flop();
        else if (options.Flip == ImageFlip.Vertical)
            image.Flip();
    }

    /// <summary>
    /// Crops <paramref name="image"/> to the box around its pixels that aren't fully transparent (issue #332). Unlike
    /// ImageMagick's Trim, which trims whatever colour the corners have, only transparency counts: a picture whose content
    /// touches a corner keeps its solid border. Nothing changes without transparency, or when every pixel is transparent.
    /// </summary>
    public static void TrimTransparentBorders(IMagickImage<byte> image)
    {
        if (!image.HasAlpha)
            return;
        int width = (int)image.Width, height = (int)image.Height;
        var rgba = PixelBytes.Read(image, PixelMapping.RGBA)!;
        int left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (rgba[(y * width + x) * 4 + 3] == 0)
                    continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }
        if (right < 0 || (left == 0 && top == 0 && right == width - 1 && bottom == height - 1))
            return;
        image.Crop(new MagickGeometry(left, top, (uint)(right - left + 1), (uint)(bottom - top + 1)));
        image.ResetPage();
    }

    /// <summary>Applies resize / colour / metadata options to one frame.</summary>
    /// <param name="logo">The watermark's logo, read once for many frames; read for this frame when null.</param>
    public static void ApplyOptions(IMagickImage<byte> image, ImageOptions options, string targetFormat, Watermarker.Logo? logo = null)
    {
        // A marked video frame's copy (#1205): what it says about itself is for the export's strip only. A picture made
        // from it through the image step (resized, converted, marked again as a picture of its own) isn't that frame's
        // copy, so the text goes, and a frame being saved gets its own below. Routes that skip this step can keep it;
        // MarkedFrames replaces only copies named as Annotate names them.
        var carried = FrameTags.FromText(image.GetAttribute(FrameTags.Key));
        image.RemoveAttribute(FrameTags.Key);
        var turned = options.TurnsOrMirrors || image.Orientation is not (Orientation.TopLeft or Orientation.Undefined);
        image.AutoOrient();

        // "Pixelate / blur": the parts were drawn on the picture as it is seen, before it is turned or resized. It also
        // drops the small previews of the uncovered picture a file can carry.
        AreaHider.Apply(image, options);
        // "Annotate": the marks were drawn on the picture as it is seen too, after any parts were hidden.
        Annotations.Annotator.Apply(image, options);

        // After AutoOrient, so a phone photo turns the way it looks, not the way its pixels are stored.
        Turn(image, options);
        // The small preview kept in the EXIF data still shows the picture as it was: Explorer and photo apps that
        // use it would show it unturned. As HeicWriter does, drop it once the pixels turned.
        if (turned && image.GetExifProfile() is { } exif && exif.ThumbnailLength > 0)
        {
            exif.RemoveThumbnail();
            image.SetProfile(exif);
        }

        // Set on the image, so every later resize uses it: the ones below, the format caps, icons and cursors, and the
        // copies the file-size fit scales down. Auto leaves FilterType unset and ImageMagick picks (issue #1601).
        if (Filter(options.ResizeFilter) is { } filter)
            image.FilterType = filter;

        // "Clean scan" (#1512): the page made a rectangle (#1603) and the border around it trimmed before it is sized, so
        // the page fills it.
        ScanCleaner.SquareUp(image, options.CleanScan);
        ScanCleaner.TrimBorder(image, options.CleanScan);

        // A hand-edited presets.json or an imported bundle can carry sizes the editor would never write, and a
        // width of 0 or below would wrap to about 4 billion px in the (uint) casts below: such a size is skipped,
        // so the picture keeps the preset's own resize behavior (None for a Custom preset) instead. A size above the
        // editor's range is brought down to it, so a hand-edited 200000 x 200000 cannot ask for a 40-gigapixel picture.
        if (options.CustomSize is { Width: > 0, Height: > 0 } custom)
        {
            var customWidth = custom.ClampedWidth;
            var customHeight = custom.ClampedHeight;
            if (custom.LockAspect)
            {
                // The file's own shape is kept: scaled up or down to the largest size that fits inside the box (only
                // down when the box is a maximum, #1270). Both sides come from one scale, so the aspect already
                // matches and Resize keeps it, as it always does.
                var scale = custom.FitScale(image.Width, image.Height);
                if (scale != 1)
                    image.Resize((uint)Math.Max(1, Math.Round(image.Width * scale)), (uint)Math.Max(1, Math.Round(image.Height * scale)));
            }
            else if (image.Width != (uint)customWidth || image.Height != (uint)customHeight)
            {
                // No lock: exactly the asked size, stretching or squeezing the picture on purpose (issue #576). Resize
                // fits inside a box and keeps the aspect on its own, so the flag is what makes this a real stretch.
                image.Resize(new MagickGeometry((uint)customWidth, (uint)customHeight) { IgnoreAspectRatio = true });
            }
        }
        else if (options.ClampedMinShortEdge is { } minShortEdge)
        {
            // Only ever up, in proportion; a picture whose shorter edge already reaches the minimum is not touched
            // (issue #652). The default filter, as for Percent above 100 % and the locked custom size, which enlarge
            // the same way. Both sides come from one scale, so ignoring the aspect only stops ImageMagick from
            // rounding the shorter side one pixel under the minimum while it fits the box.
            var scale = MinShortEdgeScale(image.Width, image.Height, minShortEdge);
            if (scale > 1)
                image.Resize(new MagickGeometry((uint)Math.Max(1, Math.Round(image.Width * scale)), (uint)Math.Max(1, Math.Round(image.Height * scale))) { IgnoreAspectRatio = true });
        }
        else switch (options.Resize)
            {
                case ResizeMode.Percent when options.ResizePercent is > 0 and not 100:
                    image.Resize(new Percentage(options.ResizePercent));
                    break;
                case ResizeMode.LongEdge when options.LongEdge > 0:
                    // Greater = only shrink images that are larger than the box, never upscale.
                    image.Resize(new MagickGeometry((uint)options.LongEdge, (uint)options.LongEdge) { Greater = true });
                    break;
                case ResizeMode.Width when options.Width > 0 && image.Width > options.Width:
                    image.Resize((uint)options.Width, (uint)Math.Max(1, Math.Round(image.Height * (double)options.Width / image.Width)));
                    break;
            }
        FitFormat(image, targetFormat);

        // Before grayscale (a blue signature stays blue until then) and before alpha is flattened for JPG and co.
        if (options.RemoveBackground)
            BackgroundRemover.Apply(image, options.BackgroundTolerance, options.KeepEnclosedBackground);

        // After sizing: straightened, the light evened out; a black-and-white page is not made grey again by a resize.
        ScanCleaner.Clean(image, options.CleanScan);

        if (options.Grayscale)
            image.Grayscale();

        // The logo watermark (#2093): on the picture as it is seen and at its final size, after grayscale (a colour
        // logo stays in colour) and before the metadata goes and alpha is flattened.
        if (logo is not null)
            logo.Apply(image, Watermarker.SeenThrough(options));
        else
            Watermarker.Apply(image, options);

        // "Add background": the picture as it now is (turned, sized, its background removed) set on the look. Before
        // the metadata is dropped and before alpha is flattened, though the canvas has none: it is opaque everywhere.
        if (options.Backdrop is { } look)
            BackdropComposer.Apply(image, look);

        // The export of marked video frames: the time and note in a strip below the picture as it now is, read from its
        // own text before the metadata goes. A PDF page draws them itself, as outlines (Pdf/FramePage).
        if (targetFormat != "pdf")
            Annotations.FrameCaption.Apply(image, options, carried);

        if (options.Dpi is > 0)
            image.Density = new Density(options.Dpi.Value, options.Dpi.Value, DensityUnit.PixelsPerInch);

        if (!options.KeepMetadata)
        {
            var colorProfile = options.KeepColorProfile ? image.GetColorProfile() : null;
            image.Strip();
            if (colorProfile is not null)
                image.SetProfile(colorProfile);
        }

        // A marked video frame's copy says what it is (#1205), after the metadata is dropped so it stays: one plain
        // ASCII text (tEXt, or zTXt when long). Magick's Strip keeps the picture's other text (a title, an author) and
        // only tells the PNG writer to leave every text chunk out; so that text goes here, and the writer may write
        // text again, which is then this alone. With metadata removal on, the video's name, length and size go too:
        // they say where the frame came from, which is what removing metadata is for. The frame's time, number and
        // note stay, and so does a key made from the video's name, length and size, which Cut a clip's list needs to
        // match the copy to its video. It can't be read back to them, though someone who has the video can tell that a
        // copy came from it, as the list does (FrameTags.WithoutVideo).
        if (options.Frame is { } frame)
        {
            if (!options.KeepMetadata)
                foreach (var name in image.AttributeNames.ToList())
                    image.RemoveAttribute(name);
            image.SetAttribute(FrameTags.Key, FrameTags.ToText(options.KeepMetadata ? frame : FrameTags.WithoutVideo(frame)));
            if (image.GetArtifact("png:exclude-chunk") is { } excluded)
                image.SetArtifact("png:exclude-chunk", string.Join(',', excluded.Split(',')
                    .Where(chunk => chunk.Trim() is not ("tEXt" or "zTXt") && !chunk.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))));
        }

        if (NoAlpha.Contains(targetFormat) && image.HasAlpha)
        {
            image.BackgroundColor = ParseColor(options.Background);
            image.Alpha(AlphaAction.Remove);
        }
        // Magick.NET-Q8 stores 8 bits per channel; a 16-bit source still keeps Depth = 16, which makes
        // ImageMagick write 16-bit files (or 12-bit AVIF) padded with duplicated 8-bit samples (#1547).
        if (image.Depth > 8)
            image.Depth = 8;

        var quality = (uint)Math.Clamp(options.Quality, 1, 100);
        // Turning a JPEG has to re-encode it: at the photo's own quality (Magick's estimate when it read the file), not
        // above it, or a phone photo saved at 75 comes back at 95, bigger and no better.
        // "Compress image" likewise never raises a photo's quality, and "Remove metadata" keeps it as it was.
        var sourceQuality = targetFormat == "jpg" && image.Format == MagickFormat.Jpeg && image.Quality is > 0 and <= 100 ? image.Quality : 0;
        if ((options.TurnsOrMirrors || options.MaxCompression) && sourceQuality > 0)
            quality = Math.Min(quality, sourceQuality);
        if (options.KeepSourceQuality && sourceQuality > 0)
            quality = sourceQuality;
        switch (targetFormat)
        {
            case "jpg":
            case "avif":
                image.Quality = quality;
                break;
            case "jxl":
            case "jp2":
                // 100 means lossless for both encoders (JPEG XL distance 0, JPEG 2000 reversible 5/3 wavelet).
                image.Quality = quality;
                break;
            case "webp":
                image.Quality = quality;
                if (options.WebpLossless)
                    image.Settings.SetDefine(MagickFormat.WebP, "lossless", true);
                break;
            case "png" when options.MaxCompression:
                // zlib level 9 with adaptive row filters: the smallest PNG ImageMagick writes, the same pixels.
                image.Settings.SetDefine(MagickFormat.Png, "compression-level", "9");
                image.Settings.SetDefine(MagickFormat.Png, "compression-filter", "5");
                break;
            case "tiff":
                image.Settings.Compression = options.TiffCompression switch
                {
                    TiffCompression.Lzw => CompressionMethod.LZW,
                    TiffCompression.Zip => CompressionMethod.Zip,
                    _ => CompressionMethod.NoCompression,
                };
                break;
            case "ico":
                PrepareIcon(image, options);
                break;
            case "cur":
                // A cursor stores at most 256 × 256 pixels.
                if (image.Width > 256 || image.Height > 256)
                    image.Resize(new MagickGeometry(256, 256));
                break;
            case "psd":
            case "psb":
                // ImageMagick writes a broken layer section for palette images with transparency (as read from
                // PNG or GIF): store them as direct colour.
                image.ClassType = ClassType.Direct;
                break;
        }
    }

    /// <summary>
    /// Writes frames using the allocator. Multi-frame targets (and animations, see <see cref="KeepsAnimation"/>) get
    /// one file; other targets get one file per frame with a <c>_p{n}</c> suffix when there is more than one frame.
    /// </summary>
    /// <param name="options">Options of the preset (the Netpbm sub-format depends on them).</param>
    /// <param name="sourcePath">Input file of the step, see <see cref="OutputFormat"/>.</param>
    /// <param name="animation">
    /// The frames are an animation: write them into one file even for a WebP or AVIF target (ImageMagick writes several
    /// frames as an AVIF image sequence, whose first frame is also the still picture for viewers that don't play it).
    /// </param>
    /// <param name="notice">Gets a note for the file's result (a size target that couldn't be met).</param>
    public static List<string> Write(IReadOnlyList<IMagickImage<byte>> frames, string targetFormat, IOutputAllocator output,
        ImageOptions? options = null, string? sourcePath = null, bool animation = false, Action<string>? notice = null,
        Action<uint>? usedQuality = null)
    {
        var written = new List<string>();
        if (targetFormat is "pdn" or "xcf")
        {
            // Paint.NET's and GIMP's own files, written by Filee (PaintNetWriter, XcfWriter): one picture per file, as
            // one layer.
            for (var i = 0; i < frames.Count; i++)
            {
                var layered = output.Allocate(targetFormat, frames.Count > 1 ? $"_p{i + 1}" : null);
                if (layered is null)
                    continue;
                WriteImage(frames[i], layered, targetFormat);
                written.Add(layered);
            }
            return written;
        }
        if (targetFormat == "vtf")
        {
            // Valve's texture, written by Filee (VtfWriter): every frame in one file, an animated texture for several.
            var vtf = output.Allocate("vtf");
            if (vtf is null)
                return written;
            VtfWriter.Write(frames, vtf);
            written.Add(vtf);
            return written;
        }
        var (format, extension) = OutputFormat(targetFormat, options ?? new ImageOptions(), sourcePath);

        if (targetFormat == "apng")
        {
            // One file, also for a single frame (a one-frame animation).
            var animationPath = output.Allocate(extension);
            if (animationPath is null)
                return written;
            Apng.Write(frames, animationPath);
            written.Add(animationPath);
            return written;
        }

        if (frames.Count > 1 && (MultiFrame.Contains(targetFormat) || animation))
        {
            var path = output.Allocate(extension);
            if (path is null)
                return written;
            using var collection = new MagickImageCollection();
            foreach (var frame in frames)
            {
                var copy = frame.Clone();
                if (copy.Depth > 8)
                    copy.Depth = 8;
                collection.Add(copy);
            }
            if (targetFormat == "avif")
                MatchAlpha(collection);
            collection.Write(path, format);
            written.Add(path);
            return written;
        }

        for (var i = 0; i < frames.Count; i++)
        {
            var path = output.Allocate(extension, frames.Count > 1 ? $"_p{i + 1}" : null);
            if (path is null)
                continue;
            if (frames[i].Depth > 8)
                frames[i].Depth = 8;
            frames[i].Write(path, format);
            // Animations and multi-page files written above aren't fitted: the queue refuses them when they're too large.
            if (options is { TargetSizeBytes: > 0 })
            {
                // "Clean" → shrink: the same fitting as a size limit, aiming for 90–100 % of the target, and keeping the
                // smallest result it got to (with a notice) where a limit would refuse.
                var target = options.TargetSizeBytes.Value;
                if (!FitToSize(frames[i], path, format, target, (long)(target * TargetFloor), keepPixels: false, keepSmallest: true))
                    notice?.Invoke("notice.shrink_missed");
            }
            else if (options is { MaxSizeMb: > 0 } or { MinSizeMb: > 0 })
                FitToSize(frames[i], path, format, SizeLimit.Bytes(options.MaxSizeMb), SizeLimit.MinimumBytes(options.MinSizeMb),
                    options.MaxSizeKeepsPixels, usedQuality: i == 0 ? usedQuality : null);
            // ImageMagick writes a CUR as an icon: made a cursor, its hotspot at the top left (CursorFile).
            if (targetFormat == "cur")
                CursorFile.Write(path);
            written.Add(path);
        }
        return written;
    }

    /// <summary>
    /// Writes one prepared frame exactly as <see cref="Write"/> does, into a temporary folder that is removed before
    /// returning, and reports the bytes and the quality actually used (a size limit can lower it). The before/after
    /// compression preview (#2092) shows this size as exact, so it goes through the same encoder and the same
    /// <see cref="FitToSize"/> steps as the conversion.
    /// </summary>
    internal static (long Bytes, int Quality, uint Width, uint Height) MeasureOne(IMagickImage<byte> frame,
        ImageOptions options, string targetFormat, string sourcePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var folder = Path.Combine(Path.GetTempPath(), "filee-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var extension = OutputFormat(targetFormat, options, sourcePath).Extension;
            string? written = null;
            uint quality = frame.Quality;
            var allocator = new MeasureAllocator(folder, extension, path => written = path);
            Write([frame], targetFormat, allocator, options, sourcePath, usedQuality: q => quality = q);
            if (written is null || !File.Exists(written))
                throw new InvalidOperationException("The picture could not be encoded for the preview.");
            return (new FileInfo(written).Length, (int)quality, frame.Width, frame.Height);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // On Windows an antivirus can hold a handle for a moment; the folder is in the system temp directory.
            }
        }
    }

    private sealed class MeasureAllocator(string folder, string extension, Action<string> set) : IOutputAllocator
    {
        public string? Allocate(string ext, string? suffix = null)
        {
            var path = Path.Combine(folder, "preview." + (string.IsNullOrEmpty(ext) ? extension : ext));
            set(path);
            return path;
        }
    }

    /// <summary>
    /// Gives the frames of an AVIF sequence one kind of alpha. The sequence has one alpha track, and ImageMagick stores a
    /// frame without an alpha channel as fully transparent in it: an opaque first frame of a GIF that turns transparent
    /// later would vanish. So every frame gets the channel when any of them is transparent, and none when all are opaque
    /// (an APNG's frames all have one), which saves the track.
    /// </summary>
    internal static void MatchAlpha(IEnumerable<IMagickImage<byte>> frames)
    {
        var action = frames.All(frame => frame.IsOpaque) ? AlphaAction.Off : AlphaAction.Set;
        foreach (var frame in frames)
            frame.Alpha(action);
    }

    /// <summary>A fitted picture is never made smaller than this long edge (nor than its own): below it, it's a thumbnail.</summary>
    internal const int MinFittedLongEdge = 640;

    /// <summary>The lowest quality <see cref="FitToSize"/> saves at.</summary>
    internal const int MinFittedQuality = 50;

    /// <summary>
    /// The lowest quality <see cref="FitToSize"/> saves at when the picture keeps its pixels: blocky, but asked for in
    /// place of a smaller picture (#1270).
    /// </summary>
    internal const int MinKeptPixelsQuality = 10;

    /// <summary>The part of a "Clean" size target the fitted picture should reach: 90–100 % of it.</summary>
    internal const double TargetFloor = 0.9;

    /// <summary>
    /// Saves <paramref name="image"/> again until <paramref name="path"/> is at most <paramref name="limit"/> bytes: a
    /// lower quality first (down to <see cref="MinFittedQuality"/>, where a lossy format still looks fine), then fewer
    /// pixels, but never below a long edge of <see cref="MinFittedLongEdge"/>. With <paramref name="keepPixels"/> the
    /// pixels stay and only the quality goes down, to <see cref="MinKeptPixelsQuality"/>. Refuses when it still doesn't
    /// fit, rather than hand over a file that breaks the limit or a thumbnail, unless <paramref name="keepSmallest"/>
    /// keeps that smallest result. Under <paramref name="minimum"/> (#662), a lossy format is saved again at a higher
    /// quality, never with more pixels, searched by halves up to 100 for the best that stays within the limit; the queue
    /// tells about a file that stays under it.
    /// </summary>
    /// <param name="limit">Most bytes; 0 = no limit.</param>
    /// <param name="minimum">Fewest bytes; 0 = no minimum.</param>
    /// <param name="keepPixels">Never make the picture smaller (<see cref="ImageOptions.MaxSizeKeepsPixels"/>).</param>
    /// <param name="keepSmallest">
    /// Keep the smallest result when the limit can't be met, instead of refusing ("Clean": a target, not a limit).
    /// </param>
    /// <returns>Whether the file is within <paramref name="limit"/>.</returns>
    internal static bool FitToSize(IMagickImage<byte> image, string path, MagickFormat format, long limit, long minimum = 0,
        bool keepPixels = false, bool keepSmallest = false, Action<uint>? usedQuality = null)
    {
        var size = new FileInfo(path).Length;
        if (limit <= 0)
            limit = long.MaxValue;
        if (size <= limit && size >= minimum)
        {
            usedQuality?.Invoke(image.Quality);
            return true;
        }
        using var copy = image.Clone();
        var lossy = format is MagickFormat.Jpeg or MagickFormat.WebP or MagickFormat.Avif or MagickFormat.Jxl or MagickFormat.Jp2;
        var floor = Math.Min(MinFittedLongEdge, Math.Max(copy.Width, copy.Height));
        var lowestQuality = (uint)(keepPixels ? MinKeptPixelsQuality : MinFittedQuality);
        // The lowest quality known to be over the limit: the search back up for the minimum stays under it.
        var tooLarge = 101u;
        while (size > limit)
        {
            if (lossy && copy.Quality > lowestQuality)
            {
                tooLarge = copy.Quality;
                copy.Quality = Math.Max(lowestQuality, copy.Quality - 10);
            }
            else if (keepPixels)
                break;
            else
            {
                var longEdge = Math.Max(copy.Width, copy.Height);
                if (longEdge <= floor)
                    break;
                // The file shrinks about as the pixel count does: aim a little under the limit, but not below the floor.
                var scale = Math.Max(Math.Clamp(Math.Sqrt((double)limit / size) * 0.95, 0.3, 0.9), (double)floor / longEdge);
                copy.Resize(new MagickGeometry((uint)Math.Max(1, Math.Round(copy.Width * scale)), (uint)Math.Max(1, Math.Round(copy.Height * scale))));
                // Fewer pixels: a higher quality may fit again.
                tooLarge = 101u;
            }
            copy.Write(path, format);
            size = new FileInfo(path).Length;
        }
        usedQuality?.Invoke(copy.Quality);
        if (size > limit)
        {
            if (keepSmallest)
                return false;
            throw new ConversionRefusedException("error.over_size_limit", SizeLimit.Describe(size, limit, image: true));
        }

        // Still the copy fitted above (its pixels), never the picture as it came: the highest quality under the limit,
        // by halves between the one that fits and the lowest known to be over it.
        if (lossy && size < minimum && copy.Quality < 100)
        {
            uint fits = copy.Quality, over = Math.Min(tooLarge, 101u);
            for (var step = 0; step < 7 && over - fits > 1; step++)
            {
                var mid = (fits + over) / 2;
                copy.Quality = mid;
                copy.Write(path, format);
                size = new FileInfo(path).Length;
                if (size > limit)
                    over = mid;
                else
                {
                    fits = mid;
                    if (size >= minimum)
                        break;
                }
            }
            if (copy.Quality != fits)
            {
                copy.Quality = fits;
                copy.Write(path, format);
            }
            usedQuality?.Invoke(copy.Quality);
        }
        return true;
    }

    /// <summary>
    /// Writes one image as <paramref name="targetFormat"/> (APNG through <see cref="Apng"/>, Paint.NET's PDN through
    /// <see cref="PaintNetWriter"/>, GIMP's XCF through <see cref="XcfWriter"/>, a Valve texture through
    /// <see cref="VtfWriter"/>).
    /// </summary>
    public static void WriteImage(IMagickImage<byte> image, string path, string targetFormat)
    {
        if (targetFormat == "apng")
            Apng.Write([image], path);
        else if (targetFormat == "pdn")
            PaintNetWriter.Write(image, path);
        else if (targetFormat == "xcf")
            XcfWriter.Write(image, path);
        else if (targetFormat == "vtf")
            VtfWriter.Write([image], path);
        else
        {
            if (image.Depth > 8)
                image.Depth = 8;
            image.Write(path, ToMagickFormat(targetFormat));
        }
    }

    private static void PrepareIcon(IMagickImage<byte> image, ImageOptions options)
    {
        // Icons must be square: pad the shorter side with transparency, then let ImageMagick
        // generate every requested size inside one .ico file.
        var side = Math.Max(image.Width, image.Height);
        if (image.Width != image.Height)
        {
            image.BackgroundColor = MagickColors.Transparent;
            image.Extent(side, side, Gravity.Center);
        }
        if (side > 256)
            image.Resize(256, 256);

        var sizes = options.IcoSizes.Where(s => s is > 0 and <= 256).Distinct().OrderDescending().ToList();
        if (sizes.Count == 0)
            sizes = [256, 48, 32, 16];
        // Resized on purpose to less than an icon holds ("Edit pictures": 512 × 512 → 32 × 32): the icon is that size and
        // the smaller ones asked for, not the larger sizes blown up from it.
        if (options.Resize != ResizeMode.None && side < 256)
            sizes = [(int)side, .. sizes.Where(s => s < side)];
        image.Settings.SetDefine(MagickFormat.Icon, "auto-resize", string.Join(',', sizes));
        // ImageMagick stores only sizes over 256 px as PNG, so the 256 px size was a bitmap of up to 264 KB (#1783). Windows has
        // stored that size as PNG since Vista; the smaller ones stay bitmaps, which every icon reader opens.
        image.Settings.SetDefine(MagickFormat.Icon, "png-compression-size", "256");
    }

    internal static MagickColor ParseColor(string hex)
    {
        try
        {
            return new MagickColor(string.IsNullOrWhiteSpace(hex) ? "#FFFFFF" : hex);
        }
        catch (ArgumentException)
        {
            return new MagickColor("#FFFFFF");
        }
    }
}
