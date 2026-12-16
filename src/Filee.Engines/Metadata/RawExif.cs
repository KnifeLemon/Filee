// Camera RAW → picture keeps the RAW file's EXIF (#1545). LibRaw gives Filee no EXIF from a RAW file, only its XMP, and
// ImageMagick's own "dng:*" values are rounded. With ExifTool installed and "Keep metadata (EXIF)" on, the RAW's EXIF
// (exposure, lens, dates, GPS, copyright …) is attached to the decoded picture as a JPEG's would be, so it goes where a
// JPEG's EXIF goes (JPG, PNG, WebP, AVIF, JPEG XL, HEIC, APNG, MNG, an upscaled picture), when the picture is the
// conversion's output. With "Keep metadata" off nothing is copied. The maker notes and the embedded previews are left
// out, and Orientation is 1: the picture is turned upright when it is read (ExifTool.ExifBlockAsync says what else is
// left out). Without ExifTool, or when it can't copy the EXIF, the picture converts as before, without the EXIF.

using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Metadata;

internal static class RawExif
{
    /// <summary>
    /// The ExifTool that copies the EXIF (the user's, Filee's download, one on the computer), or null.
    /// </summary>
    public static string? Locate() => ExifTool.Locate() is { } exifTool && !ExifTool.NeedsPerl(exifTool) ? exifTool : null;

    /// <summary>
    /// The EXIF of the camera RAW file at <paramref name="path"/> as ImageMagick keeps a JPEG's, or null: not a RAW
    /// file, a picture written as <paramref name="to"/> carries no EXIF, "Keep metadata" off, no ExifTool, the file has
    /// no EXIF, or ExifTool couldn't copy it (logged, and told through <paramref name="notice"/>).
    /// </summary>
    /// <param name="to">
    /// The format the picture is written as, or null when it isn't the conversion's output (a step on the way).
    /// </param>
    public static async Task<IImageProfile?> ReadAsync(string path, string format, string? to, ImageOptions options, Func<string?> locate,
        ILogger? log, Action<string>? notice, CancellationToken cancellationToken)
    {
        if (format != "raw" || !CarriesExif(to) || !options.KeepMetadata || locate() is not { } exifTool)
            return null;
        try
        {
            if (await ExifTool.ExifBlockAsync(exifTool, path, cancellationToken) is not { } block)
            {
                log?.LogInformation("{File} has no EXIF to copy", path);
                return null;
            }
            return new ImageProfile("exif", [.. "Exif\0\0"u8, .. block]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "The EXIF of {File} could not be copied; the picture is converted without it", path);
            notice?.Invoke("notice.raw_exif_not_copied");
            return null;
        }
    }

    /// <summary>
    /// The formats Filee writes a JPEG's EXIF into (<see cref="ImageEncoder"/>, the HEIC writer), so the ones a RAW's
    /// goes into. TIFF, JPEG 2000, PSD, BMP, GIF and the rest carry none.
    /// </summary>
    private static bool CarriesExif(string? to) => to is "jpg" or "png" or "webp" or "avif" or "jxl" or "heic" or "apng" or "mng";

    /// <summary>
    /// Tells <paramref name="notice"/> when the preset asks for the camera's JPEG and the RAW, read into
    /// <paramref name="images"/>, had none at full size, so its RAW data was developed instead (<c>CameraJpeg</c>).
    /// </summary>
    internal static void NoteMissingCameraJpeg(string format, Preset preset, MagickImageCollection images,
        Action<string>? notice)
    {
        if (format == "raw" && preset.RawDevelopment.Picture == RawPicture.CameraJpeg && images.Count > 0
            && images[0].Format is not (MagickFormat.Jpeg or MagickFormat.Jpg))
            notice?.Invoke("notice.raw_camera_jpeg_missing");
    }

    /// <summary>
    /// Reads <paramref name="path"/> as <see cref="ImageReader.Read"/> does, and gives a camera RAW file's pictures its
    /// EXIF (<see cref="ReadAsync"/>), copied while LibRaw decodes them. When the preset asks for the camera's JPEG and
    /// the file has none at full size, <paramref name="notice"/> says its RAW data was developed instead.
    /// </summary>
    public static async Task<MagickImageCollection> ReadImagesAsync(string path, string format, string? to, Preset preset,
        Func<string?> locate, ILogger? log, Action<string>? notice, CancellationToken cancellationToken)
    {
        using var copying = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var exif = ReadAsync(path, format, to, preset.Image, locate, log, notice, copying.Token);
        MagickImageCollection images;
        try
        {
            images = ImageReader.Read(path, format, preset, cancellationToken);
        }
        catch
        {
            // ExifTool doesn't go on for a picture that can't be read.
            await copying.CancelAsync();
            try
            {
                await exif;
            }
            catch (OperationCanceledException)
            {
            }
            throw;
        }
        try
        {
            if (await exif is { } profile)
                foreach (var image in images)
                    image.SetProfile(profile);
            NoteMissingCameraJpeg(format, preset, images, notice);
            return images;
        }
        catch
        {
            images.Dispose();
            throw;
        }
    }
}
