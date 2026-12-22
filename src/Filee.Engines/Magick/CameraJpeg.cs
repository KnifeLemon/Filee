// The camera's own JPEG inside a camera RAW file (#1551, "Picture: Camera's JPEG"): the picture as the camera made it,
// with its colours and style, and much faster to read than a decode. LibRaw (ImageMagick's "dng:read-thumbnails")
// returns every picture embedded in the file; the largest JPEG is used when it is about the RAW picture's size, which a
// header-only read gives. The embedded pictures carry no orientation and no metadata, so both come from that header
// read (the EXIF is copied as for a decoded RAW: RawExif). Anything else (no JPEG, a smaller one, one that can't be
// read) gives null, and the RAW data is decoded instead. A camera set to Adobe RGB writes its JPEG in Adobe RGB with no
// profile, and says so only in the RAW's EXIF or maker notes: that JPEG is turned into sRGB, which the picture then says
// it is, as a decoded one does. Filee reads that itself (Metadata.CameraExif); where what it reads doesn't say, ExifTool
// is asked, and without one the JPEG is used as it is.

using ImageMagick;

namespace Filee.Engines.Magick;

/// <summary>Reads the camera's JPEG out of a camera RAW file.</summary>
internal static class CameraJpeg
{
    /// <summary>
    /// The smallest the camera's JPEG may be against the RAW picture, by its longer side: below this it is a preview
    /// rather than the picture (judgement: a NEF's JPEG is 6048 × 4024 against 6064 × 4040, #1551).
    /// </summary>
    internal const double MinimumSize = 0.9;

    /// <summary>
    /// The camera's JPEG of <paramref name="path"/>, or null when there's none of about the picture's size.
    /// </summary>
    /// <param name="locateExifTool">
    /// Finds the ExifTool asked for the RAW's colour space when Filee can't tell it, or gives null.
    /// </param>
    public static MagickImageCollection? TryRead(string path, MagickReadSettings rawSettings, Func<string?> locateExifTool,
        CancellationToken cancellationToken = default)
    {
        uint width, height;
        Orientation orientation;
        IXmpProfile? xmp;
        try
        {
            using var header = new MagickImage();
            header.Ping(path, rawSettings);
            (width, height, orientation, xmp) = (header.Width, header.Height, header.Orientation, header.GetXmpProfile());
        }
        catch (MagickException)
        {
            return null;
        }

        var settings = new MagickReadSettings { Format = MagickFormat.Dng };
        settings.SetDefine(MagickFormat.Dng, "read-thumbnails", true);
        var embedded = new MagickImageCollection();
        try
        {
            embedded.Read(path, settings);
        }
        catch (Exception ex)
        {
            embedded.Dispose();
            if (ex is MagickException)
                return null;
            throw;
        }

        using (embedded)
        {
            var largest = embedded
                .Where(image => image.Format == MagickFormat.Jpeg || image.Format == MagickFormat.Jpg)
                .MaxBy(image => (long)image.Width * image.Height);
            if (largest is null || Math.Max(largest.Width, largest.Height) < MinimumSize * Math.Max(width, height))
                return null;
            // Taken out of the collection rather than copied, so the picture is held once.
            embedded.Remove(largest);
            var picture = largest;
            try
            {
                picture.Orientation = orientation;
                if (picture.GetColorProfile() is null && IsAdobeRgb(path, locateExifTool, cancellationToken))
                {
                    picture.TransformColorSpace(ColorProfiles.AdobeRGB1998, ColorProfiles.SRGB);
                    picture.RemoveProfile("icc");
                }
                if (xmp is not null)
                    picture.SetProfile(xmp);
                return [picture];
            }
            catch
            {
                picture.Dispose();
                throw;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="path"/> was shot in Adobe RGB (<see cref="Metadata.CameraExif.IsAdobeRgb"/>, then
    /// <see cref="Metadata.ExifTool.IsAdobeRgbAsync"/>); false when neither can tell.
    /// </summary>
    private static bool IsAdobeRgb(string path, Func<string?> locateExifTool, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (Metadata.CameraExif.Read(path, cancellationToken).IsAdobeRgb is { } known)
                return known;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ExifTool may still read it.
        }
        if (locateExifTool() is not { } exifTool)
            return false;
        try
        {
            // Read on a worker thread, as every read of a RAW is (the conversion's, the "Develop RAW" window's).
            return Metadata.ExifTool.IsAdobeRgbAsync(exifTool, path, cancellationToken).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }
}
