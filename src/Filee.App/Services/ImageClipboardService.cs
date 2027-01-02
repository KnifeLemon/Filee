// The "Copy image" action (#1597): decodes the picture Filee can read, keeps its pixels, transparency and colour
// profile, and hands the platform ready-made clipboard bytes. No converted file is written anywhere.

using Filee.Core.Formats;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Web;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.App.Services;

/// <summary>What <see cref="ImageClipboardService.Prepare"/> found for a drop.</summary>
/// <param name="Picture">The bytes to put on the clipboard, or null when nothing could be read.</param>
/// <param name="FileName">The name of the picture that was prepared, for the status message.</param>
/// <param name="ImageCount">How many of the dropped files are pictures Filee can read.</param>
/// <param name="ChosenIndex">1-based position of the chosen picture among those files.</param>
/// <param name="FailureKey">Localization key explaining why nothing was prepared, when Picture is null.</param>
public sealed record ImageClipboardPreparation(
    ClipboardPicture? Picture,
    string? FileName,
    int ImageCount,
    int ChosenIndex,
    string? FailureKey);

/// <summary>Outcome shown in the status toast after a "Copy image" slice.</summary>
/// <param name="Message">Localized text to show.</param>
/// <param name="IsError">True for a refusal or a failed clipboard write.</param>
public sealed record ImageClipboardResult(string Message, bool IsError = false);

/// <summary>Prepares pictures for the system clipboard and gives the localized outcome of a copy.</summary>
public sealed class ImageClipboardService
{
    /// <summary>Formats whose picture <see cref="ImageClipboardDecoder"/> reads (the same ones the image engine opens).</summary>
    public static bool CanRead(string formatId) => ImageEncoder.Sources.Contains(formatId);

    /// <summary>
    /// Reads the first usable picture from <paramref name="files"/>, in the order given. The system clipboard holds
    /// one picture, so with several pictures the first one is copied and the status says so; files that aren't pictures
    /// are skipped. Run off the UI thread.
    /// </summary>
    public ImageClipboardPreparation Prepare(IReadOnlyList<string> files)
    {
        if (files.Any(path => WebDrop.IsPlaceholder(path) || path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase)))
            return new(null, null, 0, 0, "clipboard_image.remote");
        var images = files.Where(path => FormatRegistry.Detect(path) is { } format && CanRead(format.Id)).ToList();
        if (images.Count == 0)
            return new(null, null, 0, 0, "clipboard_image.no_images");

        string? firstFailure = null;
        for (var i = 0; i < images.Count; i++)
        {
            var path = images[i];
            try
            {
                if (WebDrop.IsPlaceholder(path))
                    return new(null, null, images.Count, i + 1, "clipboard_image.remote");
                var format = FormatRegistry.Detect(path)!.Id;
                var picture = ImageClipboardDecoder.Read(path, format);
                return new(picture, Path.GetFileName(path), images.Count, i + 1, null);
            }
            catch (ClipboardImageException ex)
            {
                firstFailure ??= ex.ReasonKey;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MagickException
                or InvalidDataException or NotSupportedException or ArgumentException or OverflowException
                or InvalidOperationException)
            {
                firstFailure ??= "clipboard_image.decode_failed";
            }
        }
        return new(null, null, images.Count, 0, firstFailure ?? "clipboard_image.decode_failed");
    }

    /// <summary>The status message for a prepared picture after <paramref name="written"/> tried the platform clipboard.</summary>
    public static ImageClipboardResult Result(ImageClipboardPreparation prep, bool written, Core.Localization.ILocalizer loc)
    {
        if (prep.FailureKey is { } failure)
            return new(loc[failure], IsError: true);
        if (!written)
            return new(loc["clipboard_image.unavailable"], IsError: true);
        var name = prep.FileName ?? "";
        return new(prep.ImageCount > 1
            ? loc.Format("clipboard_image.copied_first", name, prep.ImageCount)
            : loc.Format("clipboard_image.copied", name));
    }
}

/// <summary>Why a picture could not be prepared for the clipboard.</summary>
public sealed class ClipboardImageException(string reasonKey) : Exception(reasonKey)
{
    public string ReasonKey { get; } = reasonKey;
}

/// <summary>Decodes one file into clipboard-ready PNG, Windows DIBs and TIFF, without rescaling it.</summary>
internal static class ImageClipboardDecoder
{
    /// <summary>Largest source file read; a small compressed file can still fail the decoded pixel check below.</summary>
    private const long MaxSourceBytes = 512L << 20;

    public static ClipboardPicture Read(string path, string formatId)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new ClipboardImageException("clipboard_image.missing");
        if (info.Length == 0)
            throw new ClipboardImageException("clipboard_image.empty");
        if (info.Length > MaxSourceBytes)
            throw new ClipboardImageException("clipboard_image.too_large");

        using var images = ImageReader.Read(path, formatId, new Preset());
        // Layered PSD/PSB gives its composite, animated and multi-page files their first frame, and icons their
        // largest size (ImageEncoder.SelectFrames); EXIF orientation is applied so the pasted pixels are upright.
        var frame = ImageEncoder.SelectFrames(images, formatId, "png").FirstOrDefault()
            ?? throw new ClipboardImageException("clipboard_image.decode_failed");
        frame.AutoOrient();
        frame.Depth = 8; // 8 bits per channel matches the RGBA/DIB clipboard formats and avoids 1-bit TIFF output
        var width = (int)frame.Width;
        var height = (int)frame.Height;
        if (width <= 0 || height <= 0 || (long)width * height * 4 > ClipboardPicture.MaxRasterBytes)
            throw new ClipboardImageException("clipboard_image.too_large");

        var icc = frame.GetColorProfile()?.ToByteArray();
        var rgba = PixelBytes.Read(frame, PixelMapping.RGBA)
            ?? throw new ClipboardImageException("clipboard_image.decode_failed");
        var (xPpm, yPpm) = PixelsPerMeter(frame.Density);

        using var png = new MemoryStream();
        using var pngFrame = frame.Clone();
        pngFrame.Write(png, MagickFormat.Png);
        using var tiff = new MemoryStream();
        using var tiffFrame = frame.Clone();
        tiffFrame.Write(tiff, MagickFormat.Tiff);
        if (png.Length > ClipboardPicture.MaxEncodedBytes || tiff.Length > ClipboardPicture.MaxEncodedBytes)
            throw new ClipboardImageException("clipboard_image.too_large");

        return new ClipboardPicture(
            png.ToArray(),
            ClipboardDib.FromRgbaV5(rgba, width, height, xPpm, yPpm, icc),
            ClipboardDib.FromRgba(rgba, width, height, xPpm, yPpm),
            tiff.ToArray(),
            width, height,
            ClipboardDib.HasTransparency(rgba));
    }

    private static (int X, int Y) PixelsPerMeter(Density density)
    {
        if (density.Units == DensityUnit.Undefined)
            return (0, 0);
        var dpi = density.ChangeUnits(DensityUnit.PixelsPerInch);
        return (ToMeters(dpi.X), ToMeters(dpi.Y));

        static int ToMeters(double value) => value > 0 && value * 100 / 2.54 <= int.MaxValue
            ? (int)Math.Round(value * 100 / 2.54) : 0;
    }
}
