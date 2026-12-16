// Pictures the document writers (HwpxWriter, DocxWriter) convert to PNG when the target can't show their format.
// A picture Magick can't decode no longer fails the whole document (#1923): EMF and WMF have no decoder outside
// Windows, and a broken picture or a coder the policy blocks fails the same way. Such a picture becomes a light grey
// box the size the document gives it, and the log names it.

using Filee.Engines.Magick;
using ImageMagick;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Hwp.Hwpx;

internal static class PicturePng
{
    /// <summary>Light grey: shows where the picture was without standing out.</summary>
    private static readonly MagickColor Placeholder = new("#E6E6E6");

    /// <summary>
    /// Writes the picture at <paramref name="path"/> to <paramref name="target"/> as PNG. When Magick can't decode it,
    /// writes a 1×1 grey placeholder instead (the document stretches it over the picture's box), logs a warning and
    /// returns false. Only decode failures are caught: a picture file that can't be opened and Magick's resource limits
    /// still stop the job.
    /// </summary>
    public static bool Write(string path, Stream target, ILogger logger)
    {
        // Magick's EMF coder on Windows reports a missing file as a bad picture, so IO errors are raised here first.
        using (File.OpenRead(path)) { }
        MagickImage image;
        try
        {
            image = new MagickImage(path);
        }
        catch (MagickException ex) when (ex is not MagickResourceLimitErrorException)
        {
            logger.LogWarning(ex, "The picture {Picture} can't be decoded here: a grey box takes its place", Path.GetFileName(path));
            using var placeholder = new MagickImage(Placeholder, 1, 1);
            placeholder.Write(target, MagickFormat.Png);
            return false;
        }
        using (image)
        {
            DdsChannelOrder.Correct(path, image);
            image.Write(target, MagickFormat.Png);
        }
        return true;
    }
}
