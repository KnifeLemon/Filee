// Pictures the document writers (HwpxWriter, DocxWriter) convert to PNG when the target can't show their format.
// EMF and WMF are drawn by Filee's own metafile renderer (Metafiles), the same on every platform: ImageMagick reads them
// only through GDI+ on Windows (#1971).
// A picture neither can decode no longer fails the whole document (#1923): a broken picture or a coder the policy
// blocks. Such a picture becomes a light grey box the size the document gives it, and the log names it.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using Filee.Engines.Metafiles;
using ImageMagick;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Hwp.Hwpx;

internal static class PicturePng
{
    /// <summary>Light grey: shows where the picture was without standing out.</summary>
    private static readonly MagickColor Placeholder = new("#E6E6E6");

    /// <summary>
    /// Writes the picture at <paramref name="path"/> to <paramref name="target"/> as PNG. When it can't be decoded,
    /// writes a 1×1 grey placeholder instead (the document stretches it over the picture's box), logs a warning and
    /// returns false. Only decode failures are caught: a picture file that can't be opened and Magick's resource limits
    /// still stop the job.
    /// </summary>
    public static bool Write(string path, Stream target, ILogger logger, CancellationToken cancellationToken = default)
    {
        // Magick's EMF coder on Windows reports a missing file as a bad picture, so IO errors are raised here first.
        var head = new byte[64];
        using (var file = File.OpenRead(path))
            head = head[..file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)];
        if (Metafile.Detect(head) is { } metafile && WriteMetafile(path, metafile, target, cancellationToken))
            return true;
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

    /// <summary>
    /// Draws an EMF or WMF with Filee's renderer, recognised by its bytes. False when it can't (damaged, past a limit,
    /// EMF+ only): on Windows ImageMagick then has a go.
    /// </summary>
    private static bool WriteMetafile(string path, MetafileFormat format, Stream target, CancellationToken cancellationToken)
    {
        try
        {
            using var frames = ImageReader.Read(path, format == MetafileFormat.Emf ? "emf" : "wmf", new Preset(), cancellationToken);
            frames[0].Write(target, MagickFormat.Png);
            return true;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or ConversionRefusedException
            || ex is MagickException and not MagickResourceLimitErrorException)
        {
            return false;
        }
    }
}
