// Reads source images with ImageMagick, handling the formats that need more than "open the file": camera RAW
// (LibRaw settings), layered PSD/PSB (one flattened picture instead of one file per layer) and Windows
// metafiles (rendered at the preset's DPI), APNG (Filee's own reader composes the frames) and uncompressed DICOM
// (Filee's own reader, as ImageMagick's Q8 build reads only 8-bit DICOM), FITS (Filee's own reader, stretched and
// debayered as the preset says), SRTM elevation tiles (HGT, Filee's own reader), CALS Type 1 raster drawings
// (Filee's own header reader wrapping the CCITT Group 4 stream into a TIFF), the photo of an iPhone LIVP, the
// merged picture of a Krita KRA, the layers of a Paint.NET PDN merged as Paint.NET shows them, those of a GIMP XCF
// as GIMP shows them (Filee's own reader, as ImageMagick reads only 8-bit files without zlib and merges them its own
// way), the frames of a Valve texture (VTF), a Blizzard texture (BLP), Deluxe Paint IFF ILBM / PBM pictures and the
// icon of a Windows program. Used by every engine that takes a raster image as input.

using System.IO.Compression;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Wic;
using ImageMagick;
using ImageMagick.Formats;

namespace Filee.Engines.Magick;

/// <summary>Opens images for conversion.</summary>
internal static class ImageReader
{
    /// <summary>Smallest density metafiles are rendered at, so EMF/WMF output is never blurry.</summary>
    private const int MinimumMetafileDpi = 150;

    /// <summary>
    /// Reads <paramref name="path"/> as format <paramref name="formatId"/>. Layered formats come back as a single,
    /// flattened image; other multi-frame formats (TIFF pages, GIF frames, ICO sizes) keep all frames.
    /// </summary>
    /// <param name="cancellationToken">Stops the merge of a GIMP file between rows or the Windows TIFF fallback between pages.</param>
    public static MagickImageCollection Read(string path, string formatId, Preset preset,
        CancellationToken cancellationToken = default)
    {
        if (formatId == "apng")
            return Apng.Read(path);
        if (formatId == "ani")
            return Ani.Read(path);
        if (formatId == "dcm" && Dicom.TryRead(path) is { } scan)
            return scan;
        if (formatId == "livp")
            return ReadLivePhoto(path, preset);
        if (formatId == "kra")
            return ReadPackaged(Krita.ReadMerged(path), "png", preset);
        if (formatId == "pdn")
            return [PaintNet.ReadFlattened(path)];
        if (formatId == "xcf")
            return [Xcf.ReadFlattened(path, cancellationToken)];
        if (formatId == "vtf")
            return Vtf.Read(path);
        if (formatId == "blp")
            return Blp.Read(path);
        if (formatId == "ilbm")
            return Ilbm.Read(path, cancellationToken);
        if (formatId == FormatRegistry.Program)
            return ReadPackaged(ProgramIcon.Read(path), "ico", preset);
        if (formatId == "fits")
            return [FitsRendering.ToMagick(Fits.Read(path), preset.Image.FitsDebayer)];
        if (formatId == "hgt")
            return [Hgt.ToMagick(path, cancellationToken)];
        if (formatId == "cal")
            return Cals.ReadToMagick(path, cancellationToken);
        if (formatId == "tiff" && GeoTiff.TryRead(path, cancellationToken) is { } geoTiff)
            return [geoTiff];

        if (formatId == "raw")
            return ReadRaw(path, preset.RawDevelopment, cancellationToken);

        var settings = Settings(formatId, preset);
        var images = new MagickImageCollection();
        try
        {
            images.Read(path, settings);
            if (formatId == "dds")
                DdsChannelOrder.Correct(path, images);
        }
        catch (MagickException ex) when (formatId == "tiff" && IsTiffStripReadError(ex.Message))
        {
            images.Dispose();
            if (!OperatingSystem.IsWindows())
                throw;

            // Some TIFFs (including large map rasters) have strips that libtiff rejects but Windows can decode.
            // Keep the normal reader for all other TIFFs, and never treat a partial set of pages as success.
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return WicImageReader.ReadTiff(path, cancellationToken);
            }
            catch (Exception fallback) when (fallback is InvalidDataException or InvalidOperationException or MagickException
                or System.Runtime.InteropServices.COMException)
            {
                throw new InvalidOperationException(
                    ex.Message + " Windows TIFF fallback also failed: " + fallback.Message,
                    new AggregateException(ex, fallback));
            }
        }
        catch (MagickException ex) when (formatId == "dcm")
        {
            images.Dispose();
            throw new InvalidOperationException(
                "This DICOM image is compressed in a way Verto can't read (more than 8 bits per sample, or an unusual " +
                "compression). Export it uncompressed from the viewing software and try again. (" + ex.Message + ")", ex);
        }
        catch
        {
            images.Dispose();
            throw;
        }

        // The metafile was rendered at this density, but ImageMagick doesn't record it on the image: without it,
        // an EMF placed in a PDF would come out at 96 dpi instead of its real size.
        if (formatId is "emf" or "wmf" && settings.Density is { } density)
        {
            foreach (var image in images)
                image.Density = density;
        }

        // A MIFF palette image keeps its transparency per pixel while its palette says opaque, so writers that store a
        // palette (PNG) would lose it: make it direct colour with the pixels' own alpha.
        if (formatId == "miff")
        {
            foreach (var image in images.Where(i => i.ClassType == ClassType.Pseudo && i.HasAlpha))
            {
                var rgba = PixelBytes.Read(image, PixelMapping.RGBA)!;
                image.ClassType = ClassType.Direct;
                image.ImportPixels(rgba, new PixelImportSettings(image.Width, image.Height, StorageType.Char, PixelMapping.RGBA));
            }
        }

        return images;
    }

    /// <summary>
    /// A camera RAW developed with <paramref name="raw"/> (#1551): the camera's JPEG when it is asked for and there is
    /// one of the picture's size, otherwise the RAW data decoded by LibRaw with the white balance and demosaicing,
    /// LibRaw's BT.709 curve turned into sRGB, which Filee would otherwise take it for (#1545), then the other
    /// settings, which stop at <paramref name="cancellationToken"/> before their longest steps.
    /// </summary>
    internal static MagickImageCollection ReadRaw(string path, RawDevelopOptions raw,
        CancellationToken cancellationToken = default)
    {
        var settings = new MagickReadSettings();
        SetRawDefines(settings, raw);
        if (raw.Picture == RawPicture.CameraJpeg
            && CameraJpeg.TryRead(path, settings) is { } camera)
            return camera;
        var images = new MagickImageCollection();
        try
        {
            images.Read(path, settings);
            RawTone.ToSrgb(images);
            foreach (var image in images)
                RawDevelop.Apply(image, raw, cancellationToken: cancellationToken);
            return images;
        }
        catch
        {
            images.Dispose();
            throw;
        }
    }

    /// <summary>Only retry strip decoding failures, not resource limits or unrelated conversion errors.</summary>
    internal static bool IsTiffStripReadError(string message) =>
        message.Contains("TIFFFillStrip", StringComparison.OrdinalIgnoreCase)
        || message.Contains("TIFFReadEncodedStrip", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Read error on strip", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Tells <paramref name="notice"/> when the preset asks for the camera's JPEG and the RAW, read into
    /// <paramref name="images"/>, had none at full size, so its RAW data was developed instead (<see cref="CameraJpeg"/>).
    /// </summary>
    internal static void NoteMissingCameraJpeg(string format, Preset preset, MagickImageCollection images,
        Action<string>? notice)
    {
        if (format == "raw" && preset.RawDevelopment.Picture == RawPicture.CameraJpeg && images.Count > 0
            && images[0].Format is not (MagickFormat.Jpeg or MagickFormat.Jpg))
            notice?.Invoke("notice.raw_camera_jpeg_missing");
    }

    /// <summary>The photo (JPEG or HEIC) of a LIVP, read from the package without unpacking it.</summary>
    private static MagickImageCollection ReadLivePhoto(string path, Preset preset)
    {
        var (data, format) = ReadLivePhotoStill(path);
        return ReadPackaged(data, format, preset);
    }

    /// <summary>
    /// The photo of a LIVP: its bytes and format (<c>jpg</c> or <c>heic</c>). Archive entry names are never used
    /// as paths, and a package holding more than a photo and its video is not a LIVP.
    /// </summary>
    /// <exception cref="InvalidDataException">The package has no single photo, or it is too large.</exception>
    private static (byte[] Data, string Format) ReadLivePhotoStill(string livp)
    {
        using var zip = ZipFile.OpenRead(livp);
        if (zip.Entries.Count > 16)
            throw new InvalidDataException("A LIVP holds a photo and its video, not this many files.");
        var stills = zip.Entries
            .Where(e => e.Name.Length > 0 && !e.Name.StartsWith("._", StringComparison.Ordinal)
                        && !e.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)
                        && Path.GetExtension(e.Name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".heic" or ".heif")
            .ToList();
        if (stills.Count != 1)
            throw new InvalidDataException("A LIVP must contain exactly one photo.");
        var entry = stills[0];
        if (entry.Length <= 0 || entry.Length > 64L * 1024 * 1024)
            throw new InvalidDataException("The Live Photo's picture is empty or too large.");
        var data = new byte[entry.Length];
        using (var stream = entry.Open())
            stream.ReadExactly(data);
        var format = Path.GetExtension(entry.Name).ToLowerInvariant() is ".heic" or ".heif" ? "heic" : "jpg";
        return (data, format);
    }

    /// <summary>A picture taken out of a package in memory, in <paramref name="format"/>.</summary>
    private static MagickImageCollection ReadPackaged(byte[] data, string format, Preset preset)
    {
        var settings = Settings(format, preset);
        settings.Format = ImageEncoder.ToMagickFormat(format);
        var images = new MagickImageCollection();
        try
        {
            images.Read(data, settings);
            return images;
        }
        catch
        {
            images.Dispose();
            throw;
        }
    }

    /// <summary>Read settings per source format.</summary>
    internal static MagickReadSettings Settings(string formatId, Preset preset)
    {
        var settings = new MagickReadSettings();
        if (ImageEncoder.ExplicitCoder.Contains(formatId))
            settings.Format = ImageEncoder.ToMagickFormat(formatId);
        switch (formatId)
        {
            case "raw":
                SetRawDefines(settings, preset.RawDevelopment);
                break;
            case "psd":
            case "psb":
                // Frame 0 is Photoshop's composite of all visible layers (ImageMagick builds it from the layers when a
                // file was saved without "maximize compatibility"); asking for that frame only skips decoding layers.
                settings.FrameIndex = 0;
                settings.FrameCount = 1;
                break;
            case "emf":
            case "wmf":
                var dpi = Math.Max(MinimumMetafileDpi, Math.Clamp(preset.Pdf.RenderDpi, 36, 1200));
                settings.Density = new Density(dpi, dpi, DensityUnit.PixelsPerInch);
                settings.BackgroundColor = MagickColors.Transparent;
                break;
        }
        return settings;
    }

    /// <summary>
    /// Camera RAW: LibRaw decodes every camera format; forcing the DNG coder also covers extensions ImageMagick doesn't
    /// register (.srw) and ".raw", which ImageMagick would otherwise read as headerless pixel data. LibRaw doesn't
    /// rotate (ImageMagick records the orientation), so ApplyOptions' AutoOrient turns it. The white balance and
    /// demosaicing of <paramref name="raw"/> (#1551) are the only Camera RAW settings LibRaw takes.
    /// </summary>
    private static void SetRawDefines(MagickReadSettings settings, RawDevelopOptions raw)
    {
        settings.Format = MagickFormat.Dng;
        settings.SetDefines(new DngReadDefines
        {
            UseCameraWhiteBalance = raw.WhiteBalance == RawWhiteBalance.AsShot,
            UseAutoWhiteBalance = raw.WhiteBalance == RawWhiteBalance.Auto,
            OutputColor = DngOutputColor.SRGB,
            InterpolationQuality = raw.Demosaic switch
            {
                RawDemosaic.Linear => DngInterpolation.Linear,
                RawDemosaic.Vng => DngInterpolation.Vng,
                RawDemosaic.Ppg => DngInterpolation.Ppg,
                RawDemosaic.Dcb => DngInterpolation.Dcb,
                RawDemosaic.Dht => DngInterpolation.Dht,
                RawDemosaic.ModifiedAhd => DngInterpolation.ModifiedAhd,
                _ => DngInterpolation.Ahd,
            },
            DisableAutoBrightness = false,
        });
    }
}
