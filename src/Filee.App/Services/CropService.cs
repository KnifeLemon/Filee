// Loads image previews and performs crops using ImageMagick and OutputPathResolver.

using System.IO;
using Avalonia.Media.Imaging;
using Filee.App.Controls;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Magick;
using Filee.Engines.Pdf;
using ImageMagick;
using ImageMagick.Drawing;
using ImageMagick.Formats;
using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

public enum CropStatus
{
    Success,
    SkippedExists,
    Failed,
}

public sealed record CropResult(CropStatus Status, string? OutputPath, string? ErrorKey, string? ErrorDetail);

public static class CropService
{
    // Circle crops need graded alpha. GIF and XPM only offer a transparent palette entry.
    public static bool CircleRequiresPng(string path) => CirclePreservedFormat(path) is null;

    private static MagickFormat? CirclePreservedFormat(string path)
    {
        var format = FormatRegistry.Detect(path)?.Id;
        return format is "png" or "webp" or "jxl" or "tiff" or "bmp" or "dds" or "avif" or "jp2" or "ico" or "cur" or
            "psd" or "psb" or "tga" or "mng" or "qoi" or "pam" or "sgi" or "miff" or "exr"
            ? ImageEncoder.ToMagickFormat(format) : null;
    }

    private static MagickReadSettings CreateReadSettings(string inputPath)
    {
        var ext = Path.GetExtension(inputPath).TrimStart('.').ToLowerInvariant();
        var settings = new MagickReadSettings();
        if (ImageEncoder.ExplicitCoder.Contains(ext))
            settings.Format = ImageEncoder.ToMagickFormat(ext);
        return settings;
    }

    private static void EnsureNotAnimated(string inputPath)
    {
        if (inputPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            return;
        if (inputPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && Apng.IsAnimated(inputPath))
            throw new NotSupportedException("Animated PNG files cannot be cropped interactively.");

        var readSettings = CreateReadSettings(inputPath);
        var infos = readSettings.Format != MagickFormat.Unknown
            ? MagickImageInfo.ReadCollection(inputPath, readSettings).ToList()
            : MagickImageInfo.ReadCollection(inputPath).ToList();

        if (infos.Count > 1)
            throw new NotSupportedException("Multi-frame / animated images cannot be cropped interactively.");
    }

    /// <summary>
    /// Loads an image as a standard Avalonia Bitmap along with its true pixel dimensions,
    /// properly oriented according to EXIF.
    /// </summary>
    public static async Task<(Bitmap Bitmap, int Width, int Height)> LoadPreviewAsync(string inputPath)
    {
        return await Task.Run(() =>
        {
            if (inputPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                var preview = PdfPageTools.Preview(inputPath);
                using var previewStream = new MemoryStream(preview.Png);
                return (new Bitmap(previewStream), preview.Width, preview.Height);
            }
            EnsureNotAnimated(inputPath);

            var readSettings = CreateReadSettings(inputPath);
            using var image = readSettings.Format != MagickFormat.Unknown
                ? new MagickImage(inputPath, readSettings)
                : new MagickImage(inputPath);

            if (readSettings.Format == MagickFormat.Dds)
                DdsChannelOrder.Correct(inputPath, image);
            image.AutoOrient();
            var origWidth = (int)image.Width;
            var origHeight = (int)image.Height;

            // Generate an in-memory PNG for the viewport, downscaling huge images for UI fluidity.
            const int maxDisplayDim = 2560;
            if (image.Width > maxDisplayDim || image.Height > maxDisplayDim)
            {
                image.Resize(new MagickGeometry((uint)maxDisplayDim, (uint)maxDisplayDim) { Greater = true });
            }

            using var mem = new MemoryStream();
            image.Write(mem, MagickFormat.Png);
            mem.Position = 0;
            var bitmap = new Bitmap(mem);

            return (bitmap, origWidth, origHeight);
        });
    }

    /// <summary>
    /// Crops the image at <paramref name="inputPath"/> with the given pixel coordinates and saves the result using
    /// the preset's output rule and the application's default output settings.
    /// </summary>
    public static async Task<CropResult> CropFileAsync(
        string inputPath,
        int x, int y, int width, int height,
        Preset preset,
        UserDataStore store,
        ILocalizer loc,
        ILogger? log = null,
        int? originalWidth = null,
        int? originalHeight = null,
        CropQuad? corners = null,
        bool circle = false,
        IEnumerable<string>? protectedPaths = null)
    {
        return await Task.Run(() =>
        {
            try
            {
                EnsureNotAnimated(inputPath);

                var ext = Path.GetExtension(inputPath).TrimStart('.');
                var isPdf = ext.Equals("pdf", StringComparison.OrdinalIgnoreCase);
                if (circle && (isPdf || corners is not null))
                    throw new NotSupportedException("Circle crops require a picture and a rectangular frame.");
                var circleFormat = circle ? CirclePreservedFormat(inputPath) : null;
                var outputExtension = circle && circleFormat is null ? "png" : ext;
                var appliedPreset = store.Settings.WithDefaultOutput(preset);
                var tokens = new OutputPathResolver.Tokens(inputPath, loc.DisplayName(appliedPreset), 1, DateTime.Now);
                var outputPath = OutputPathResolver.Resolve(appliedPreset.Output, tokens, outputExtension, File.Exists,
                    protectedPaths: protectedPaths);
                if (outputPath is null)
                {
                    log?.LogInformation("Skipping crop of {Input} as conflict policy resolved to null (file exists)", inputPath);
                    return new CropResult(CropStatus.SkippedExists, null, "toast.skipped", Path.GetFileName(inputPath));
                }

                var outDir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(outDir))
                    Directory.CreateDirectory(outDir);

                if (isPdf)
                {
                    var fullWidth = Math.Max(1, originalWidth ?? x + width);
                    var fullHeight = Math.Max(1, originalHeight ?? y + height);
                    PdfPageTools.CropAll(inputPath, outputPath,
                        (double)x / fullWidth,
                        (double)y / fullHeight,
                        (double)width / fullWidth,
                        (double)height / fullHeight);
                    PreserveDates(inputPath, outputPath, appliedPreset, store, log);
                    return new CropResult(CropStatus.Success, outputPath, null, null);
                }

                var readSettings = CreateReadSettings(inputPath);
                using var image = readSettings.Format != MagickFormat.Unknown
                    ? new MagickImage(inputPath, readSettings)
                    : new MagickImage(inputPath);

                if (readSettings.Format == MagickFormat.Dds)
                    DdsChannelOrder.Correct(inputPath, image);
                image.AutoOrient();

                if (corners is { } quad)
                {
                    // Corners still on a whole-pixel rectangle need no resampling, which would only soften the picture.
                    if (CropMath.AxisAlignedRect(quad, (int)image.Width, (int)image.Height) is { } rect)
                    {
                        image.Crop(new MagickGeometry(rect.X, rect.Y, (uint)rect.Width, (uint)rect.Height));
                        image.ResetPage();
                    }
                    else
                        Straighten(image, quad);
                }
                else
                {
                    var clampedX = Math.Clamp(x, 0, Math.Max(0, (int)image.Width - 1));
                    var clampedY = Math.Clamp(y, 0, Math.Max(0, (int)image.Height - 1));
                    var clampedW = (uint)Math.Clamp(width, 1, Math.Max(1, (int)image.Width - clampedX));
                    var clampedH = (uint)Math.Clamp(height, 1, Math.Max(1, (int)image.Height - clampedY));
                    if (circle)
                        clampedW = clampedH = Math.Min(clampedW, clampedH);

                    image.Crop(new MagickGeometry(clampedX, clampedY, clampedW, clampedH));
                    image.ResetPage();
                    if (circle)
                        MaskCircle(image);
                }

                // Drop EXIF thumbnail so viewers don't show the uncropped preview
                if (image.GetExifProfile() is { } exif && exif.ThumbnailLength > 0)
                {
                    exif.RemoveThumbnail();
                    image.SetProfile(exif);
                }

                if (circleFormat == MagickFormat.Dds)
                    image.Settings.SetDefines(new DdsWriteDefines { Compression = DdsCompression.None });

                if (circle)
                    image.Write(outputPath, circleFormat ?? MagickFormat.Png);
                else
                    image.Write(outputPath);

                PreserveDates(inputPath, outputPath, appliedPreset, store, log);

                return new CropResult(CropStatus.Success, outputPath, null, null);
            }
            catch (NotSupportedException ex)
            {
                log?.LogInformation(ex, "Not cropping {File}", inputPath);
                return new CropResult(CropStatus.Failed, null, "error.unsupported_source", null);
            }
            catch (Exception ex)
            {
                log?.LogError(ex, "Failed to crop {File}", inputPath);
                return new CropResult(CropStatus.Failed, null, "error.conversion_failed", ex.Message);
            }
        });
    }

    private static void MaskCircle(MagickImage image)
    {
        using var mask = new MagickImage(MagickColors.Transparent, image.Width, image.Height);
        var radius = image.Width / 2.0;
        var center = radius - 0.5;
        new Drawables().FillColor(MagickColors.White).Circle(center, center, center, center + radius).Draw(mask);
        image.Alpha(AlphaAction.Set);
        image.Composite(mask, CompositeOperator.DstIn);
    }

    private static void Straighten(MagickImage image, CropQuad quad)
    {
        var size = CropMath.PerspectiveSize(quad, (int)image.Width, (int)image.Height);
        var width = image.Width;
        var height = image.Height;
        var w = (uint)size.Width;
        var h = (uint)size.Height;
        image.VirtualPixelMethod = VirtualPixelMethod.Edge;
        var settings = new DistortSettings(DistortMethod.Perspective) { Viewport = new MagickGeometry(0, 0, w, h) };
        image.Distort(settings,
        [
            quad.TopLeft.X * width, quad.TopLeft.Y * height, 0, 0,
            quad.TopRight.X * width, quad.TopRight.Y * height, w, 0,
            quad.BottomRight.X * width, quad.BottomRight.Y * height, w, h,
            quad.BottomLeft.X * width, quad.BottomLeft.Y * height, 0, h,
        ]);
        image.ResetPage();
    }

    private static void PreserveDates(string inputPath, string outputPath, Preset preset, UserDataStore store, ILogger? log)
    {
        if (!preset.Output.KeepDates && !store.Settings.KeepFileDates)
            return;
        try
        {
            File.SetCreationTimeUtc(outputPath, File.GetCreationTimeUtc(inputPath));
            File.SetLastWriteTimeUtc(outputPath, File.GetLastWriteTimeUtc(inputPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.LogDebug(ex, "Could not preserve file timestamps for {Path}", outputPath);
        }
    }
}
