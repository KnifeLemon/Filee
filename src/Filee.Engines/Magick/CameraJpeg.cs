// The camera's own JPEG inside a camera RAW file (#1551, "Picture: Camera's JPEG"): the picture as the camera made it,
// with its colours and style, and much faster to read than a decode. LibRaw (ImageMagick's "dng:read-thumbnails")
// returns every picture embedded in the file; the largest JPEG is used when it is about the RAW picture's size, which a
// header-only read gives. The embedded pictures carry no orientation and no metadata, so both come from that header
// read. Anything else (no JPEG, a smaller one, one that can't be read) gives null, and the RAW data is decoded
// instead. A camera set to Adobe RGB writes its JPEG in Adobe RGB with no profile and says so only in the RAW's
// EXIF or maker notes, which Filee no longer reads: that JPEG is used as it is.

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
    public static MagickImageCollection? TryRead(string path, MagickReadSettings rawSettings)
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
}
